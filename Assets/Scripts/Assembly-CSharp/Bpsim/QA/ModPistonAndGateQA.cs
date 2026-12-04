using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using Bpsim.Modding;
using Bpsim.Mods;
using Bpsim.Parts;
using Bpsim.Parts.Gameplay;
using Bpsim.Parts.Simulation;
using Bpsim.Rendering;
using Bpsim.UI;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Physics;
using Unity.Transforms;
using UnityEngine;

namespace Bpsim.QA
{
	/// <summary>
	/// 机械门 BPLE 修正、ModAudio 高性能音频接口、Mod 新部件/按钮 API 及外置 BesiegePiston Mod 的端到端验收套件。
	/// </summary>
	public sealed class ModPistonAndGateQA : MonoBehaviour
	{
		private static ModPistonAndGateQA s_runner;
		private static readonly StringBuilder s_report = new StringBuilder();
		private static int s_pass;
		private static int s_fail;
		private static bool s_done;
		private static string s_lastReport = string.Empty;

		public static bool IsDone => s_done;
		public static int FailureCount => s_fail;
		public static string Status() => s_lastReport;

		public static string Run()
		{
			if (s_runner != null)
			{
				Destroy(s_runner.gameObject);
				s_runner = null;
			}
			s_report.Length = 0;
			s_pass = 0;
			s_fail = 0;
			s_done = false;
			s_lastReport = "RUNNING";

			GameObject go = new GameObject("[ModPistonAndGateQA]");
			DontDestroyOnLoad(go);
			s_runner = go.AddComponent<ModPistonAndGateQA>();
			s_runner.StartCoroutine(s_runner.RunSuite());
			return "STARTED";
		}

		private static void Check(string name, bool condition, string detail = "")
		{
			if (condition)
			{
				s_pass++;
				s_report.AppendLine("PASS | " + name + (string.IsNullOrEmpty(detail) ? "" : " | " + detail));
			}
			else
			{
				s_fail++;
				s_report.AppendLine("FAIL | " + name + (string.IsNullOrEmpty(detail) ? "" : " | " + detail));
			}
		}

		private IEnumerator RunSuite()
		{
			s_report.AppendLine("=== ModPistonAndGateQA " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ===");

			// 等待 PartManager 与 SpriteManager 就绪
			for (int i = 0; i < 180; i++)
			{
				if (PartManager.Instance != null && PartManager.Instance.IsReady
					&& PartManager.Instance.Factory != null && PartManager.Instance.Factory.PartCollection != null
					&& SpriteManager.Instance != null)
				{
					break;
				}
				yield return null;
			}

			yield return StartCoroutine(VerifyMechanicalGateBpleBaseline());
			VerifyModAudioApi();
			yield return StartCoroutine(VerifyExternalBesiegePistonMod());

			s_report.AppendLine();
			s_report.AppendLine("SUMMARY: PASS=" + s_pass + " FAIL=" + s_fail);
			s_lastReport = s_report.ToString();
			s_done = true;

			try
			{
				string logDir = Path.Combine(Path.GetDirectoryName(Application.dataPath), "Logs");
				Directory.CreateDirectory(logDir);
				File.WriteAllText(Path.Combine(logDir, "bpsim-piston-gate-qa.log"), s_lastReport, Encoding.UTF8);
			}
			catch (Exception ex)
			{
				Debug.LogWarning("[ModPistonAndGateQA] write log failed: " + ex.Message);
			}
			Debug.Log(s_lastReport);
		}

		private IEnumerator VerifyMechanicalGateBpleBaseline()
		{
			s_report.AppendLine("-- 1. MechanicalGate BPLE Baseline --");
			PartCollection<ManagedPart> col = PartManager.Instance.Factory.PartCollection;
			bool allGateSpritesOk = true;
			for (int i = 0; i < 5; i++)
			{
				ManagedPart p = col.FindPart(new PartTypeInfo(PartType.MechanicalPart, i));
				Transform gateRenderer = p != null ? p.transform.Find("GateRenderer") : null;
				SpriteBase sp = gateRenderer != null ? gateRenderer.GetComponent<SpriteBase>() : null;
				if (sp == null || sp.SpriteName != "MechanicalGate_GateSprite")
				{
					allGateSpritesOk = false;
					Check("GateRenderer sprite #" + i, false, "got=" + (sp != null ? sp.SpriteName : "null"));
				}
			}
			Check("MechanicalGate 0..4 GateRenderer uses MechanicalGate_GateSprite", allGateSpritesOk);

			// 测试 MegaStructure 开启下仍能正常独立运行 + 保留碰撞过滤 + BPLE 按钮分组
			SimulationSettings settings = UserSettings.Instance.SimulationSettings;
			bool prevMega = settings.MegaStructure;
			bool prevSelfCol = settings.PartSelfCollision;
			settings.MegaStructure = true;
			settings.PartSelfCollision = false;

			PartScene scene = CreateTestScene("GateBpleTest");
			// 连通块 A：铁框 + 机械门 #0（1格）+ 机械门 #4（可调）
			PlacePart(scene, PartType.MetalFrame, 0, 0, 5, 0);
			PlacePart(scene, PartType.MechanicalPart, 0, 1, 5, 0);
			PlacePart(scene, PartType.MechanicalPart, 4, 0, 6, 0);
			// 连通块 B（断开）：独立铁框 + 机械门 #1（2格）
			PlacePart(scene, PartType.MetalFrame, 0, 10, 5, 0);
			PlacePart(scene, PartType.MechanicalPart, 1, 11, 5, 0);

			PartManager.Instance.StartSimulation();
			yield return WaitFixedSteps(5);

			Check("MechanicalGate opts out of MegaStructure", !MegaStructure.Active);

			EntityManager em = PartManager.Instance.System.EntityManager;
			Entity gate0 = FindSimPart(PartType.MechanicalPart, 0);
			Entity gate4 = FindSimPart(PartType.MechanicalPart, 4);
			Entity gate1 = FindSimPart(PartType.MechanicalPart, 1);

			Check("Gate entities spawned", gate0 != Entity.Null && gate4 != Entity.Null && gate1 != Entity.Null);

			// 校验 BPLE 按钮分组：同一连通块的 gate0 & gate4 共享 (PartIndex=0, Component)，不同连通块 gate1 拥有不同 Component
			PartAspect a0 = em.GetAspect<PartAspect>(gate0);
			PartAspect a4 = em.GetAspect<PartAspect>(gate4);
			PartAspect a1 = em.GetAspect<PartAspect>(gate1);
			List<PartTriggerButtonInfo> tb0 = new List<PartTriggerButtonInfo>(BasePart.GetTriggerButtonInfo(a0));
			List<PartTriggerButtonInfo> tb4 = new List<PartTriggerButtonInfo>(BasePart.GetTriggerButtonInfo(a4));
			List<PartTriggerButtonInfo> tb1 = new List<PartTriggerButtonInfo>(BasePart.GetTriggerButtonInfo(a1));
			List<PartSliderButtonInfo> sb4 = new List<PartSliderButtonInfo>(BasePart.GetSliderButtonInfo(a4));
			List<PartSliderButtonInfo> sb0 = new List<PartSliderButtonInfo>(BasePart.GetSliderButtonInfo(a0));

			Check("BPLE gate trigger PartIndex=0 & grouped by component",
				tb0.Count == 1 && tb4.Count == 1 && tb1.Count == 1
				&& tb0[0].Value.PartIndex == 0 && tb4[0].Value.PartIndex == 0
				&& tb0[0].Value.ComponentIndex == tb4[0].Value.ComponentIndex
				&& tb0[0].Value.ComponentIndex != tb1[0].Value.ComponentIndex);
			Check("BPLE gate slider only on variant #4 (0.1..8, PartIndex=0)",
				sb0.Count == 0 && sb4.Count == 1 && sb4[0].Value.PartIndex == 0
				&& Mathf.Approximately(sb4[0].Range.Min, 0.1f) && Mathf.Approximately(sb4[0].Range.Max, 8f));

			// 触发 gate0 展开并核对碰撞过滤不被覆盖为 Default
			PartSimulation.SendButtonEvent(PartButtonEvent.CreateTriggerEvent(gate0));
			yield return WaitFixedSteps(15);

			MechanicalGate g0State = em.GetComponentData<MechanicalGate>(gate0);
			Check("Gate #0 extended to ~1.0", g0State.Enabled && g0State.Value > 0.95f, "val=" + g0State.Value.ToString("F2"));

			CollisionFilter expectedFilter = PartCollisionFilter.FilterFor(em.GetComponentData<PartConnectedComponent>(gate0).Index);
			CollisionFilter actualFilter = em.GetComponentData<PhysicsCollider>(gate0).Value.Value.GetCollisionFilter();
			Check("Gate RebuildCollider preserves PartCollisionFilter",
				actualFilter.BelongsTo == expectedFilter.BelongsTo && actualFilter.CollidesWith == expectedFilter.CollidesWith,
				"got=" + actualFilter.BelongsTo + " exp=" + expectedFilter.BelongsTo);

			// 测试 gate4 滑块改长度 + 展开
			PartSimulation.SendButtonEvent(PartButtonEvent.CreateSliderEvent(gate4, 3.0f, 1));
			PartSimulation.SendButtonEvent(PartButtonEvent.CreateTriggerEvent(gate4));
			yield return WaitFixedSteps(20);
			MechanicalGate g4State = em.GetComponentData<MechanicalGate>(gate4);
			Check("Gate #4 slider length=3.0 extends to ~3.0",
				Mathf.Abs(g4State.TargetLength - 3.0f) < 0.01f && g4State.Value > 2.9f,
				"val=" + g4State.Value.ToString("F2"));

			PartManager.Instance.EndSimulation();
			PartManager.Instance.UnloadScene(scene.SceneID);
			settings.MegaStructure = prevMega;
			settings.PartSelfCollision = prevSelfCol;
			yield return null;
		}

		private void VerifyModAudioApi()
		{
			s_report.AppendLine("-- 2. ModAudio High-Performance API --");
			const string testOwner = "qa-audio-test";
			float[] pcm = new float[2205];
			for (int i = 0; i < pcm.Length; i++) pcm[i] = Mathf.Sin(2f * Mathf.PI * 440f * i / 22050f) * 0.2f;

			bool regOk = ModAudio.TryRegisterPcmClip("qa/beep", pcm, 1, 22050, out string err, testOwner, 0.05f, 3);
			Check("ModAudio.TryRegisterPcmClip succeeds", regOk && ModAudio.HasClip("qa/beep"), err ?? "");

			// 加载真实 WAV 文件
			string modDir = Path.Combine(Path.GetDirectoryName(Application.dataPath), "Mods", "BesiegePiston");
			bool wavOk = ModAudio.TryLoadWavFromFile("qa/wav_extend", modDir, "Audio/piston_extend.wav", out string wavErr, testOwner);
			Check("ModAudio.TryLoadWavFromFile decodes piston_extend.wav", wavOk && ModAudio.HasClip("qa/wav_extend"), wavErr ?? "");

			ModAudioStats before = ModAudio.GetStats();
			ModAudioHandle h1 = ModAudio.Play("qa/beep", 0.5f, 1f, ModAudioBus.Sfx);
			Check("ModAudio.Play returns valid handle", h1.IsValid);

			// 同一帧连发 10 次触发冷却节流，不应爆炸分配声道
			int throttled = 0;
			for (int i = 0; i < 10; i++)
			{
				if (!ModAudio.Play("qa/beep", 0.5f, 1f).IsValid) throttled++;
			}
			ModAudioStats afterBurst = ModAudio.GetStats();
			Check("ModAudio cooldown throttles same-frame burst", throttled == 10 && afterBurst.ThrottledCount >= before.ThrottledCount + 10,
				"throttled=" + throttled + " voices=" + afterBurst.TotalVoices);

			// 测试循环句柄与总线音量/静音
			ModAudioPlayOptions loopOpts = ModAudioPlayOptions.Default3D(new Vector3(2f, 3f, 0f), 0.4f, 1.1f);
			loopOpts.CooldownSeconds = 0f;
			ModAudioHandle loopH = ModAudio.StartLoop("qa/wav_extend", in loopOpts);
			Check("ModAudio.StartLoop & UpdateHandle work",
				loopH.IsValid && ModAudio.UpdateHandle(loopH, new Vector3(4f, 5f, 0f), 0.3f, 0.9f));
			ModAudio.SetBusMuted(ModAudioBus.Sfx, true);
			Check("ModAudio bus mute toggles cleanly", ModAudio.IsBusMuted(ModAudioBus.Sfx));
			ModAudio.SetBusMuted(ModAudioBus.Sfx, false);
			Check("ModAudio.Stop releases handle", ModAudio.Stop(loopH));

			int unloaded = ModAudio.UnloadOwner(testOwner);
			Check("ModAudio.UnloadOwner cleans up all owner clips", unloaded == 2 && !ModAudio.HasClip("qa/beep") && !ModAudio.HasClip("qa/wav_extend"),
				"unloaded=" + unloaded);
		}

		private IEnumerator VerifyExternalBesiegePistonMod()
		{
			s_report.AppendLine("-- 3. External BesiegePiston Mod + New Part/Button API --");
			string project = Path.GetDirectoryName(Application.dataPath);
			string modDir = Path.Combine(project, "Mods", "BesiegePiston");
			string dllPath = Path.Combine(modDir, "BesiegePiston.dll");
			Check("External Mod directory & BesiegePiston.dll exist", File.Exists(dllPath), dllPath);
			if (!File.Exists(dllPath)) yield break;

			// 通过真实 ModPackageStore + ModAssemblyScanner + ModEntryPoint 反射加载外置 Mod
			ModPackage pkg = ModPackageStore.TryLoadPackage(modDir, ModSource.Additional);
			Check("ModPackageStore parses BesiegePiston Mod.xml", pkg != null && pkg.Manifest != null && pkg.HasCode);

			bool preloaded = ModPartRegistry.TryGetTypeSpec((PartType)100, out _);
			ModEntryPoint entry = null;
			if (preloaded)
			{
				Assembly loadedAsm = null;
				foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
				{
					if (asm.GetType("BesiegePiston.Entry") != null)
					{
						loadedAsm = asm;
						break;
					}
				}
				ModScanResult scan = loadedAsm != null ? ModAssemblyScanner.Scan(loadedAsm, strict: false) : default;
				Check("BesiegePiston.dll passes ModAssemblyScanner", loadedAsm != null && scan.Passed, scan.Describe());
				Type entryType = loadedAsm?.GetType("BesiegePiston.Entry");
				Check("Entry type found in BesiegePiston.dll", entryType != null && typeof(ModEntryPoint).IsAssignableFrom(entryType));
				if (entryType != null)
				{
					entry = (ModEntryPoint)Activator.CreateInstance(entryType);
					typeof(ModEntryPoint).GetProperty("ModDirectory")?.SetValue(entry, modDir);
				}
			}
			else
			{
				Assembly modAsm = Assembly.Load(File.ReadAllBytes(dllPath));
				ModScanResult scan = ModAssemblyScanner.Scan(modAsm, strict: false);
				Check("BesiegePiston.dll passes ModAssemblyScanner", scan.Passed, scan.Describe());

				Type entryType = modAsm.GetType("BesiegePiston.Entry");
				Check("Entry type found in BesiegePiston.dll", entryType != null && typeof(ModEntryPoint).IsAssignableFrom(entryType));
				if (entryType == null) yield break;

				entry = (ModEntryPoint)Activator.CreateInstance(entryType);
				typeof(ModEntryPoint).GetProperty("ModDirectory")?.SetValue(entry, modDir);
				entry.OnLoad();

				// 等 Bootstrapper 完成注册
				for (int i = 0; i < 60; i++)
				{
					if (ModPartRegistry.TryGetTypeSpec((PartType)100, out _)) break;
					yield return null;
				}
			}

			PartType pistonType = (PartType)100;
			Check("PartType#100 registered in ModPartRegistry & GetAliasName",
				ModPartRegistry.TryGetTypeSpec(pistonType, out _) && pistonType.GetAliasName() == "活塞",
				"alias=" + pistonType.GetAliasName());

			PartCollection<ManagedPart> col = PartManager.Instance.Factory.PartCollection;
			bool allVariantsOk = true;
			bool allIconsOk = true;
			bool allPrefabsOk = true;
			for (int i = 0; i < 5; i++)
			{
				PartTypeInfo info = new PartTypeInfo(pistonType, i);
				if (!col.TryFindPart(info, out _)) allVariantsOk = false;
				if (!SpriteManager.Instance.HasID("Part_100_" + i + "_Rendered")) allIconsOk = false;
				if (PartManager.Instance.EntitySpawner.FindPrefab(info) == Entity.Null) allPrefabsOk = false;
			}
			Check("All 5 Piston variants in PartCollection", allVariantsOk);
			Check("All 5 Piston rendered icons in SpriteManager", allIconsOk);
			Check("All 5 Piston ECS prefabs in PartEntitySpawner", allPrefabsOk);

			Check("Piston HUD Trigger button icon resolves via ModPartButtons",
				PartButtonList.HasSprite(null, new PartButtonInfo(PartButtonType.Trigger, 0, pistonType, 0, -1)));
			Check("Piston HUD Slider button icon resolves via ModPartButtons",
				PartButtonList.HasSprite(null, new PartButtonInfo(PartButtonType.Slider, 1, pistonType, 0, -1)));
			Check("Piston audio clips loaded via ModAudio",
				ModAudio.HasClip("besiege-piston/extend") && ModAudio.HasClip("besiege-piston/retract") && ModAudio.HasClip("besiege-piston/stop"));

			// 存档保存/读取往返测试
			PartScene saveScene = CreateTestScene("PistonSaveRoundtrip");
			PlacePart(saveScene, pistonType, 0, 0, 0, 0);
			PlacePart(saveScene, pistonType, 4, 2, 0, 1);
			using (MemoryStream ms = new MemoryStream())
			{
				PartManager.Instance.SaveScene(ms, saveScene.SceneID, SchematicsFormat.Json);
				string json = Encoding.UTF8.GetString(ms.ToArray());
				Check("IsRequiredForMachine detects Piston in saved JSON", entry.IsRequiredForMachine(json));
				ms.Position = 0;
				PartManager.Instance.LoadScene(ms, "PistonReloaded", SchematicsFormat.Json, flatGround: false);
			}
			PartScene reloaded = null;
			foreach (var kv in PartManager.Instance.Scenes)
			{
				if (kv.Value.SceneName == "PistonReloaded") reloaded = kv.Value;
			}
			Check("Schematic JSON roundtrip preserves custom PartType#100 & variants",
				reloaded != null && reloaded.Unmanaged.Parts.Length == 2);
			PartManager.Instance.UnloadScene(saveScene.SceneID);
			if (reloaded != null) PartManager.Instance.UnloadScene(reloaded.SceneID);

			// 物理测试（UnityPhysics 与 Havok 各跑一遍）：推、拉、可调长度、垂直朝向、三向底座连接
			SimulationSettings simSettings = UserSettings.Instance.SimulationSettings;
			SimulationType prevSimType = simSettings.SimulationType;
			SimulationType[] backends = { SimulationType.UnityPhysics, SimulationType.HavokPhysics };
			foreach (SimulationType backend in backends)
			{
				simSettings.SimulationType = backend;
				yield return StartCoroutine(VerifyPistonPhysics(pistonType, backend.ToString()));
			}
			simSettings.SimulationType = prevSimType;

			// 卸载清理测试（仅在本次 QA 自行加载时执行 OnUnload，避免卸掉用户预装的本地 Mod）
			if (!preloaded && entry != null)
			{
				entry.OnUnload();
				Check("OnUnload cleanly removes PartType#100, variants, buttons, and audio",
					!ModPartRegistry.TryGetTypeSpec(pistonType, out _)
					&& !col.TryFindPart(new PartTypeInfo(pistonType, 0), out _)
					&& !ModAudio.HasClip("besiege-piston/extend"));
			}
			else
			{
				Check("Preloaded BesiegePiston mod remains active after QA",
					ModPartRegistry.TryGetTypeSpec(pistonType, out _)
					&& col.TryFindPart(new PartTypeInfo(pistonType, 0), out _)
					&& ModAudio.HasClip("besiege-piston/extend"));
			}
		}

		private IEnumerator VerifyPistonPhysics(PartType pistonType, string tag)
		{
			// 场景：水平推拉（重底座 + 活塞#0 [1格] + 前端铁框）+ 可调活塞#4（目标3.0格）+ 垂直活塞#1（向上2格）
			PartScene scene = CreateTestScene("PistonPhysics_" + tag);

			// 测试组 A（水平 1 格推拉）：重型三向底座（左/上/下都有铁框）+ 活塞#0 在 (2, 10) + 前端负载铁框在 (3, 10)
			// 并在同连通块 (1, 11) 放一个朝上 (+Y, rot=1) 的活塞#2，用于验证同连通块下不同朝向分成不同按键。
			PlacePart(scene, PartType.Pumpkin, 0, 0, 10, 0);
			PlacePart(scene, PartType.MetalFrame, 0, 1, 10, 0);
			PlacePart(scene, PartType.MetalFrame, 0, 2, 11, 0);
			PlacePart(scene, PartType.MetalFrame, 0, 2, 9, 0);
			PlacePart(scene, pistonType, 0, 2, 10, 0);
			PlacePart(scene, pistonType, 2, 1, 11, 1);
			PlacePart(scene, PartType.MetalFrame, 0, 3, 10, 0);

			// 测试组 B（可调变体 #4）：锚定南瓜 + 铁框 + 活塞#4 在 (2, 20) + 前端负载铁框在 (3, 20)
			PlacePart(scene, PartType.Pumpkin, 0, 0, 20, 0);
			PlacePart(scene, PartType.MetalFrame, 0, 1, 20, 0);
			PlacePart(scene, pistonType, 4, 2, 20, 0);
			PlacePart(scene, PartType.MetalFrame, 0, 3, 20, 0);

			// 测试组 C（垂直向上 2 格）：锚定南瓜 + 铁框 + 活塞#1 (rot=1, +Y) 在 (10, 10) + 顶端铁框在 (10, 11)
			PlacePart(scene, PartType.Pumpkin, 0, 10, 8, 0);
			PlacePart(scene, PartType.MetalFrame, 0, 10, 9, 0);
			PlacePart(scene, pistonType, 1, 10, 10, 1);
			PlacePart(scene, PartType.MetalFrame, 0, 10, 11, 0);

			PartManager.Instance.StartSimulation();
			yield return WaitFixedSteps(6);

			EntityManager em = PartManager.Instance.System.EntityManager;
			Entity p0 = FindSimPart(pistonType, 0);
			Entity p4 = FindSimPart(pistonType, 4);
			Entity p1 = FindSimPart(pistonType, 1);
			Entity front0 = FindSimPartAt(PartType.MetalFrame, 3, 10);
			Entity front4 = FindSimPartAt(PartType.MetalFrame, 3, 20);
			Entity front1 = FindSimPartAt(PartType.MetalFrame, 10, 11);

			bool spawnedAll = p0 != Entity.Null && p4 != Entity.Null && p1 != Entity.Null
				&& front0 != Entity.Null && front4 != Entity.Null && front1 != Entity.Null;
			Check(tag + ": Piston & front parts spawned", spawnedAll);
			if (!spawnedAll)
			{
				PartManager.Instance.EndSimulation();
				PartManager.Instance.UnloadScene(scene.SceneID);
				yield break;
			}

			// 校验按钮：p0 (rot=0 右) 与 p1 (rot=1 上) 按方向拆分为不同按键，p4 独有 Slider 且同样带方向
			List<PartTriggerButtonInfo> trig0 = new List<PartTriggerButtonInfo>(BasePart.GetTriggerButtonInfo(em.GetAspect<PartAspect>(p0)));
			List<PartTriggerButtonInfo> trig1 = new List<PartTriggerButtonInfo>(BasePart.GetTriggerButtonInfo(em.GetAspect<PartAspect>(p1)));
			List<PartSliderButtonInfo> slid0 = new List<PartSliderButtonInfo>(BasePart.GetSliderButtonInfo(em.GetAspect<PartAspect>(p0)));
			List<PartSliderButtonInfo> slid4 = new List<PartSliderButtonInfo>(BasePart.GetSliderButtonInfo(em.GetAspect<PartAspect>(p4)));
			Check(tag + ": Piston buttons match MechanicalGate (Trigger on all, Slider on #4 only) & split by direction",
				trig0.Count == 1 && trig1.Count == 1 && slid0.Count == 0 && slid4.Count == 1
				&& trig0[0].Value.DirectionRotation == 0 && trig1[0].Value.DirectionRotation == 1
				&& slid4[0].Value.DirectionRotation == 0
				&& Mathf.Approximately(slid4[0].Range.Min, 0.1f) && Mathf.Approximately(slid4[0].Range.Max, 8f),
				$"rot0={trig0[0].Value.DirectionRotation} rot1={trig1[0].Value.DirectionRotation} slidRot={slid4[0].Value.DirectionRotation}");

			// 校验同连通块下不同朝向的活塞在 HUD PartButtonList 中分成独立按键，且图标按方向旋转
			Entity pUpSameComp = FindSimPart(pistonType, 2);
			int compUpSame = pUpSameComp != Entity.Null ? em.GetComponentData<PartConnectedComponent>(pUpSameComp).Index : -1;
			if (PartButtonList.Instance != null)
			{
				PartButton btnP0 = null;
				PartButton btnPUp = null;
				bool hasRightSlider = false;
				bool iconAnglesOk = true;
				foreach (PartButton btn in PartButtonList.Instance.Buttons)
				{
					if (btn.Info.PartType != pistonType) continue;
					if (btn.Info.ButtonType == PartButtonType.Trigger && btn.Parts.Contains(p0)) btnP0 = btn;
					if (btn.Info.ButtonType == PartButtonType.Trigger && pUpSameComp != Entity.Null && btn.Parts.Contains(pUpSameComp)) btnPUp = btn;
					if (btn.Info.ButtonType == PartButtonType.Slider && btn.Info.DirectionRotation == 0) hasRightSlider = true;
					Transform texTf = btn.transform.Find("PartTexture");
					if (texTf != null)
					{
						float expectedDeg = 90f * (btn.Info.DirectionRotation & 3);
						if (Mathf.Abs(Mathf.DeltaAngle(texTf.eulerAngles.z, expectedDeg)) > 0.5f)
						{
							iconAnglesOk = false;
						}
					}
				}
				Check(tag + ": Same-component Pistons split HUD buttons by direction & rotate icons",
					compUpSame == em.GetComponentData<PartConnectedComponent>(p0).Index
					&& btnP0 != null && btnPUp != null && btnP0 != btnPUp
					&& btnP0.Info.DirectionRotation == 0 && btnPUp.Info.DirectionRotation == 1
					&& hasRightSlider && iconAnglesOk,
					$"sameComp={compUpSame == em.GetComponentData<PartConnectedComponent>(p0).Index} distinct={btnP0 != btnPUp} r0={btnP0?.Info.DirectionRotation} rUp={btnPUp?.Info.DirectionRotation} ang={iconAnglesOk}");
			}

			// 校验底座与三向邻居焊接到同一连通块，且前端部件保持独立动态（底座被南瓜锚定时前端仍可被推拉）
			Entity leftBase = FindSimPartAt(PartType.MetalFrame, 1, 10);
			Entity topBase = FindSimPartAt(PartType.MetalFrame, 2, 11);
			Entity botBase = FindSimPartAt(PartType.MetalFrame, 2, 9);
			int compP0 = em.GetComponentData<PartConnectedComponent>(p0).Index;
			int compLeft = em.GetComponentData<PartConnectedComponent>(leftBase).Index;
			int compTop = em.GetComponentData<PartConnectedComponent>(topBase).Index;
			int compBot = em.GetComponentData<PartConnectedComponent>(botBase).Index;
			int compFront0 = em.GetComponentData<PartConnectedComponent>(front0).Index;
			Check(tag + ": Base connects on all 3 non-front sides (Left/Up/Down) while front stays dynamic",
				compP0 == compLeft && compP0 == compTop && compP0 == compBot && compP0 != compFront0,
				$"p0={compP0} L={compLeft} U={compTop} D={compBot} front={compFront0}");

			float dist0Before = AxialDistance(em, p0, front0);
			float dist4Before = AxialDistance(em, p4, front4);
			float dist1Before = AxialDistance(em, p1, front1);
			Check(tag + ": Retracted 1x1 spacing (~1.0 grid to front neighbor)",
				Mathf.Abs(dist0Before - 1f) < 0.08f && Mathf.Abs(dist4Before - 1f) < 0.08f && Mathf.Abs(dist1Before - 1f) < 0.08f,
				$"d0={dist0Before:F2} d4={dist4Before:F2} d1={dist1Before:F2}");

			// 激活伸长：p0 -> +1格, p4 slider=3.0 -> +3格, p1 -> 向上+2格
			PartSimulation.SendButtonEvent(PartButtonEvent.CreateTriggerEvent(p0, 0));
			PartSimulation.SendButtonEvent(PartButtonEvent.CreateSliderEvent(p4, 3.0f, 1));
			PartSimulation.SendButtonEvent(PartButtonEvent.CreateTriggerEvent(p4, 0));
			PartSimulation.SendButtonEvent(PartButtonEvent.CreateTriggerEvent(p1, 0));

			yield return WaitFixedSteps(35);

			float dist0Ext = AxialDistance(em, p0, front0);
			float dist4Ext = AxialDistance(em, p4, front4);
			float dist1Ext = AxialDistance(em, p1, front1);
			float lat0Ext = LateralError(em, p0, front0);
			float lat4Ext = LateralError(em, p4, front4);
			float lat1Ext = LateralError(em, p1, front1);
			PartBehavior b0 = PartGameplayManager.Instance.Find(p0);
			PartBehavior b4 = PartGameplayManager.Instance.Find(p4);
			PartBehavior b1 = PartGameplayManager.Instance.Find(p1);
			string d0Ext = b0 != null ? b0.Describe() : "?";
			string d4Ext = b4 != null ? b4.Describe() : "?";
			string d1Ext = b1 != null ? b1.Describe() : "?";

			Check(tag + ": Piston #0 pushes front part +1.0 grid",
				Mathf.Abs((dist0Ext - dist0Before) - 1.0f) < 0.08f && lat0Ext < 0.1f,
				$"delta={(dist0Ext - dist0Before):F2} lat={lat0Ext:F2} {d0Ext}");
			Check(tag + ": Piston #4 (slider=3.0) pushes front part +3.0 grids",
				Mathf.Abs((dist4Ext - dist4Before) - 3.0f) < 0.08f && lat4Ext < 0.1f,
				$"delta={(dist4Ext - dist4Before):F2} lat={lat4Ext:F2} {d4Ext}");
			Check(tag + ": Vertical Piston #1 pushes front part +2.0 grids upward",
				Mathf.Abs((dist1Ext - dist1Before) - 2.0f) < 0.08f && lat1Ext < 0.1f,
				$"delta={(dist1Ext - dist1Before):F2} lat={lat1Ext:F2} {d1Ext}");

			// 再次激活收回：拉回前端连接的部件
			PartSimulation.SendButtonEvent(PartButtonEvent.CreateTriggerEvent(p0, 0));
			PartSimulation.SendButtonEvent(PartButtonEvent.CreateTriggerEvent(p4, 0));
			PartSimulation.SendButtonEvent(PartButtonEvent.CreateTriggerEvent(p1, 0));

			yield return WaitFixedSteps(35);

			float dist0Ret = AxialDistance(em, p0, front0);
			float dist4Ret = AxialDistance(em, p4, front4);
			float dist1Ret = AxialDistance(em, p1, front1);
			float lat0Ret = LateralError(em, p0, front0);
			float lat4Ret = LateralError(em, p4, front4);
			float lat1Ret = LateralError(em, p1, front1);
			string d0Ret = b0 != null ? b0.Describe() : "?";
			string d4Ret = b4 != null ? b4.Describe() : "?";
			string d1Ret = b1 != null ? b1.Describe() : "?";

			Check(tag + ": Piston #0 pulls front part back to retracted 1x1",
				Mathf.Abs(dist0Ret - dist0Before) < 0.08f && lat0Ret < 0.1f,
				$"distRet={dist0Ret:F2} lat={lat0Ret:F2} {d0Ret}");
			Check(tag + ": Piston #4 pulls front part back to retracted 1x1",
				Mathf.Abs(dist4Ret - dist4Before) < 0.08f && lat4Ret < 0.1f,
				$"distRet={dist4Ret:F2} lat={lat4Ret:F2} {d4Ret}");
			Check(tag + ": Vertical Piston #1 pulls front part back down",
				Mathf.Abs(dist1Ret - dist1Before) < 0.08f && lat1Ret < 0.1f,
				$"distRet={dist1Ret:F2} lat={lat1Ret:F2} {d1Ret}");

			PartManager.Instance.EndSimulation();
			PartManager.Instance.UnloadScene(scene.SceneID);
			yield return null;
		}

		private static float AxialDistance(EntityManager em, Entity piston, Entity front)
		{
			LocalTransform basePose = em.GetComponentData<LocalTransform>(piston);
			LocalTransform frontPose = em.GetComponentData<LocalTransform>(front);
			float3 axis = math.rotate(basePose.Rotation, new float3(1f, 0f, 0f));
			return math.dot(frontPose.Position - basePose.Position, axis);
		}

		private static float LateralError(EntityManager em, Entity piston, Entity front)
		{
			LocalTransform basePose = em.GetComponentData<LocalTransform>(piston);
			LocalTransform frontPose = em.GetComponentData<LocalTransform>(front);
			float3 axis = math.rotate(basePose.Rotation, new float3(1f, 0f, 0f));
			float3 rel = frontPose.Position - basePose.Position;
			float3 lateral = rel - axis * math.dot(rel, axis);
			return math.length(lateral);
		}

		private static IEnumerator WaitFixedSteps(int steps)
		{
			for (int i = 0; i < steps; i++)
			{
				yield return new WaitForFixedUpdate();
			}
		}

		private static PartScene CreateTestScene(string name)
		{
			PartScene created = null;
			Action<PartScene> onLoaded = s => created = s;
			PartManager.Instance.SceneLoaded += onLoaded;
			try
			{
				PartManager.Instance.LoadEmptyScene(name, flatGround: false);
			}
			finally
			{
				PartManager.Instance.SceneLoaded -= onLoaded;
			}
			PartManager.Instance.SelectScene(created.SceneID);
			return created;
		}

		private static void PlacePart(PartScene scene, PartType type, int index, int x, int y, int rotation)
		{
			PartTypeInfo info = new PartTypeInfo(type, index);
			Entity prefab = PartManager.Instance.EntitySpawner.FindPrefab(info);
			if (prefab == Entity.Null)
			{
				Debug.LogError("[ModPistonAndGateQA] Missing prefab for " + type + "#" + index);
				return;
			}
			scene.Unmanaged.PlacePartAt(new PartCreationRequest(prefab, scene.SceneID, info, x, y, rotation, flipped: false), overlay: false);
		}

		private static Entity FindSimPart(PartType type, int index)
		{
			EntityManager em = PartManager.Instance.System.EntityManager;
			foreach (Entity e in PartManager.Instance.PartSimulator.Unmanaged.Parts)
			{
				if (!em.Exists(e) || !em.HasComponent<PartTypeValue>(e)) continue;
				PartTypeValue tv = em.GetComponentData<PartTypeValue>(e);
				if (tv.Type == type && tv.Index == index) return e;
			}
			return Entity.Null;
		}

		private static Entity FindSimPartAt(PartType type, int x, int y)
		{
			EntityManager em = PartManager.Instance.System.EntityManager;
			foreach (Entity e in PartManager.Instance.PartSimulator.Unmanaged.Parts)
			{
				if (!em.Exists(e) || !em.HasComponent<PartTypeValue>(e) || !em.HasComponent<PartTransform>(e)) continue;
				PartTypeValue tv = em.GetComponentData<PartTypeValue>(e);
				PartTransform pt = em.GetComponentData<PartTransform>(e);
				if (tv.Type == type && pt.X == x && pt.Y == y) return e;
			}
			return Entity.Null;
		}
	}
}
