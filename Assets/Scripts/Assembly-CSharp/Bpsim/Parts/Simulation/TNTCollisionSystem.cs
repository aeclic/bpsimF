using Bpsim.Parts.Gameplay;
using Bpsim.Physics;
using Unity.Burst;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Physics;
using Unity.Physics.Systems;

namespace Bpsim.Parts.Simulation
{
	internal struct TNTCollisionTag : IComponentData { }
	internal struct TNTNoCollisionTag : IComponentData { }

	internal static class TNTCollisionSetup
	{
		internal static int ActiveCount;
		internal static void StopEvents(Entity part)
		{
			var em = PartGameplayUtil.Em;
			if (!em.HasComponent<TNTCollisionTag>(part)) return;
			em.RemoveComponent<TNTCollisionTag>(part);
			ActiveCount = math.max(0, ActiveCount - 1);
		}
		internal static unsafe void EnableEvents(Entity part)
		{
			EntityManager em = PartGameplayUtil.Em;
			if (!em.HasComponent<PhysicsCollider>(part)) return;
			var original = em.GetComponentData<PhysicsCollider>(part);
			if (!original.Value.IsCreated) return;
			// Never edit a prefab/shared collider: response policy is part of the blob.
			var clone = PartPhysics.CreateScaled(original.Value, new float2(1f));
			if (!clone.IsCreated) return;
			clone.Value.SetCollisionFilter(original.Value.Value.GetCollisionFilter());
			((Collider*)clone.GetUnsafePtr())->SetCollisionResponse(CollisionResponsePolicy.CollideRaiseCollisionEvents);
			em.SetComponentData(part, new PhysicsCollider { Value = clone });
			PartGameplayUtil.Simulator.TrackScaledCollider(clone);
			if (!em.HasComponent<PartIsolatedCollider>(part)) em.AddComponent<PartIsolatedCollider>(part);
			em.AddComponent<TNTCollisionTag>(part);
			ActiveCount++;
		}
		internal static void DisableCollision(Entity part)
		{
			var em = PartGameplayUtil.Em;
			if (!em.HasComponent<PhysicsCollider>(part)) return;
			if (!em.HasComponent<TNTNoCollisionTag>(part)) em.AddComponent<TNTNoCollisionTag>(part);
			// Removing PhysicsWorldIndex also survives later connected-component filter refreshes.
			if (em.HasComponent<PhysicsWorldIndex>(part)) em.RemoveComponent<PhysicsWorldIndex>(part);
		}
	}

	/// <summary>One velocity snapshot per physics step, shared by every TNT contact; solver output is too late.</summary>
	[UpdateInGroup(typeof(BeforePhysicsSystemGroup))]
	internal partial class TNTVelocitySystem : SystemBase
	{
#if !UNITY_ANDROID || UNITY_EDITOR
		[BurstCompile]
#endif
		private struct FillVelocitiesJob : IJobChunk
		{
			[ReadOnly] public EntityTypeHandle EntityType;
			[ReadOnly] public ComponentTypeHandle<PhysicsVelocity> VelocityType;
			public NativeParallelHashMap<Entity, float3>.ParallelWriter Velocities;

			public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
			{
				NativeArray<Entity> entities = chunk.GetNativeArray(EntityType);
				NativeArray<PhysicsVelocity> velocities = chunk.GetNativeArray(ref VelocityType);
				int count = chunk.Count;
				for (int i = 0; i < count; i++)
				{
					Velocities.TryAdd(entities[i], velocities[i].Linear);
				}
			}
		}

		internal NativeParallelHashMap<Entity, float3> Velocities;
		internal NativeParallelHashSet<Entity> Charges;
		internal NativeList<Entity> MegaChildren;
		internal Entity MegaBody;
		internal int MegaKeyBits;
		private EntityQuery m_chargesQuery;
		private EntityQuery m_velocityQuery;
		protected override void OnCreate()
		{
			Velocities = new NativeParallelHashMap<Entity, float3>(256, Allocator.Persistent);
			Charges = new NativeParallelHashSet<Entity>(32, Allocator.Persistent);
			MegaChildren = new NativeList<Entity>(Allocator.Persistent);
			m_chargesQuery = GetEntityQuery(ComponentType.ReadOnly<TNTCollisionTag>());
			m_velocityQuery = GetEntityQuery(ComponentType.ReadOnly<PhysicsVelocity>());
		}
		protected override void OnUpdate()
		{
			TNTImpulse.Flush();
			Velocities.Clear(); Charges.Clear();
			MegaChildren.Clear(); MegaBody = Entity.Null; MegaKeyBits = 0;
			if (PartManager.Instance == null || !PartManager.Instance.IsSimulating || TNTCollisionSetup.ActiveCount == 0) return;
			if (m_chargesQuery.IsEmptyIgnoreFilter) return;
			using (var entities = m_chargesQuery.ToEntityArray(Allocator.Temp))
			{
				if (Charges.Capacity < entities.Length) Charges.Capacity = math.max(32, entities.Length);
				for (int i = 0; i < entities.Length; i++) Charges.Add(entities[i]);
			}
			if (Charges.Count() == 0) return;
			// Damage may detach a collider before our event consumer runs. Preserve the event's original keys.
			if (MegaStructure.Active)
			{
				MegaBody = MegaStructure.Body;
				MegaKeyBits = MegaStructure.ChildKeyBits;
				MegaChildren.AddRange(MegaStructure.Children.AsArray());
			}
			int velCount = m_velocityQuery.CalculateEntityCount();
			if (velCount > 0)
			{
				if (Velocities.Capacity < velCount) Velocities.Capacity = math.max(256, velCount);
				var fillJob = new FillVelocitiesJob
				{
					EntityType = GetEntityTypeHandle(),
					VelocityType = GetComponentTypeHandle<PhysicsVelocity>(isReadOnly: true),
					Velocities = Velocities.AsParallelWriter()
				};
				Dependency = fillJob.ScheduleParallel(m_velocityQuery, Dependency);
			}
		}
		protected override void OnDestroy() { Velocities.Dispose(); Charges.Dispose(); MegaChildren.Dispose(); }
	}

	[UpdateInGroup(typeof(PartSimulationSystemGroup))]
	internal partial class TNTCollisionSystem : SystemBase
	{
		private struct Hit { public Entity Part; public Entity Other; public float Speed; }
		private struct Contacts : ICollisionEventsJob
		{
			[ReadOnly] public NativeParallelHashMap<Entity, float3> Velocities;
			[ReadOnly] public NativeParallelHashSet<Entity> Charges;
			[ReadOnly] public NativeArray<Entity> MegaChildren;
			public Entity MegaBody;
			public int MegaKeyBits;
			public NativeList<Hit> Hits;
			public void Execute(CollisionEvent e)
			{
				Entity a = Resolve(e.EntityA, e.ColliderKeyA), b = Resolve(e.EntityB, e.ColliderKeyB);
				// Mega child velocities are mirrors; collision speed belongs to the actual physics bodies.
				Velocities.TryGetValue(e.EntityA, out float3 va); Velocities.TryGetValue(e.EntityB, out float3 vb);
				float speed = math.length(va - vb);
				if (Charges.Contains(a)) Hits.Add(new Hit { Part = a, Other = e.EntityB, Speed = speed });
				if (Charges.Contains(b)) Hits.Add(new Hit { Part = b, Other = e.EntityA, Speed = speed });
			}
			private Entity Resolve(Entity body, ColliderKey key)
			{
				if (body != MegaBody || MegaKeyBits <= 0 || MegaKeyBits >= 32) return body;
				uint index = key.Value >> (32 - MegaKeyBits);
				return index < (uint)MegaChildren.Length ? MegaChildren[(int)index] : body;
			}
		}
		protected override void OnUpdate()
		{
			var manager = PartGameplayManager.Instance;
			if (manager == null || !manager.IsRunning || TNTCollisionSetup.ActiveCount == 0) return;
			var snapshots = World.GetExistingSystemManaged<TNTVelocitySystem>();
			if (snapshots == null || snapshots.Charges.Count() == 0) return;

			// Anvil（box3d）后端：ICollisionEventsJob 不会被执行（SimulationSingleton.Type 不是 UnityPhysics），
			// 改读 AnvilContactEventSystem 产出的单例。
			if (Bpsim.Physics.Anvil.AnvilStepSystem.Active)
			{
				if (!SystemAPI.TryGetSingleton(out Bpsim.Physics.Anvil.AnvilContactsSingleton anvilContacts)) return;
				for (int i = 0; i < anvilContacts.Count; i++)
				{
					Bpsim.Physics.Anvil.AnvilContactEvent e = anvilContacts.Events[i];
					Entity a = ResolveAnvil(e.EntityA, snapshots), b = ResolveAnvil(e.EntityB, snapshots);
					snapshots.Velocities.TryGetValue(e.EntityA, out float3 va);
					snapshots.Velocities.TryGetValue(e.EntityB, out float3 vb);
					float speed = math.length(va - vb);
					if (snapshots.Charges.Contains(a)) Report(manager, a, e.EntityB, speed);
					if (snapshots.Charges.Contains(b)) Report(manager, b, e.EntityA, speed);
				}
				return;
			}

			if (!SystemAPI.TryGetSingleton(out SimulationSingleton simulation)) return;
			using var hits = new NativeList<Hit>(Allocator.TempJob);
			var job = new Contacts {
				Velocities = snapshots.Velocities, Charges = snapshots.Charges, Hits = hits,
				MegaBody = snapshots.MegaBody,
				MegaChildren = snapshots.MegaChildren.AsArray(),
				MegaKeyBits = snapshots.MegaKeyBits
			};
			Dependency = job.Schedule(simulation, Dependency);
			Dependency.Complete();
			for (int i = 0; i < hits.Length; i++)
				Report(manager, hits[i].Part, hits[i].Other, hits[i].Speed);
		}

		private void Report(PartGameplayManager manager, Entity part, Entity other, float speed)
		{
			PartBehavior behavior = manager.Find(part);
			if (behavior is TNTBehavior tnt) tnt.OnImpact(speed);
			else if (behavior is FuelBoxBehavior tank && EntityManager.Exists(other) && EntityManager.HasComponent<PhysicsMass>(other))
			{
				float inverseMass = EntityManager.GetComponentData<PhysicsMass>(other).InverseMass;
				if (inverseMass > 0f) tank.OnImpact(speed, math.rcp(inverseMass));
			}
		}

		/// <summary>Anvil 后端没有 ColliderKey，只能按 body 解析 MegaStructure 的子体。</summary>
		private static Entity ResolveAnvil(Entity body, TNTVelocitySystem snapshots)
		{
			if (body != snapshots.MegaBody) return body;
			return body;
		}
	}
}
