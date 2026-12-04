using Bpsim.Collections;
using Bpsim.Parts.Gameplay;
using Bpsim.UI;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Physics;
using Unity.Transforms;
using UnityEngine;

namespace Bpsim.Parts.Simulation
{
	public static class PartSimulation
	{
		public static void SendButtonEvent(PartButtonEvent partButtonEvent)
		{
			if (PartManager.Instance == null || !PartManager.Instance.IsSimulating) return;
			EntityManager em = PartManager.Instance.System.EntityManager;
			if (Bpsim.Mods.ModPartButtons.TryHandleButtonEvent(partButtonEvent, em))
			{
				return;
			}
			if (partButtonEvent.PartButtonType == PartButtonType.Trigger)
			{
				if (partButtonEvent.ButtonIndex != 0 && PartGameplayManager.Instance != null && PartGameplayManager.Instance.HasBehavior(partButtonEvent.Part))
				{
					PartGameplayManager.Instance.Trigger(partButtonEvent.Part, partButtonEvent.ButtonIndex);
					return;
				}
				ProcessTouch(partButtonEvent.Part);
			}
			else if (partButtonEvent.PartButtonType == PartButtonType.Slider
				&& PartGameplayManager.Instance?.Find(partButtonEvent.Part) is JetEngineBehavior jet)
			{
				jet.SetSlider(partButtonEvent.ButtonIndex, partButtonEvent.SliderValue);
			}
			else if (partButtonEvent.PartButtonType == PartButtonType.Slider
				&& Bpsim.Parts.Gameplay.PartGameplayManager.Instance?.Find(partButtonEvent.Part) is Bpsim.Parts.Gameplay.UmbrellaBehavior umbrella)
			{
				umbrella.SetAngle(partButtonEvent.SliderValue);
			}
			else if (partButtonEvent.PartButtonType == PartButtonType.Slider
				&& PartGameplayManager.Instance?.Find(partButtonEvent.Part) is PartBehavior modBehavior
				&& modBehavior.Kind == PartGameplayKind.ModCustom)
			{
				modBehavior.OnSliderChanged(partButtonEvent.ButtonIndex, partButtonEvent.SliderValue);
			}
			else if (partButtonEvent.PartButtonType == PartButtonType.Slider)
			{
				PartManager manager = PartManager.Instance;
				if (manager == null) return;
				EntityManager entityManager = manager.System.EntityManager;
				Entity part = partButtonEvent.Part;
				if (entityManager.Exists(part) && entityManager.HasComponent<MechanicalGate>(part))
				{
					if (entityManager.GetComponentData<PartTypeValue>(part).BaseIndex != 4) return;
					MechanicalGate gate = entityManager.GetComponentData<MechanicalGate>(part);
					float length = math.clamp(partButtonEvent.SliderValue, 0.1f, 8f);
					if (gate.TargetLength == length) return;
					gate.TargetLength = length;
					if (gate.Enabled) gate.SetController(gate.Value, length);
					entityManager.SetComponentData(part, gate);
				}
				else if (entityManager.Exists(part) && entityManager.HasComponent<PartTypeValue>(part)
					&& entityManager.GetComponentData<PartTypeValue>(part).Type == PartType.ElectricalPart
					&& entityManager.HasComponent<CircuitPart>(part))
				{
					CircuitPart resistor = entityManager.GetComponentData<CircuitPart>(part);
					if (resistor.Index == 11)
					{
						resistor.ValueA = math.clamp(partButtonEvent.SliderValue, 0.1f, 10f);
						entityManager.SetComponentData(part, resistor);
					}
				}
			}
		}
		public static bool TriggerFirstEnabled(IEnumerable<Entity> parts)
		{
			var em = PartManager.Instance.System.EntityManager;
			foreach (Entity part in parts)
				if (BasePart.IsEnabled(part, em)) { ProcessTouch(part); return true; }
			return false;
		}

		public static void ProcessTouch(Entity part)
		{
			EntityManager entityManager = PartManager.Instance.System.EntityManager;
			if (!entityManager.Exists(part)) return;
			if (entityManager.HasComponent<BalloonBody>(part))
			{
				var body = entityManager.GetComponentData<BalloonBody>(part);
				if (!body.Popped) { body.PopRequest = true; entityManager.SetComponentData(part, body); }
				return;
			}
			if (entityManager.HasComponent<Sandbag>(part))
			{
				var bag = entityManager.GetComponentData<Sandbag>(part);
				if (!bag.Dropped) { bag.DropRequest = true; entityManager.SetComponentData(part, bag); }
				return;
			}
			Bpsim.Parts.Gameplay.PartGameplayManager gameplay = Bpsim.Parts.Gameplay.PartGameplayManager.Instance;
			if (gameplay != null && gameplay.HasBehavior(part))
			{
				gameplay.Trigger(part);
				return;
			}
			if (entityManager.HasComponent<FanPropeller>(part))
			{
				FanPropeller componentData = entityManager.GetComponentData<FanPropeller>(part);
				componentData.Enabled = !componentData.Enabled;
				entityManager.SetComponentData(part, componentData);
			}
		}

		public static void ProcessTouch(Reference<PartSimulatorUnmanaged> simulator, Vector2 position)
		{
			Camera camera = SceneCamera.Instance.Camera;
			var ray = camera.ScreenPointToRay(position);
			if (!new UnityEngine.Plane(Vector3.forward, Vector3.zero).Raycast(ray, out float depth)) return;
			float2 point = ((float3)ray.GetPoint(depth)).xy;
			EntityManager entityManager = PartManager.Instance.System.EntityManager;
			foreach (Entity part in simulator.Value.Parts)
			{
				if (!entityManager.Exists(part) || !entityManager.HasComponent<LocalTransform>(part)) continue;
				float2 center = entityManager.GetComponentData<LocalTransform>(part).Position.xy;
				if (entityManager.HasComponent<PhysicsVelocity>(part))
					center -= entityManager.GetComponentData<PhysicsVelocity>(part).Linear.xy * Time.deltaTime;
				if (math.distancesq(center, point) > 0.25f) continue;
				PartAspect aspect = entityManager.GetAspect<PartAspect>(part);
				if (aspect.ContainedPart != Entity.Null || !BasePart.IsTriggerable(aspect)) continue;
				ProcessTouch(part);
				break;
			}
		}

		public static NativeDisjointSet FindConnectedComponents(Reference<PartSimulatorUnmanaged> simulator, ComponentLookup<PhysicsConstrainedBodyPair> constrainedBodyPairLookup)
		{
			NativeList<Entity> parts = simulator.Value.Parts;
			using NativeParallelHashMap<Entity, int> nativeParallelHashMap = new NativeParallelHashMap<Entity, int>(parts.Length, Allocator.Temp);
			for (int i = 0; i < parts.Length; i++)
			{
				nativeParallelHashMap.Add(parts[i], i);
			}
			NativeDisjointSet result = new NativeDisjointSet(parts.Length, Allocator.Temp);
			foreach (Entity joint in simulator.Value.Joints)
			{
				PhysicsConstrainedBodyPair physicsConstrainedBodyPair = constrainedBodyPairLookup[joint];
				if (simulator.Value.CountsAsConnection(in physicsConstrainedBodyPair, out Entity first, out Entity second)
					&& nativeParallelHashMap.TryGetValue(first, out int firstIndex) && nativeParallelHashMap.TryGetValue(second, out int secondIndex))
					result.Union(firstIndex, secondIndex);
			}
			return result;
		}

		public static void UpdateConnectedComponents(Reference<PartSimulatorUnmanaged> simulator, ComponentLookup<PartConnectedComponent> connectedComponentLookup, ComponentLookup<PartExtensionComponent> extensionDataLookup, NativeDisjointSet disjointSet)
		{
			int componentCount;
			using NativeArray<int> nativeArray = disjointSet.GetComponentIndexes(Allocator.Temp, out componentCount);
			UpdateConnectedComponents(simulator, connectedComponentLookup, extensionDataLookup, nativeArray, componentCount);
		}

		/// <summary>
		/// 用预先算好的连通块索引写回部件，索引数组与 <see cref="PartCollisionFilter"/> 共用，
		/// 避免「同一个 job 里刚写完又从 ComponentLookup 读回来」这种读写可见性问题。
		/// </summary>
		public static void UpdateConnectedComponents(Reference<PartSimulatorUnmanaged> simulator, ComponentLookup<PartConnectedComponent> connectedComponentLookup, ComponentLookup<PartExtensionComponent> extensionDataLookup, NativeArray<int> nativeArray, int componentCount)
		{
			NativeList<Entity> parts = simulator.Value.Parts;
			for (int i = 0; i < parts.Length; i++)
			{
				connectedComponentLookup[parts[i]] = new PartConnectedComponent
				{
					Index = nativeArray[i]
				};
			}
			NativeList<ConnectedComponentInfo> connectedComponents = simulator.Value.ConnectedComponents;
			connectedComponents.Length = componentCount;
			for (int j = 0; j < componentCount; j++)
			{
				connectedComponents[j] = default(ConnectedComponentInfo);
			}
			for (int k = 0; k < parts.Length; k++)
			{
				ref ConnectedComponentInfo reference = ref connectedComponents.ElementAt(nativeArray[k]);
				RefRO<PartExtensionComponent> refRO = extensionDataLookup.GetRefRO(parts[k]);
				reference.PartCount++;
				reference.EnginePower += refRO.ValueRO.Value.EnginePower;
				reference.PowerConsumption += refRO.ValueRO.Value.PowerConsumption;
			}
			simulator.Value.BumpConnectedComponentsVersion();
		}

		public static void UpdateConnectedComponents(Reference<PartSimulatorUnmanaged> simulator, PartAspect.Lookup partAspectLookup, NativeDisjointSet disjointSet)
		{
			NativeList<Entity> parts = simulator.Value.Parts;
			int componentCount;
			using NativeArray<int> nativeArray = disjointSet.GetComponentIndexes(Allocator.Temp, out componentCount);
			NativeList<ConnectedComponentInfo> connectedComponents = simulator.Value.ConnectedComponents;
			connectedComponents.Length = componentCount;
			for (int i = 0; i < componentCount; i++)
			{
				connectedComponents[i] = default(ConnectedComponentInfo);
			}
			for (int j = 0; j < parts.Length; j++)
			{
				PartAspect partAspect = partAspectLookup[parts[j]];
				ref ConnectedComponentInfo reference = ref connectedComponents.ElementAt(nativeArray[j]);
				partAspect.ConnectedComponent = nativeArray[j];
				reference.PartCount++;
				reference.EnginePower += partAspect.ExtensionData.EnginePower;
				reference.PowerConsumption += partAspect.ExtensionData.PowerConsumption;
			}
			simulator.Value.BumpConnectedComponentsVersion();
		}
	}
}
