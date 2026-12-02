#if UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using System.Linq;
using Bpsim.Parts;
using Bpsim.Parts.Gameplay;
using Bpsim.Parts.Simulation;
using Bpsim.Rendering;
using Bpsim.UI;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Physics;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UI;

namespace Bpsim.QA
{
	public sealed partial class PartGameplayQA
	{
		private static bool s_fuelControlInput;

		private IEnumerator FuelControlsRoutine()
		{
			var settings = UserSettings.Instance.SimulationSettings;
			SimulationType previousBackend = settings.SimulationType;
			bool previousStrength = settings.InfiniteConnectionStrength;
			UnityEngine.Random.State previousRandom = UnityEngine.Random.state;
			try
			{
				settings.InfiniteConnectionStrength = true;
				Line("fuel backend=" + settings.SimulationType);
				yield return Scenario("fuel", BuildFuelScene, TriggerFirst(PartType.JetEngine, 0), VerifyFuel);
				yield return Scenario("fueldry", BuildFuelScene, TriggerFuelDry, VerifyFuelDry, 1f);
				yield return JetCrossesZeroScenario();
				yield return Scenario("fuelvalve", BuildFuelValveScene, TriggerFuelValve, VerifyFuelValve, 0.8f);
				yield return Scenario("jetempty", BuildEmptyJetScene, TriggerEmptyJet, VerifyEmptyJet, 0.5f);
				yield return Scenario("jetdrytank", BuildFuelScene, EmptyTankAndTriggerJet, VerifyDryTankJet, 0.5f);
				yield return Scenario("jetengine", BuildJetEngineScene, TriggerFirst(PartType.JetEngine, 0), VerifyJetEngine);
				yield return Scenario("fuelcontrols", BuildFuelControlsScene, TriggerFuelControls, VerifyFuelControls, 0.10f);
				yield return Scenario("fuelimpact", BuildFuelImpactScene, TriggerFuelImpact, VerifyFuelImpact, 0.2f);
				yield return Scenario("jetreverse", BuildFuelScene, () =>
				{
					Entity jet = FindPart(PartType.JetEngine, 0);
					PartSimulation.SendButtonEvent(PartButtonEvent.CreateSliderEvent(jet, -3000f, 2));
					PartSimulation.ProcessTouch(jet);
				}, scene =>
				{
					Entity jet = FindPart(PartType.JetEngine, 0);
					var behavior = (JetEngineBehavior)PartGameplayManager.Instance.Find(jet);
					float speed = PartGameplayUtil.LinearVelocity(jet).x;
					bool okay = math.abs(behavior.RealForce + 750f) < 0.01f && speed > 1f;
					return $"{(okay ? "PASS" : "FAIL")} reverse force={behavior.RealForce:F1} vx={speed:F1}";
				}, 0.12f);
				yield return Scenario("jetheat", scene =>
				{
					Place(scene, PartType.JetEngine, 4, 0, 0, 1);
					Place(scene, PartType.JetEngine, 2, 1, 0, 0);
					Place(scene, PartType.JetEngine, 0, 2, 0, 0);
				}, () =>
				{
					UnityEngine.Random.InitState(61);
					Entity jet = FindPart(PartType.JetEngine, 0);
					PartSimulation.SendButtonEvent(PartButtonEvent.CreateSliderEvent(jet, 3000f, 2));
					PartSimulation.ProcessTouch(jet);
				}, scene =>
				{
					int joints = PartGameplayUtil.Simulator.Joints.Length;
					return $"{(joints < 2 ? "PASS" : "FAIL")} exhaust damage with unbreakable constraint thresholds joints={joints}";
				}, 0.9f);
				foreach (var backend in new[] { SimulationType.UnityPhysics, SimulationType.HavokPhysics, SimulationType.AnvilPhysics })
				{
					if (backend == previousBackend) continue;
					settings.SimulationType = backend;
					Line("fuel backend=" + backend);
					yield return Scenario("fuel-" + backend, BuildFuelScene, TriggerFirst(PartType.JetEngine, 0), VerifyFuel, 0.5f);
				}
			}
			finally
			{
				settings.SimulationType = previousBackend;
				settings.InfiniteConnectionStrength = previousStrength;
				UnityEngine.Random.state = previousRandom;
			}
		}

		private IEnumerator JetCrossesZeroScenario()
		{
			string result = "FAIL zero-thrust checks did not finish";
			yield return Scenario("jet-crosses-zero", BuildFuelScene,
				() => StartCoroutine(CheckJetCrossesZero(value => result = value)), _ => result, 0.5f);
		}

		private static IEnumerator CheckJetCrossesZero(Action<string> finish)
		{
			Entity jet = FindPart(PartType.JetEngine, 0);
			Entity tank = FindPart(PartType.JetEngine, 4);
			var behavior = (JetEngineBehavior)PartGameplayManager.Instance.Find(jet);
			SetForce(100f);
			PartSimulation.ProcessTouch(jet);
			yield return new UnityEngine.WaitForSeconds(0.06f);
			bool forward = behavior.Enabled && math.abs(behavior.RealForce - 100f) < 0.01f;
			SetForce(0f);
			yield return new UnityEngine.WaitForSeconds(0.06f);
			FuelConsumer idle = PartGameplayUtil.Em.GetComponentData<FuelConsumer>(jet);
			bool zero = behavior.Enabled && behavior.RealForce == 0f && idle.Supplied == idle.Required && idle.Required > 0f;
			SetForce(-100f);
			yield return new UnityEngine.WaitForSeconds(0.06f);
			bool reverse = behavior.Enabled && math.abs(behavior.RealForce + 50f) < 0.01f;
			SetForce(0f);
			var fuel = PartGameplayUtil.Em.GetComponentData<FuelContainer>(tank);
			fuel.Amount = 0f;
			PartGameplayUtil.Em.SetComponentData(tank, fuel);
			yield return new UnityEngine.WaitForSeconds(0.06f);
			bool dry = !behavior.Enabled && behavior.RealForce == 0f;
			finish($"{(forward && zero && reverse && dry ? "PASS" : "FAIL")} zero thrust forward={forward} idle={zero} reverse={reverse} dry={dry}");

			void SetForce(float value) => PartSimulation.SendButtonEvent(PartButtonEvent.CreateSliderEvent(jet, value, 2));
		}

		private static void BuildFuelControlsScene(PartScene scene)
		{
			Place(scene, PartType.JetEngine, 4, -2, 0, 1);
			Place(scene, PartType.JetEngine, 5, -1, 0, 0);
			Place(scene, PartType.JetEngine, 3, 0, 0, 0);
			Place(scene, PartType.JetEngine, 1, 0, 1, 1);
			Place(scene, PartType.MetalFrame, 0, -2, -1, 0);
			Place(scene, PartType.Engine, 0, -2, -1, 0);
			EntityManager em = scene.System.EntityManager;
			PartTypeInfo vectorJet = new PartTypeInfo(PartType.JetEngine, 1);
			foreach (Entity part in scene.Unmanaged.Parts)
				if (em.GetComponentData<PartTypeValue>(part).Value == vectorJet)
					PartJetSettings.Apply(em, part, PartJetSettings.Clamp(vectorJet, 1300f, 10f));
			using var units = new NativeArray<Schematics.Unit>(scene.Unmanaged.Parts.Length, Allocator.TempJob);
			IJobExtensions.Run(PartSceneJobs.SaveParts(scene.Unmanaged.Parts, units));
			Schematics preset = Schematics.FromNative(units);
			foreach (SchematicsFormat format in new[] { SchematicsFormat.Json, SchematicsFormat.Csv, SchematicsFormat.Xml, SchematicsFormat.BpirCsv })
			{
				using var stream = new MemoryStream();
				ISchematicsLoader loader = Schematics.CreateLoader(format);
				loader.Write(stream, preset);
				stream.Position = 0;
				Schematics.Unit saved = loader.Read(stream).Units.Single(unit => unit.Type == (int)PartType.JetEngine && unit.Index == 1);
				Line($"   result: {(saved.HasJetSettings && saved.JetForce == 1300f && saved.JetAngle == 10f ? "PASS" : "FAIL")} preset {format}");
			}
		}

		private static void TriggerFuelControls()
		{
			s_fuelControlInput = false;
			EntityManager em = PartGameplayUtil.Em;
			Entity valve = FindPart(PartType.JetEngine, 5);
			Entity jet = FindPart(PartType.JetEngine, 1);
			var behavior = (JetEngineBehavior)PartGameplayManager.Instance.Find(jet);
			var hud = PartButtonList.Instance;
			bool startsClosed = !BasePart.IsEnabled(valve, em) && !BasePart.IsTriggerable(em.GetAspect<PartAspect>(jet));
			bool preset = behavior.RequestedForce == 1300f && behavior.AngleDegrees == 10f;
			Keyboard keyboard = InputSystem.AddDevice<Keyboard>();
			try
			{
				int index = hud.Buttons.FindIndex(button => button.Info.PartType == PartType.JetEngine && button.Info.ButtonIndex == 4);
				if (index < 0 || index >= 26) throw new InvalidOperationException("valve shortcut is outside page one");
				InputSystem.QueueStateEvent(keyboard, new KeyboardState((Key)((int)Key.A + index)));
				InputSystem.Update();
				hud.SendMessage("Update");
			}
			finally { InputSystem.RemoveDevice(keyboard); }
			hud.SendMessage("Update");
			Press(0);
			bool started = behavior.Enabled;
			Press(1);
			bool stopped = !behavior.Enabled;
			Press(1);
			Press(2);
			var force = hud.SelectedButton as PartSliderButton;
			if (force?.UpButton == null) throw new InvalidOperationException("missing thrust slider pointer controls");
			Keyboard arrowKeyboard = InputSystem.AddDevice<Keyboard>();
			try
			{
				InputSystem.QueueStateEvent(arrowKeyboard, new KeyboardState(Key.UpArrow));
				InputSystem.Update();
				force.SendMessage("Update");
			}
			finally { InputSystem.RemoveDevice(arrowKeyboard); }
			Press(3);
			var angle = hud.SelectedButton as PartSliderButton;
			if (angle?.DownButton == null) throw new InvalidOperationException("missing angle slider pointer controls");
			bool order = hud.Buttons.IndexOf(force) < hud.Buttons.IndexOf(angle);
			bool icons = hud.Buttons.Where(button => button.Info.PartType == PartType.JetEngine)
				.All(button => button.transform.Find("PartTexture").GetComponent<RawImage>().enabled);
			force.SetExpanded(true);
			bool expanded = force.SubButtonCount == 3
				&& force.SubButtons.All(button => button.transform.Find("PartTexture").GetComponent<RawImage>().enabled);
			force.SetExpanded(false);
			PartSimulation.SendButtonEvent(PartButtonEvent.CreateSliderEvent(jet, 25f, angle.Info.ButtonIndex));
			s_fuelControlInput = startsClosed && preset && started && stopped && icons && expanded && order
				&& behavior.Enabled && behavior.RequestedForce == 1400f;

			void Press(int id)
			{
				int position = hud.Buttons.FindIndex(button => button.Info.PartType == PartType.JetEngine && button.Info.ButtonIndex == id);
				if (position < 0) throw new InvalidOperationException("missing fuel button " + id);
				hud.SelectShortcut(position % 26, position / 26);
			}
		}

		private static string VerifyFuelControls(PartScene scene)
		{
			EntityManager em = PartGameplayUtil.Em;
			Entity jet = FindPart(PartType.JetEngine, 1);
			Entity tank = FindPart(PartType.JetEngine, 4);
			Entity tube = FindPart(PartType.JetEngine, 3);
			var behavior = (JetEngineBehavior)PartGameplayManager.Instance.Find(jet);
			FuelContainer fuel = em.GetComponentData<FuelContainer>(tank);
			float mass = math.rcp(em.GetComponentData<PhysicsMass>(tank).InverseMass);
			bool force = math.abs(behavior.RealForce - 1400f * math.cos(math.radians(25f))) < 0.01f;
			bool visual = em.GetBuffer<LinkedEntityGroup>(tube).AsNativeArray().ToArray().Any(link =>
				em.HasComponent<FuelTubeVisual>(link.Value) && em.HasComponent<SpriteID>(link.Value)
				&& em.GetComponentData<SpriteID>(link.Value).Value == SpriteManager.Instance.GetID("FuelTube_Sprite_2"));
			bool refuel = fuel.Amount < fuel.Capacity && fuel.Amount > fuel.Capacity - 0.03f && fuel.SuppliedStep > 0f;
			bool passed = s_fuelControlInput && force && visual && refuel && math.abs(mass - (2f + fuel.Amount)) < 0.001f;
			return $"{(passed ? "PASS" : "FAIL")} controls={s_fuelControlInput} vectorForce={force} elbow={visual} refill={refuel} amount={fuel.Amount:F4} mass={mass:F4}";
		}

		private static void BuildFuelImpactScene(PartScene scene)
		{
			Place(scene, PartType.JetEngine, 4, 0, 0, 0);
			Place(scene, PartType.JetEngine, 4, 16, 0, 1);
		}

		private static void TriggerFuelImpact()
		{
			foreach (Entity part in PartGameplayUtil.Simulator.Parts)
				if (PartGameplayManager.Instance.Find(part) is FuelBoxBehavior box) box.OnImpact(350f, 10f);
		}

		private static string VerifyFuelImpact(PartScene scene)
		{
			int survivors = PartGameplayUtil.Simulator.Parts.Length;
			Entity tank = FindPart(PartType.JetEngine, 4);
			bool safeTank = tank != Entity.Null && PartGameplayUtil.Em.GetComponentData<PartTransform>(tank).Rotation == 1;
			return $"{(survivors == 1 && safeTank ? "PASS" : "FAIL")} tank impact survivors={survivors} protected={safeTank}";
		}
	}
}
#endif
