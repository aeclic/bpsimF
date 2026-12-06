using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using Bpsim.Parts;
using Bpsim.Parts.Gameplay;
using Bpsim.Parts.Simulation;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Physics;
using Unity.Physics.Systems;
using Unity.Transforms;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Bpsim.Perf
{
	/// <summary>
	/// Detailed per-system & per-phase Havok profiler tailored to Angel saves (2k / 5k / 10k / 20k).
	/// Measures StartSimulation + individual FixedStep / Physics / Gameplay / Transform systems
	/// without modifying any user save file or persistent settings.
	/// </summary>
	public static class HavokAngelProfiler
	{
		private sealed class Runner : MonoBehaviour { }

		private static Runner s_runner;
		private static string s_status = "idle";
		private static string s_report = "";

		private static readonly FieldInfo s_masterListField =
			typeof(ComponentSystemGroup).GetField("m_MasterUpdateList", BindingFlags.Instance | BindingFlags.NonPublic);
		private static readonly FieldInfo s_managedListField =
			typeof(ComponentSystemGroup).GetField("m_managedSystemsToUpdate", BindingFlags.Instance | BindingFlags.NonPublic);
		private static readonly FieldInfo s_unmanagedListField =
			typeof(ComponentSystemGroup).GetField("m_UnmanagedSystemsToUpdate", BindingFlags.Instance | BindingFlags.NonPublic);
		private static readonly FieldInfo s_updateIndexDataField =
			typeof(ComponentSystemGroup).Assembly.GetType("Unity.Entities.UpdateIndex")
				.GetField("Data", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

		public static string Status() => s_status;
		public static string Report() => s_report;

		public static string Run(string file = "perf/angel_2k.csv", int warmup = 6, int steps = 12, string backend = "HavokPhysics")
		{
			if (!Application.isPlaying) return "error: must be in Play Mode";
			if (s_runner == null)
			{
				var go = new GameObject("[HavokAngelProfiler]") { hideFlags = HideFlags.DontSave };
				UnityEngine.Object.DontDestroyOnLoad(go);
				s_runner = go.AddComponent<Runner>();
			}
			s_status = "running";
			s_report = "";
			s_runner.StopAllCoroutines();
			s_runner.StartCoroutine(RunRoutine(file, warmup, steps, backend));
			return "started: " + file + " (" + backend + ")";
		}

		private struct StepEntry
		{
			public string Name;
			public ComponentSystemBase Managed;
			public SystemHandle Unmanaged;
			public bool IsManaged;
		}

		private static void CollectGroupSystems(ComponentSystemGroup group, string prefix, World world, List<StepEntry> output, HashSet<string> expandGroups)
		{
			if (group == null) return;
			group.SortSystems();
			var managed = (List<ComponentSystemBase>)s_managedListField.GetValue(group);
			var unmanagedBox = (UnsafeList<SystemHandle>)s_unmanagedListField.GetValue(group);
			object masterBox = s_masterListField.GetValue(group);
			var masterLenProp = masterBox.GetType().GetProperty("Length");
			int count = (int)masterLenProp.GetValue(masterBox);
			var masterItemProp = masterBox.GetType().GetProperty("Item");
			var isManagedProp = s_updateIndexDataField.DeclaringType.GetProperty("IsManaged");
			var indexProp = s_updateIndexDataField.DeclaringType.GetProperty("Index");

			for (int i = 0; i < count; i++)
			{
				object entry = masterItemProp.GetValue(masterBox, new object[] { i });
				bool isManaged = (bool)isManagedProp.GetValue(entry);
				int idx = (int)indexProp.GetValue(entry);
				if (isManaged)
				{
					var sys = managed[idx];
					if (sys == null) continue;
					string typeName = sys.GetType().Name;
					if (sys is ComponentSystemGroup subGroup && expandGroups.Contains(typeName))
					{
						CollectGroupSystems(subGroup, prefix + typeName + ".", world, output, expandGroups);
					}
					else
					{
						output.Add(new StepEntry { Name = prefix + typeName, Managed = sys, IsManaged = true });
					}
				}
				else
				{
					SystemHandle h = unmanagedBox[idx];
					string typeName = world.Unmanaged.ResolveSystemStateRef(h).DebugName.ToString();
					int dot = typeName.LastIndexOf('.');
					if (dot >= 0 && dot + 1 < typeName.Length) typeName = typeName.Substring(dot + 1);
					output.Add(new StepEntry { Name = prefix + typeName, Unmanaged = h, IsManaged = false });
				}
			}
		}

		private static IEnumerator RunRoutine(string file, int warmup, int steps, string backend)
		{
			var sb = new StringBuilder();
			PartManager manager = PartManager.Instance;
			if (manager == null)
			{
				s_status = "error: no PartManager";
				yield break;
			}
			if (manager.IsSimulating)
			{
				manager.EndSimulation();
				yield return null;
			}

			string path = Path.IsPathRooted(file) ? file : Path.Combine(Directory.GetCurrentDirectory(), file);
			if (!File.Exists(path))
			{
				s_status = "error: file not found " + path;
				yield break;
			}

			var settings = UserSettings.Instance.SimulationSettings;
			var prevBackend = settings.SimulationType;
			var prevMega = settings.MegaStructure;
			int prevScene = manager.ActiveScene != null ? manager.ActiveScene.SceneID : -1;
			PartScene loadedScene = null;
			Action<PartScene> onLoaded = s => loadedScene = s;

			SimulationType simType = SimulationType.HavokPhysics;
			if (!string.IsNullOrEmpty(backend) && Enum.TryParse(backend, true, out SimulationType parsed))
				simType = parsed;
			settings.SimulationType = simType;
			settings.MegaStructure = false;

			manager.SceneLoaded += onLoaded;
			try
			{
				using var fs = File.OpenRead(path);
				manager.LoadScene(fs, Path.GetFileNameWithoutExtension(path), SchematicsFormat.Csv);
			}
			finally
			{
				manager.SceneLoaded -= onLoaded;
			}

			if (loadedScene == null)
			{
				settings.SimulationType = prevBackend;
				settings.MegaStructure = prevMega;
				s_status = "error: failed to load scene";
				yield break;
			}

			manager.SelectScene(loadedScene.SceneID);
			yield return null;
			yield return null;

			try
			{
				ExecuteProfile(sb, manager, settings, file, warmup, steps);
			}
			catch (Exception ex)
			{
				sb.AppendLine("EXCEPTION: " + ex);
			}
			finally
			{
				if (manager.IsSimulating) manager.EndSimulation();
				if (loadedScene != null) manager.UnloadScene(loadedScene.SceneID);
				if (prevScene >= 0)
				{
					try { manager.SelectScene(prevScene); } catch { }
				}
				settings.SimulationType = prevBackend;
				settings.MegaStructure = prevMega;
			}

			s_report = sb.ToString();
			s_status = "done";
			Debug.Log(s_report);
		}

		private static void ExecuteProfile(StringBuilder sb, PartManager manager, SimulationSettings settings, string file, int warmup, int steps)
		{
			Stopwatch swStart = Stopwatch.StartNew();
			manager.StartSimulation();
			swStart.Stop();

			World world = World.DefaultGameObjectInjectionWorld;
			var em = world.EntityManager;
			var sim = manager.PartSimulator.Unmanaged;

			var fixedGroup = world.GetExistingSystemManaged<FixedStepSimulationSystemGroup>();
			var physicsGroup = world.GetExistingSystemManaged<PhysicsSystemGroup>();
			var beginFixedEcb = world.GetExistingSystemManaged<BeginFixedStepSimulationEntityCommandBufferSystem>();
			var endFixedEcb = world.GetExistingSystemManaged<EndFixedStepSimulationEntityCommandBufferSystem>();
			var transformGroup = world.GetExistingSystemManaged<TransformSystemGroup>();
			var gameplay = PartGameplayManager.Instance;

			bool prevFixedEnabled = fixedGroup.Enabled;
			fixedGroup.Enabled = false;
			bool prevGameplayEnabled = gameplay != null && gameplay.enabled;
			if (gameplay != null) gameplay.enabled = false;

			try
			{
				double elapsed = world.Time.ElapsedTime;
				float dt = settings.FixedTimeStep > 0 ? settings.FixedTimeStep : 0.02f;

				var entries = new List<StepEntry>();
				var expand = new HashSet<string>
				{
					"PhysicsInitializeGroup",
					"PhysicsInitializeGroupInternal",
					"PhysicsSimulationGroup",
					"PhysicsCreateBodyPairsGroup",
					"PhysicsCreateContactsGroup",
					"PhysicsCreateJacobiansGroup",
					"PhysicsSolveAndIntegrateGroup",
					"BeforePhysicsSystemGroup",
					"AfterPhysicsSystemGroup",
					"PartSimulationSystemGroup"
				};
				CollectGroupSystems(physicsGroup, "", world, entries, expand);
				var transformEntries = new List<StepEntry>();
				CollectGroupSystems(transformGroup, "[Transform].", world, transformEntries, new HashSet<string>());

				// Warmup steps (step 0 includes FrameJointSystem - profile step 0 per-system!)
				double firstStepMs = 0;
				var firstStepTimings = new List<KeyValuePair<string, double>>();
				for (int w = 0; w < warmup; w++)
				{
					elapsed += dt;
					world.SetTime(new Unity.Core.TimeData(elapsed, dt));
					if (w == 0)
					{
						long fs0 = Stopwatch.GetTimestamp();
						if (beginFixedEcb != null) beginFixedEcb.Update();
						for (int e = 0; e < entries.Count; e++)
						{
							var entry = entries[e];
							if (entry.IsManaged)
							{
								if (!entry.Managed.Enabled) continue;
								long a = Stopwatch.GetTimestamp();
								entry.Managed.Update();
								em.CompleteAllTrackedJobs();
								long b = Stopwatch.GetTimestamp();
								double ms = (b - a) * 1000.0 / Stopwatch.Frequency;
								if (ms >= 1.0) firstStepTimings.Add(new KeyValuePair<string, double>(entry.Name, ms));
							}
							else
							{
								ref SystemState st = ref world.Unmanaged.ResolveSystemStateRef(entry.Unmanaged);
								if (!st.Enabled) continue;
								long a = Stopwatch.GetTimestamp();
								entry.Unmanaged.Update(world.Unmanaged);
								em.CompleteAllTrackedJobs();
								long b = Stopwatch.GetTimestamp();
								double ms = (b - a) * 1000.0 / Stopwatch.Frequency;
								if (ms >= 1.0) firstStepTimings.Add(new KeyValuePair<string, double>(entry.Name, ms));
							}
						}
						if (endFixedEcb != null) { endFixedEcb.Update(); em.CompleteAllTrackedJobs(); }
						long fs1 = Stopwatch.GetTimestamp();
						firstStepMs = (fs1 - fs0) * 1000.0 / Stopwatch.Frequency;
					}
					else
					{
						if (beginFixedEcb != null) beginFixedEcb.Update();
						physicsGroup.Update();
						if (endFixedEcb != null) endFixedEcb.Update();
						em.CompleteAllTrackedJobs();
					}
				}

				int partsCount = sim.Parts.Length;
				int jointsCount = sim.Joints.Length;
				int compsCount = sim.ConnectedComponents.Length;
				int dynBodies = 0, staticBodies = 0, pwJoints = 0;
				if (em.CreateEntityQuery(ComponentType.ReadOnly<PhysicsWorldSingleton>()).TryGetSingleton(out PhysicsWorldSingleton pws))
				{
					dynBodies = pws.PhysicsWorld.NumDynamicBodies;
					staticBodies = pws.PhysicsWorld.NumStaticBodies;
					pwJoints = pws.PhysicsWorld.NumJoints;
				}

				// 1. Measure full un-instrumented PhysicsSystemGroup step (true parallel wall-clock)
				double fullStepSum = 0;
				double fullStepMax = 0;
				double anvilWaitSum = 0, anvilSyncToSum = 0, anvilStepSum = 0, anvilSyncFromSum = 0, anvilTreeSum = 0;
				double b3StepSum = 0, b3PairsSum = 0, b3CollideSum = 0, b3SolveSum = 0, b3BuildIslandsSum = 0, b3SolveConstraintsSum = 0, b3BroadphaseSum = 0;
				var fullSamples = new double[steps];
				for (int i = 0; i < steps; i++)
				{
					elapsed += dt;
					world.SetTime(new Unity.Core.TimeData(elapsed, dt));
					long t0 = Stopwatch.GetTimestamp();
					if (beginFixedEcb != null) beginFixedEcb.Update();
					physicsGroup.Update();
					if (endFixedEcb != null) endFixedEcb.Update();
					em.CompleteAllTrackedJobs();
					long t1 = Stopwatch.GetTimestamp();
					double ms = (t1 - t0) * 1000.0 / Stopwatch.Frequency;
					fullSamples[i] = ms;
					fullStepSum += ms;
					if (ms > fullStepMax) fullStepMax = ms;
					if (Bpsim.Physics.Anvil.AnvilStepSystem.Active)
					{
						anvilWaitSum += Bpsim.Physics.Anvil.AnvilStepSystem.LastWorldBuildWaitMs;
						anvilSyncToSum += Bpsim.Physics.Anvil.AnvilStepSystem.LastSyncToMs;
						anvilStepSum += Bpsim.Physics.Anvil.AnvilStepSystem.LastStepMs;
						anvilSyncFromSum += Bpsim.Physics.Anvil.AnvilStepSystem.LastSyncFromMs;
						anvilTreeSum += Bpsim.Physics.Anvil.AnvilStepSystem.LastTreeMs;
						var p = Bpsim.Physics.Anvil.AnvilStepSystem.LastProfile;
						b3StepSum += p.step;
						b3PairsSum += p.pairs;
						b3CollideSum += p.collide;
						b3SolveSum += p.solve;
						b3BuildIslandsSum += p.solverSetup;
						b3SolveConstraintsSum += p.constraints;
						b3BroadphaseSum += p.refit;
					}
				}
				Array.Sort(fullSamples);
				double fullP50 = fullSamples[steps / 2];

				// 2. Measure fine-grained per-system breakdown in exact execution order
				var timings = new Dictionary<string, double>();
				void AddTime(string key, double ms)
				{
					timings[key] = timings.TryGetValue(key, out double cur) ? cur + ms : ms;
				}

				int detailSteps = System.Math.Min(steps, 6);
				var gameplayFixed = typeof(PartGameplayManager).GetMethod("FixedUpdate", BindingFlags.Instance | BindingFlags.NonPublic);
				var behaviorsField = typeof(PartGameplayManager).GetField("m_behaviors", BindingFlags.Instance | BindingFlags.NonPublic);
				var behaviorTimings = new Dictionary<string, double>();
				var behaviorCounts = new Dictionary<string, int>();

				for (int i = 0; i < detailSteps; i++)
				{
					elapsed += dt;
					world.SetTime(new Unity.Core.TimeData(elapsed, dt));

					for (int e = 0; e < entries.Count; e++)
					{
						var entry = entries[e];
						if (entry.IsManaged)
						{
							if (!entry.Managed.Enabled) continue;
							long a = Stopwatch.GetTimestamp();
							entry.Managed.Update();
							em.CompleteAllTrackedJobs();
							long b = Stopwatch.GetTimestamp();
							double ms = (b - a) * 1000.0 / Stopwatch.Frequency;
							AddTime(entry.Name, ms);
						}
						else
						{
							ref SystemState st = ref world.Unmanaged.ResolveSystemStateRef(entry.Unmanaged);
							if (!st.Enabled) continue;
							long a = Stopwatch.GetTimestamp();
							entry.Unmanaged.Update(world.Unmanaged);
							em.CompleteAllTrackedJobs();
							long b = Stopwatch.GetTimestamp();
							double ms = (b - a) * 1000.0 / Stopwatch.Frequency;
							AddTime(entry.Name, ms);
						}
					}

					if (gameplay != null && gameplayFixed != null)
					{
						long a = Stopwatch.GetTimestamp();
						gameplayFixed.Invoke(gameplay, null);
						long b = Stopwatch.GetTimestamp();
						AddTime("[Gameplay] PartGameplayManager.FixedUpdate", (b - a) * 1000.0 / Stopwatch.Frequency);
					}

					for (int e = 0; e < transformEntries.Count; e++)
					{
						var entry = transformEntries[e];
						if (entry.IsManaged)
						{
							if (!entry.Managed.Enabled) continue;
							long a = Stopwatch.GetTimestamp();
							entry.Managed.Update();
							em.CompleteAllTrackedJobs();
							long b = Stopwatch.GetTimestamp();
							AddTime(entry.Name, (b - a) * 1000.0 / Stopwatch.Frequency);
						}
						else
						{
							ref SystemState st = ref world.Unmanaged.ResolveSystemStateRef(entry.Unmanaged);
							if (!st.Enabled) continue;
							long a = Stopwatch.GetTimestamp();
							entry.Unmanaged.Update(world.Unmanaged);
							em.CompleteAllTrackedJobs();
							long b = Stopwatch.GetTimestamp();
							AddTime(entry.Name, (b - a) * 1000.0 / Stopwatch.Frequency);
						}
					}
				}

				// One extra attributed gameplay tick to break down m_behaviors + BpleLightRuntime
				if (gameplay != null && behaviorsField != null)
				{
					var map = behaviorsField.GetValue(gameplay) as Dictionary<Entity, PartBehavior>;
					if (map != null)
					{
						ComponentPowerCache.AdvanceToken();
						foreach (var kv in map)
						{
							string k = kv.Value.GetType().Name;
							behaviorCounts[k] = behaviorCounts.TryGetValue(k, out int c) ? c + 1 : 1;
							long a = Stopwatch.GetTimestamp();
							if (em.Exists(kv.Key)) kv.Value.Tick(dt);
							long b = Stopwatch.GetTimestamp();
							double ms = (b - a) * 1000.0 / Stopwatch.Frequency;
							behaviorTimings[k] = behaviorTimings.TryGetValue(k, out double cur) ? cur + ms : ms;
						}
						var lightType = typeof(PartGameplayManager).Assembly.GetType("Bpsim.Parts.Gameplay.BpleLightRuntime");
						var lightRt = lightType?.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
						if (lightRt != null)
						{
							var stepMethod = lightType.GetMethod("Step", BindingFlags.Public | BindingFlags.Instance);
							var cntProp = lightType.GetProperty("SourceCount", BindingFlags.Public | BindingFlags.Instance);
							long a = Stopwatch.GetTimestamp();
							stepMethod?.Invoke(lightRt, new object[] { dt });
							long b = Stopwatch.GetTimestamp();
							behaviorTimings["BpleLightRuntime.Step"] = (b - a) * 1000.0 / Stopwatch.Frequency;
							behaviorCounts["BpleLightRuntime.Step"] = cntProp != null ? (int)cntProp.GetValue(lightRt) : 0;
						}
					}
				}

				// 3. Physics integrity snapshot
				int nanCount = 0;
				float maxSpeed = 0f;
				float minY = float.MaxValue;
				float maxY = float.MinValue;
				for (int i = 0; i < sim.Parts.Length; i++)
				{
					var ent = sim.Parts[i];
					if (!em.Exists(ent)) continue;
					if (em.HasComponent<LocalTransform>(ent))
					{
						float3 p = em.GetComponentData<LocalTransform>(ent).Position;
						if (math.any(math.isnan(p)) || math.any(math.isinf(p))) nanCount++;
						else
						{
							if (p.y < minY) minY = p.y;
							if (p.y > maxY) maxY = p.y;
						}
					}
					if (em.HasComponent<PhysicsVelocity>(ent))
					{
						float sp = math.length(em.GetComponentData<PhysicsVelocity>(ent).Linear);
						if (!float.IsNaN(sp) && sp > maxSpeed) maxSpeed = sp;
					}
				}

				sb.AppendLine($"=== HavokAngelProfiler ({settings.SimulationType}): {file} ===");
				sb.AppendLine($"Parts={partsCount} DynBodies={dynBodies} StaticBodies={staticBodies} EcsJoints={jointsCount} PWJoints={pwJoints} Comps={compsCount}");
				sb.AppendLine($"StartSimulation={swStart.Elapsed.TotalMilliseconds:F1}ms  FirstStep(incl FrameJoints)={firstStepMs:F1}ms");
				sb.AppendLine($"PhysicsSystemGroup FullStep: avg={fullStepSum / steps:F2}ms p50={fullP50:F2}ms max={fullStepMax:F2}ms (n={steps})");
				if (Bpsim.Physics.Anvil.AnvilStepSystem.Active)
				{
					sb.AppendLine($"Anvil Breakdown (avg n={steps}): wait={anvilWaitSum / steps:F2}ms syncTo={anvilSyncToSum / steps:F2}ms step={anvilStepSum / steps:F2}ms syncFrom={anvilSyncFromSum / steps:F2}ms tree={anvilTreeSum / steps:F2}ms");
					sb.AppendLine($"Anvil Native b3Profile: step={b3StepSum / steps:F2}ms pairs={b3PairsSum / steps:F2}ms collide={b3CollideSum / steps:F2}ms solve={b3SolveSum / steps:F2}ms setup={b3BuildIslandsSum / steps:F2}ms constraints={b3SolveConstraintsSum / steps:F2}ms refit={b3BroadphaseSum / steps:F2}ms workers={Bpsim.Physics.Anvil.AnvilStepSystem.WorkerCount} bridge={Bpsim.Physics.Anvil.AnvilWorld.NativeBridgeVersion}");
				}
				sb.AppendLine($"Integrity: NaN={nanCount} maxSpeed={maxSpeed:F2} yRange=[{minY:F2}, {maxY:F2}]");
				sb.AppendLine($"Per-system avg (detailSteps={detailSteps}, serialized for attribution):");
				var sorted = new List<KeyValuePair<string, double>>(timings);
				sorted.Sort((a, b) => b.Value.CompareTo(a.Value));
				foreach (var kv in sorted)
				{
					double avg = kv.Value / detailSteps;
					if (avg < 0.05) continue;
					sb.AppendLine($"  {kv.Key,-66} {avg,8:F2} ms");
				}
				if (firstStepTimings.Count > 0)
				{
					firstStepTimings.Sort((a, b) => b.Value.CompareTo(a.Value));
					sb.AppendLine("FirstStep breakdown (>=1ms):");
					for (int k = 0; k < System.Math.Min(firstStepTimings.Count, 12); k++)
						sb.AppendLine($"  {firstStepTimings[k].Key,-66} {firstStepTimings[k].Value,8:F1} ms");
				}
				if (behaviorTimings.Count > 0)
				{
					var bSorted = new List<KeyValuePair<string, double>>(behaviorTimings);
					bSorted.Sort((a, b) => b.Value.CompareTo(a.Value));
					sb.AppendLine("Gameplay FixedUpdate breakdown (1 step):");
					foreach (var kv in bSorted)
					{
						if (kv.Value < 0.05) continue;
						int cnt = behaviorCounts.TryGetValue(kv.Key, out int c) ? c : 0;
						sb.AppendLine($"  {kv.Key,-40} (n={cnt,5}) {kv.Value,8:F2} ms");
					}
				}
			}
			finally
			{
				fixedGroup.Enabled = prevFixedEnabled;
				if (gameplay != null) gameplay.enabled = prevGameplayEnabled;
			}
		}
	}
}
