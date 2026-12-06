using System;
using Bpsim.Physics;
using Unity.Burst;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Physics.Aspects;
using Unity.Transforms;
using UnityEngine.Scripting;

namespace Bpsim.Parts.Simulation
{
	[UpdateInGroup(typeof(PartSimulationSystemGroup))]
	internal partial class FanPropellerSystem : SystemBase
	{
		private struct BladeVisualUpdate
		{
			public Entity BladeEntity;
			public quaternion Rotation;
		}

#if !UNITY_ANDROID || UNITY_EDITOR
		[BurstCompile]
#endif
		private struct FanPropellerThrustJob : IJobChunk
		{
			[ReadOnly]
			public Reference<PartSimulatorUnmanaged> Simulator;

			public ComponentTypeHandle<FanPropeller> FanPropellerTypeHandle;

			public RigidBodyAspect.TypeHandle RigidBodyAspectTypeHandle;

			[ReadOnly]
			public PartAspect.TypeHandle PartAspectTypeHandle;

			[ReadOnly]
			public BufferTypeHandle<LinkedEntityGroup> LinkedEntityGroupTypeHandle;

			public NativeList<BladeVisualUpdate>.ParallelWriter BladeUpdates;

			public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
			{
				NativeArray<FanPropeller> fans = chunk.GetNativeArray(ref FanPropellerTypeHandle);
				RigidBodyAspect.ResolvedChunk bodies = RigidBodyAspectTypeHandle.Resolve(chunk);
				PartAspect.ResolvedChunk parts = PartAspectTypeHandle.Resolve(chunk);
				BufferAccessor<LinkedEntityGroup> groups = chunk.GetBufferAccessor(ref LinkedEntityGroupTypeHandle);
				int count = chunk.Count;
				for (int i = 0; i < count; i++)
				{
					FanPropeller fan = fans[i];
					PartAspect partAspect = parts[i];
					float3 axis = math.right();
					if (partAspect.PartType == PartType.Fan) axis = math.left();
					else if (partAspect.PartType == PartType.Propeller) axis = math.right();
					else if (partAspect.PartType == PartType.Rotor) axis = math.up();

					if (fan.Enabled)
					{
						RigidBodyAspect body = bodies[i];
						float force = 0f;
						float maxPower = 0f;
						float2 dir = float2.zero;
						if (partAspect.PartType == PartType.Fan)
						{
							force = (partAspect.PartIndex == 5) ? 60f : 7f;
							maxPower = (partAspect.PartIndex == 5) ? 540f : 63f;
							dir = -body.Rotation.ToRightDirection();
						}
						else if (partAspect.PartType == PartType.Propeller)
						{
							force = 37f;
							maxPower = float.PositiveInfinity;
							dir = body.Rotation.ToRightDirection();
						}
						else if (partAspect.PartType == PartType.Rotor)
						{
							force = 120f;
							maxPower = 840f;
							dir = body.Rotation.ToUpDirection();
							float2 up = new float2(0f, 1f);
							float d = math.dot(dir, up);
							dir = math.select(dir, 0.5f * (dir + up), d > 0f);
						}
						float powerFactor = GetPowerFactor(partAspect.ConnectedComponent, Simulator);
						float impulse = 2f * force / 50f * powerFactor;
						float power = impulse * math.dot(dir, body.LinearVelocity.xy);
						impulse = math.select(impulse, impulse * maxPower / power, power > maxPower);
						body.ApplyLinearImpulseWorldSpace(new float3(impulse * dir, 0f));
						fan.TargetAngularSpeed = MathF.PI / 180f * (1000f * powerFactor + 700f);
						fan.AngularSpeed = math.clamp(fan.TargetAngularSpeed, fan.AngularSpeed + MathF.PI / 2f, fan.AngularSpeed - MathF.PI / 2f);
						fan.Angle += fan.AngularSpeed * 0.02f;
						fans[i] = fan;
						DynamicBuffer<LinkedEntityGroup> linked = groups[i];
						if (linked.Length > 1)
						{
							BladeUpdates.AddNoResize(new BladeVisualUpdate
							{
								BladeEntity = linked[1].Value,
								Rotation = quaternion.AxisAngle(axis, fan.Angle)
							});
						}
					}
					else if (math.abs(fan.AngularSpeed) > 1e-4f)
					{
						fan.AngularSpeed *= math.exp(-0.1f);
						fan.Angle += fan.AngularSpeed * 0.02f;
						fans[i] = fan;
						DynamicBuffer<LinkedEntityGroup> linked = groups[i];
						if (linked.Length > 1)
						{
							BladeUpdates.AddNoResize(new BladeVisualUpdate
							{
								BladeEntity = linked[1].Value,
								Rotation = quaternion.AxisAngle(axis, fan.Angle)
							});
						}
					}
				}
			}
		}

#if !UNITY_ANDROID || UNITY_EDITOR
		[BurstCompile]
#endif
		private struct ApplyBladeVisualsJob : IJobParallelFor
		{
			[ReadOnly]
			public NativeArray<BladeVisualUpdate> Updates;

			[NativeDisableParallelForRestriction]
			public ComponentLookup<LocalTransform> LocalTransformLookup;

			public void Execute(int index)
			{
				BladeVisualUpdate u = Updates[index];
				if (LocalTransformLookup.HasComponent(u.BladeEntity))
				{
					LocalTransform t = LocalTransformLookup[u.BladeEntity];
					t.Rotation = u.Rotation;
					LocalTransformLookup[u.BladeEntity] = t;
				}
			}
		}

		private ComponentTypeHandle<FanPropeller> m_fanPropellerHandle;
		private RigidBodyAspect.TypeHandle m_rigidBodyAspectHandle;
		private PartAspect.TypeHandle m_partAspectHandle;
		private BufferTypeHandle<LinkedEntityGroup> m_linkedGroupHandle;
		private ComponentLookup<LocalTransform> m_localTransformLookup;
		private EntityQuery m_query;
		private NativeList<BladeVisualUpdate> m_bladeUpdates;

		[Preserve]
		protected override void OnCreate()
		{
			EntityQueryBuilder builder = new EntityQueryBuilder(Allocator.Temp);
			builder = builder.WithAllRW<FanPropeller>();
			builder = builder.WithAll<LinkedEntityGroup>();
			builder = builder.WithAspect<RigidBodyAspect>();
			builder = builder.WithAspect<PartAspect>();
			m_query = builder.Build(ref base.CheckedStateRef);
			m_fanPropellerHandle = GetComponentTypeHandle<FanPropeller>(isReadOnly: false);
			m_rigidBodyAspectHandle = new RigidBodyAspect.TypeHandle(ref base.CheckedStateRef, isReadOnly: false);
			m_partAspectHandle = new PartAspect.TypeHandle(ref base.CheckedStateRef, isReadOnly: true);
			m_linkedGroupHandle = GetBufferTypeHandle<LinkedEntityGroup>(isReadOnly: true);
			m_localTransformLookup = GetComponentLookup<LocalTransform>(isReadOnly: false);
			m_bladeUpdates = new NativeList<BladeVisualUpdate>(128, Allocator.Persistent);
		}

		protected override void OnDestroy()
		{
			if (m_bladeUpdates.IsCreated) m_bladeUpdates.Dispose();
		}

		[Preserve]
		protected override void OnUpdate()
		{
			if (PartManager.Instance == null || !PartManager.Instance.IsSimulating || m_query.IsEmptyIgnoreFilter)
			{
				return;
			}
			int count = m_query.CalculateEntityCount();
			if (count <= 0) return;

			if (m_bladeUpdates.Capacity < count) m_bladeUpdates.Capacity = count;
			m_bladeUpdates.Clear();

			m_fanPropellerHandle.Update(ref base.CheckedStateRef);
			m_rigidBodyAspectHandle.Update(ref base.CheckedStateRef);
			m_partAspectHandle.Update(ref base.CheckedStateRef);
			m_linkedGroupHandle.Update(ref base.CheckedStateRef);

			var thrustJob = new FanPropellerThrustJob
			{
				Simulator = PartManager.Instance.PartSimulator.UnmanagedRef,
				FanPropellerTypeHandle = m_fanPropellerHandle,
				RigidBodyAspectTypeHandle = m_rigidBodyAspectHandle,
				PartAspectTypeHandle = m_partAspectHandle,
				LinkedEntityGroupTypeHandle = m_linkedGroupHandle,
				BladeUpdates = m_bladeUpdates.AsParallelWriter()
			};
			Dependency = thrustJob.ScheduleParallel(m_query, Dependency);
			Dependency.Complete();

			if (m_bladeUpdates.Length > 0)
			{
				m_localTransformLookup.Update(ref base.CheckedStateRef);
				var visualJob = new ApplyBladeVisualsJob
				{
					Updates = m_bladeUpdates.AsArray(),
					LocalTransformLookup = m_localTransformLookup
				};
				Dependency = visualJob.Schedule(m_bladeUpdates.Length, 32, Dependency);
			}
		}

		private static float GetPowerFactor(int index, Reference<PartSimulatorUnmanaged> simulator)
		{
			if (index < 0 || index >= simulator.Value.ConnectedComponents.Length) return 0f;
			ConnectedComponentInfo connectedComponentInfo = simulator.Value.ConnectedComponents[index];
			float enginePower = connectedComponentInfo.EnginePower;
			float powerConsumption = connectedComponentInfo.PowerConsumption;
			float num = 0f;
			if (powerConsumption > 1f)
			{
				num = math.min(enginePower / powerConsumption, 20f);
			}
			else if (enginePower > 0f)
			{
				num = 1f;
			}
			return math.pow(num, (num > 1f) ? 0.585f : 0.75f);
		}
	}
}
