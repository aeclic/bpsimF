#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Bpsim.Parts;
using Bpsim.Parts.Simulation;
using Bpsim.UI;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UI;

namespace Bpsim.QA
{
	/// <summary>
	/// 部件触发按键系统 Play 模式验收探针：
	/// 1) 多载具独立按键（每个连通块一套独立按键、互不串扰、各自配色，且 MaxSeparationCount=0 合并）；
	/// 2) 超过单行容量后自动换行（2 行 / 3+ 行、LayoutMode=0/1、滚动高度限制、根节点全屏拉伸）；
	/// 3) 染色框按钮变色分离（同车同色合并、异色分离并按框色变色、跨车同色独立、变阻器滑块及其子按钮同染、开关关闭还原）；
	/// 4) 模拟中途载具分离器断开后按键自动分裂。
	/// </summary>
	public sealed class PartButtonListQA : MonoBehaviour
	{
		private static PartButtonListQA s_instance;

		private static readonly StringBuilder s_report = new StringBuilder();

		private static string s_status = "idle";

		private static int s_passed;

		private static int s_failed;

		public static string Run()
		{
			PartButtonListQA runner = Ensure();
			s_report.Length = 0;
			s_passed = 0;
			s_failed = 0;
			s_status = "running";
			runner.StartCoroutine(runner.RunChecks());
			return "started";
		}

		public static string Status()
		{
			return s_status + " | pass=" + s_passed + " fail=" + s_failed + "\n" + s_report;
		}

		private static PartButtonListQA Ensure()
		{
			if (s_instance == null)
			{
				GameObject go = new GameObject("PartButtonListQA");
				DontDestroyOnLoad(go);
				s_instance = go.AddComponent<PartButtonListQA>();
			}
			return s_instance;
		}

		private static void Check(bool condition, string name, string detail = null)
		{
			if (condition)
			{
				s_passed++;
				s_report.Append("PASS ").Append(name);
			}
			else
			{
				s_failed++;
				s_report.Append("FAIL ").Append(name);
			}
			if (!string.IsNullOrEmpty(detail))
			{
				s_report.Append(" | ").Append(detail);
			}
			s_report.Append('\n');
		}

		private static void Place(PartScene scene, PartType type, int index, int x, int y, int rot = 0)
		{
			PartTypeInfo info = new PartTypeInfo(type, index);
			Entity prefab = PartManager.Instance.EntitySpawner.FindPrefab(info);
			if (prefab == Entity.Null)
			{
				Check(false, "prefab-missing", type + "#" + index);
				return;
			}
			var request = new PartCreationRequest(prefab, scene.SceneID, info, x, y, rot, false);
			scene.Unmanaged.PlacePartAt(request, overlay: false);
		}

		private static IEnumerator StartSim()
		{
			PartManager manager = PartManager.Instance;
			if (manager.IsSimulating)
			{
				if (SimulationInterface.Instance != null) SimulationInterface.Instance.EndSimulation();
				else manager.EndSimulation();
				yield return null;
			}
			manager.ActiveScene.Unmanaged.Update();
			yield return null;
			manager.StartSimulation();
			yield return null;
			yield return null;
		}

		private static IEnumerator StopSim()
		{
			PartManager manager = PartManager.Instance;
			if (manager != null && manager.IsSimulating)
			{
				if (SimulationInterface.Instance != null) SimulationInterface.Instance.EndSimulation();
				else manager.EndSimulation();
			}
			yield return null;
		}

		private IEnumerator RunChecks()
		{
			// Wait for PartManager and SimulationInterface to initialize.
			float waitStart = Time.realtimeSinceStartup;
			while ((PartManager.Instance == null || SimulationInterface.Instance == null || UserSettings.Instance == null)
				&& Time.realtimeSinceStartup - waitStart < 15f)
			{
				yield return null;
			}
			if (PartManager.Instance == null || SimulationInterface.Instance == null || UserSettings.Instance == null)
			{
				Check(false, "bootstrap", "PartManager/SimulationInterface/UserSettings missing");
				s_status = "done:FAIL";
				yield break;
			}

			ButtonSettings settings = UserSettings.Instance.ButtonSettings;
			ButtonSettings backup = new ButtonSettings();
			backup.Update(settings);
			settings.ButtonScale = 1f;
			settings.ScrollViewHeightScale = 1f;
			settings.LayoutMode = 0;
			settings.HighPartTypePriority = false;
			settings.MaxSeparationCount = 64;
			settings.DisplayButtonIndex = false;
			settings.ButtonIndexQwerty = false;
			settings.SwitchColorSeparate = true;

			yield return CheckMultiVehicleAndWrapping();
			yield return CheckThreeRowWrappingAndModes();
			yield return CheckColoredFrameButtonDyeing();
			yield return CheckMidSimSeparation();

			settings.Update(backup);
			yield return StopSim();

			s_status = s_failed == 0 ? "done:PASS" : "done:FAIL";
		}

		private IEnumerator CheckMultiVehicleAndWrapping()
		{
			PartManager manager = PartManager.Instance;
			manager.LoadEmptyScene("ButtonListQA_Vehicles");
			yield return null;
			PartScene scene = manager.ActiveScene;

			// 5 separate vehicles spaced horizontally so they never weld together.
			for (int v = 0; v < 5; v++)
			{
				int x = v * 6;
				Place(scene, PartType.WoodenFrame, 0, x, 2);
				Place(scene, PartType.Fan, 0, x, 2);
				Place(scene, PartType.WoodenFrame, 0, x + 1, 2);
				Place(scene, PartType.MotorWheel, 0, x + 1, 2);
				Place(scene, PartType.WoodenFrame, 0, x + 2, 2);
				Place(scene, PartType.ElectricalPart, 4, x + 2, 2);
			}

			yield return StartSim();

			PartButtonList hud = PartButtonList.Instance;
			Check(hud != null, "hud-created");
			if (hud == null) yield break;

			RectTransform rootRect = hud.transform as RectTransform;
			Check(rootRect != null && rootRect.anchorMin == Vector2.zero && rootRect.anchorMax == Vector2.one,
				"hud-root-stretches",
				rootRect != null ? $"min={rootRect.anchorMin} max={rootRect.anchorMax}" : "null");

			var fans = hud.Buttons.Where(b => b.Info.PartType == PartType.Fan).ToList();
			var wheels = hud.Buttons.Where(b => b.Info.PartType == PartType.MotorWheel).ToList();
			var switches = hud.Buttons.Where(b => b.Info.PartType == PartType.ElectricalPart && b.Info.PartIndex == 4).ToList();
			Check(fans.Count == 5 && wheels.Count == 5 && switches.Count == 5 && hud.Buttons.Count == 15,
				"five-vehicles-independent-buttons",
				$"total={hud.Buttons.Count} fans={fans.Count} wheels={wheels.Count} switches={switches.Count}");

			// Distinct button colors across the 5 vehicles.
			int distinctFanColors = fans
				.Select(b => ColorUtility.ToHtmlStringRGB(b.DisabledColor))
				.Distinct()
				.Count();
			Check(distinctFanColors == 5, "five-vehicles-distinct-colors", $"distinct={distinctFanColors}");

			// Trigger only vehicle 0's Fan button -> only that 1 Fan entity enables.
			EntityManager em = manager.System.EntityManager;
			((PartTriggerButton)fans[0]).OnTriggered();
			yield return null;
			int enabledFans = fans.Sum(b => b.Parts.Count(p => BasePart.IsEnabled(p, em)));
			bool onlyFirstEnabled = fans[0].Parts.All(p => BasePart.IsEnabled(p, em)) && enabledFans == 1;
			Check(onlyFirstEnabled, "trigger-isolated-to-single-vehicle", $"enabledFans={enabledFans}");

			// 15 buttons at standard aspect ratio must wrap to >= 2 rows with distinct Y positions.
			var distinctRows = hud.Buttons
				.Select(b => Mathf.RoundToInt(((RectTransform)b.transform).anchoredPosition.y))
				.Distinct()
				.OrderByDescending(y => y)
				.ToList();
			Check(hud.LastRowCount >= 2 && distinctRows.Count >= 2,
				"auto-wrap-15-buttons",
				$"rows={hud.LastRowCount} cols={hud.LastColumnCount} distinctY={string.Join(",", distinctRows)} screen={Screen.width}x{Screen.height}");

			// MaxSeparationCount = 0 merges all 5 vehicles back into 3 shared buttons.
			UserSettings.Instance.ButtonSettings.MaxSeparationCount = 0;
			yield return null;
			Check(hud.Buttons.Count == 3, "max-separation-zero-merges", $"count={hud.Buttons.Count}");

			UserSettings.Instance.ButtonSettings.MaxSeparationCount = 64;
			yield return null;
			Check(hud.Buttons.Count == 15, "max-separation-restored-splits", $"count={hud.Buttons.Count}");

			yield return StopSim();
		}

		private IEnumerator CheckThreeRowWrappingAndModes()
		{
			PartManager manager = PartManager.Instance;
			manager.LoadEmptyScene("ButtonListQA_Wrap30");
			yield return null;
			PartScene scene = manager.ActiveScene;

			// 10 vehicles * 3 triggerables = 30 buttons -> 3+ rows and vertical scroll cap.
			for (int v = 0; v < 10; v++)
			{
				int x = (v % 5) * 6;
				int y = 2 + (v / 5) * 6;
				Place(scene, PartType.WoodenFrame, 0, x, y);
				Place(scene, PartType.Fan, 0, x, y);
				Place(scene, PartType.WoodenFrame, 0, x + 1, y);
				Place(scene, PartType.MotorWheel, 0, x + 1, y);
				Place(scene, PartType.WoodenFrame, 0, x + 2, y);
				Place(scene, PartType.ElectricalPart, 4, x + 2, y);
			}

			yield return StartSim();

			PartButtonList hud = PartButtonList.Instance;
			Check(hud != null && hud.Buttons.Count == 30, "thirty-buttons-created", $"count={hud?.Buttons.Count}");
			if (hud == null) yield break;

			int balancedRows = hud.LastRowCount;
			int balancedCols = hud.LastColumnCount;
			ScrollRect scroll = hud.GetComponentInChildren<ScrollRect>();
			RectTransform scrollRect = scroll != null ? (RectTransform)scroll.transform : null;
			RectTransform contentRect = scroll != null ? scroll.content : null;
			Check(balancedRows >= 3 && contentRect != null && scrollRect != null
				&& contentRect.sizeDelta.y > scrollRect.sizeDelta.y
				&& scrollRect.sizeDelta.y <= 360.5f,
				"wrap-three-rows-scrollable",
				$"rows={balancedRows} cols={balancedCols} contentH={contentRect?.sizeDelta.y:F1} scrollH={scrollRect?.sizeDelta.y:F1}");

			UserSettings.Instance.ButtonSettings.LayoutMode = 1;
			yield return null;
			int compactCols = hud.LastColumnCount;
			Check(compactCols >= balancedCols, "layout-mode-1-fills-rows", $"mode0Cols={balancedCols} mode1Cols={compactCols}");

			UserSettings.Instance.ButtonSettings.LayoutMode = 0;
			yield return null;
			yield return StopSim();
		}

		private IEnumerator CheckColoredFrameButtonDyeing()
		{
			PartManager manager = PartManager.Instance;
			manager.LoadEmptyScene("ButtonListQA_Dye");
			yield return null;
			PartScene scene = manager.ActiveScene;

			// Vehicle 1: 2 Red switches, 1 Green switch, 1 Plain switch, 1 Red SPDT, 1 Blue Vcc, 1 Red VariableResistor.
			int redIdx = 12;   // hue = 0 (red)
			int greenIdx = 18; // hue = 6/18 (green)
			int blueIdx = 24;  // hue = 12/18 (blue)

			Place(scene, PartType.MetalFrame, redIdx, 0, 2);
			Place(scene, PartType.ElectricalPart, 4, 0, 2);

			Place(scene, PartType.MetalFrame, redIdx, 1, 2);
			Place(scene, PartType.ElectricalPart, 4, 1, 2);

			Place(scene, PartType.MetalFrame, greenIdx, 2, 2);
			Place(scene, PartType.ElectricalPart, 4, 2, 2);

			Place(scene, PartType.WoodenFrame, 0, 3, 2);
			Place(scene, PartType.ElectricalPart, 4, 3, 2);

			Place(scene, PartType.MetalFrame, redIdx, 4, 2);
			Place(scene, PartType.ElectricalPart, 5, 4, 2);

			Place(scene, PartType.MetalFrame, blueIdx, 5, 2);
			Place(scene, PartType.ElectricalPart, 21, 5, 2);

			Place(scene, PartType.MetalFrame, redIdx, 6, 2);
			Place(scene, PartType.ElectricalPart, 11, 6, 2);

			// Vehicle 2 (disconnected at x = 14): 1 Red switch (same color, different vehicle).
			Place(scene, PartType.MetalFrame, redIdx, 14, 2);
			Place(scene, PartType.ElectricalPart, 4, 14, 2);

			yield return StartSim();

			PartButtonList hud = PartButtonList.Instance;
			Check(hud != null, "dye-hud-created");
			if (hud == null) yield break;

			float4 red4 = ColoredFrame.GetColor(new PartTypeInfo(PartType.MetalFrame, redIdx));
			float4 green4 = ColoredFrame.GetColor(new PartTypeInfo(PartType.MetalFrame, greenIdx));
			float4 blue4 = ColoredFrame.GetColor(new PartTypeInfo(PartType.MetalFrame, blueIdx));
			Color redColor = new Color(red4.x, red4.y, red4.z, 0.7f);
			Color greenColor = new Color(green4.x, green4.y, green4.z, 0.7f);
			Color blueColor = new Color(blue4.x, blue4.y, blue4.z, 0.7f);

			var switchButtons = hud.Buttons.Where(b => b.Info.PartType == PartType.ElectricalPart && b.Info.PartIndex == 4).ToList();
			var spdtButtons = hud.Buttons.Where(b => b.Info.PartType == PartType.ElectricalPart && b.Info.PartIndex == 5).ToList();
			var vccButtons = hud.Buttons.Where(b => b.Info.PartType == PartType.ElectricalPart && b.Info.PartIndex == 21).ToList();
			var rheostatButtons = hud.Buttons.Where(b => b.Info.PartType == PartType.ElectricalPart && b.Info.PartIndex == 11).ToList();

			// Expected switch buttons: V1-Red (2 parts), V2-Red (1 part), V1-Green (1 part), V1-Plain (1 part) = 4 buttons.
			Check(switchButtons.Count == 4, "switch-buttons-split-by-color-and-vehicle", $"count={switchButtons.Count}");
			Check(spdtButtons.Count == 1 && vccButtons.Count == 1 && rheostatButtons.Count == 1,
				"spdt-vcc-rheostat-dyed-buttons-present",
				$"spdt={spdtButtons.Count} vcc={vccButtons.Count} rheostat={rheostatButtons.Count}");

			PartButton v1RedSwitch = switchButtons.FirstOrDefault(b => b.Parts.Count == 2 && ColorClose(b.DisabledColor, redColor));
			PartButton v2RedSwitch = switchButtons.FirstOrDefault(b => b.Parts.Count == 1 && ColorClose(b.DisabledColor, redColor));
			PartButton v1GreenSwitch = switchButtons.FirstOrDefault(b => b.Parts.Count == 1 && ColorClose(b.DisabledColor, greenColor));
			PartButton v1PlainSwitch = switchButtons.FirstOrDefault(b => b.Parts.Count == 1 && b.Info.ComponentRank >= 0);

			Check(v1RedSwitch != null, "v1-red-switches-merged-and-dyed");
			Check(v2RedSwitch != null, "v2-red-switch-separate-and-dyed");
			Check(v1GreenSwitch != null, "v1-green-switch-separate-and-dyed");
			Check(v1PlainSwitch != null, "v1-plain-switch-not-dyed");

			// Dyed buttons sort before regular non-dyed buttons.
			if (v1RedSwitch != null && v1PlainSwitch != null)
			{
				Check(hud.Buttons.IndexOf(v1RedSwitch) < hud.Buttons.IndexOf(v1PlainSwitch),
					"dyed-buttons-sort-before-regular",
					$"redIdx={hud.Buttons.IndexOf(v1RedSwitch)} plainIdx={hud.Buttons.IndexOf(v1PlainSwitch)}");
			}

			// Triggering V1 Red Switch toggles ONLY V1's 2 red switches.
			if (v1RedSwitch is PartTriggerButton redTrigger && v2RedSwitch != null && v1GreenSwitch != null && v1PlainSwitch != null)
			{
				EntityManager em = manager.System.EntityManager;
				redTrigger.OnTriggered();
				yield return null;
				bool v1RedOn = v1RedSwitch.Parts.All(p => BasePart.IsEnabled(p, em));
				bool othersOff = !v2RedSwitch.Parts.Any(p => BasePart.IsEnabled(p, em))
					&& !v1GreenSwitch.Parts.Any(p => BasePart.IsEnabled(p, em))
					&& !v1PlainSwitch.Parts.Any(p => BasePart.IsEnabled(p, em));
				Check(v1RedOn && othersOff, "v1-red-switch-trigger-isolated", $"v1RedOn={v1RedOn} othersOff={othersOff}");
			}

			// SPDT, Vcc, and VariableResistor slider button colors match their frames.
			if (spdtButtons.Count == 1)
			{
				Check(ColorClose(spdtButtons[0].DisabledColor, redColor), "spdt-dyed-red");
			}
			if (vccButtons.Count == 1)
			{
				Check(ColorClose(vccButtons[0].DisabledColor, blueColor), "vcc-dyed-blue");
			}
			if (rheostatButtons.Count == 1 && rheostatButtons[0] is PartSliderButton rheostatSlider)
			{
				bool sliderRed = ColorClose(rheostatSlider.DisabledColor, redColor);
				rheostatSlider.SetExpanded(true);
				yield return null;
				bool subButtonsRed = rheostatSlider.SubButtonCount == 3
					&& rheostatSlider.SubButtons.All(sb => ColorClose(sb.DisabledColor, redColor));
				rheostatSlider.SetExpanded(false);
				Check(sliderRed && subButtonsRed, "rheostat-slider-and-subbuttons-dyed-red",
					$"sliderRed={sliderRed} subButtonsRed={subButtonsRed}");
			}

			// Disabling SwitchColorSeparate merges Vehicle 1's 4 switches into 1 regular button (and Vehicle 2 keeps 1).
			UserSettings.Instance.ButtonSettings.SwitchColorSeparate = false;
			yield return null;
			var unseparatedSwitches = hud.Buttons.Where(b => b.Info.PartType == PartType.ElectricalPart && b.Info.PartIndex == 4).ToList();
			Check(unseparatedSwitches.Count == 2 && unseparatedSwitches.All(b => b.Info.ComponentRank >= 0),
				"switch-color-separate-off-merges-per-vehicle",
				$"count={unseparatedSwitches.Count}");

			UserSettings.Instance.ButtonSettings.SwitchColorSeparate = true;
			yield return null;
			yield return StopSim();
		}

		private IEnumerator CheckMidSimSeparation()
		{
			PartManager manager = PartManager.Instance;
			manager.LoadEmptyScene("ButtonListQA_MidSimSplit");
			yield return null;
			PartScene scene = manager.ActiveScene;

			// Two frames joined by a Kicker separator (Kicker#1 = AutoConnector/Separator? Use Kicker#0 or #1).
			// Kicker#0 is regular separator (fires and splits joints).
			Place(scene, PartType.WoodenFrame, 0, 0, 3);
			Place(scene, PartType.Fan, 0, 0, 3);
			Place(scene, PartType.Kicker, 0, 1, 3);
			Place(scene, PartType.WoodenFrame, 0, 2, 3);
			Place(scene, PartType.Fan, 0, 2, 3);

			yield return StartSim();

			PartButtonList hud = PartButtonList.Instance;
			Check(hud != null, "midsim-hud-created");
			if (hud == null) yield break;

			var fansBefore = hud.Buttons.Where(b => b.Info.PartType == PartType.Fan).ToList();
			var kickers = hud.Buttons.Where(b => b.Info.PartType == PartType.Kicker).ToList();
			Check(fansBefore.Count == 1 && fansBefore[0].Parts.Count == 2 && kickers.Count == 1,
				"midsim-starts-as-one-vehicle",
				$"fans={fansBefore.Count} fanParts={(fansBefore.Count > 0 ? fansBefore[0].Parts.Count : 0)} kickers={kickers.Count}");

			if (kickers.Count == 1 && kickers[0] is PartTriggerButton kickerBtn)
			{
				kickerBtn.OnTriggered();
				yield return new WaitForSeconds(0.15f);
				var fansAfter = hud.Buttons.Where(b => b.Info.PartType == PartType.Fan).ToList();
				Check(fansAfter.Count == 2 && fansAfter.All(b => b.Parts.Count == 1),
					"midsim-split-creates-two-independent-fan-buttons",
					$"fansAfter={fansAfter.Count} parts={string.Join(",", fansAfter.Select(b => b.Parts.Count))}");
			}

			yield return StopSim();
		}

		private static bool ColorClose(Color a, Color b, float tolerance = 0.05f)
		{
			return Mathf.Abs(a.r - b.r) <= tolerance
				&& Mathf.Abs(a.g - b.g) <= tolerance
				&& Mathf.Abs(a.b - b.b) <= tolerance
				&& Mathf.Abs(a.a - b.a) <= tolerance;
		}
	}
}
#endif
