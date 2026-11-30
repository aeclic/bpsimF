using Bpsim.Physics;
using Bpsim.Physics.Anvil;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Physics;
using Unity.Physics.Extensions;
using Unity.Physics.GraphicsIntegration;
using Unity.Transforms;

namespace Bpsim.Parts.Simulation
{
	/// <summary>Drives the treads from the last solved physics step, including contacts with moving track links.</summary>
	[UpdateInGroup(typeof(PartSimulationSystemGroup))]
	internal partial class WheelSystem : SystemBase
	{
		/// <summary>BPSS <c>MotorWheel.m_maximumSpeed = 15f * enginePowerFactor</c>。</summary>
		private const float SpeedPerPower = 15f;

		/// <summary>BPSS 未接地分支的滚动衰减 <c>m_spinSpeed *= 0.98f</c>。</summary>
		private const float AirborneSpinDecay = 0.98f;

		// Contact tolerance for a link at the tread after the backend's position solve.
		private const float TrackContactTolerance = 0.04f;
		private const int SharedTrackGripPasses = 16;
		private const float SharedTrackSlipTolerance = 0.001f;

		private struct TrackContact
		{
			public Entity Link;
			public LocalTransform Pose;
			public PhysicsMass Mass;
			public float3 Point;
			public float3 Tangent;
			public float LinkEffectiveMass;
			public float Distance;
			public float Slip;
			public double3 LinearJacobian;
			public double3 AngularJacobian;
		}

		private struct TreadContact
		{
			public Entity Other;
			public float3 Point;
			public float3 Normal;
			public float Load;
		}

		private struct TrackDrive
		{
			public Entity Wheel;
			public int FirstContact;
			public int ContactCount;
		}

		private struct CollectContactsJob : ICollisionEventsJob
		{
			[ReadOnly] public ComponentLookup<Wheel> Wheels;
			[ReadOnly] public PhysicsWorld World;
			public NativeParallelMultiHashMap<Entity, TreadContact> Contacts;

			public void Execute(CollisionEvent collision)
			{
				bool a = Wheels.HasComponent(collision.EntityA);
				bool b = Wheels.HasComponent(collision.EntityB);
				if (!a && !b) return;
				var world = World;
				var details = collision.CalculateDetails(ref world);
				if (details.EstimatedContactPointPositions.Length == 0) return;
				float3 point = details.AverageContactPointPosition;
				float load = details.EstimatedImpulse;
				if (a) Contacts.Add(collision.EntityA, new TreadContact
				{
					Other = collision.EntityB, Point = point, Normal = collision.Normal, Load = load
				});
				if (b) Contacts.Add(collision.EntityB, new TreadContact
				{
					Other = collision.EntityA, Point = point, Normal = -collision.Normal, Load = load
				});
			}
		}

		private EntityQuery m_wheelQuery;

		private EntityQuery m_gearboxQuery;

		private EntityQuery m_rotorMemberQuery;

		private ComponentLookup<LocalTransform> m_localTransformLookup;

		private ComponentLookup<LocalToWorld> m_localToWorldLookup;

		private ComponentLookup<WheelPivot> m_pivotLookup;

		private ComponentLookup<PhysicsCollider> m_colliderLookup;

		private ComponentLookup<PartConnectedComponent> m_connectedLookup;

		private ComponentLookup<PhysicsVelocity> m_velocityLookup;

		private ComponentLookup<PhysicsMass> m_massLookup;

		private ComponentLookup<HingePlateCollisionNetwork> m_trackNetworkLookup;

		private BufferLookup<LinkedEntityGroup> m_groupLookup;

		private EntityQuery m_trackHalfQuery;

		private NativeList<RaycastHit> m_rayHits;

		private NativeList<TrackContact> m_trackContacts;
		private NativeList<TrackDrive> m_trackDrives;
		private NativeParallelHashSet<Entity> m_grippingLinks;
		private bool m_sharedTrackContacts;

		private NativeParallelMultiHashMap<Entity, TreadContact> m_contacts;

		protected override void OnCreate()
		{
			EntityQueryBuilder builder = new EntityQueryBuilder(Allocator.Temp);
			builder = builder.WithAllRW<Wheel>();
			builder = builder.WithAll<PartTag>();
			builder = builder.WithAll<PartConnectedComponent>();
			builder = builder.WithAll<LinkedEntityGroup>();
			m_wheelQuery = builder.Build(ref base.CheckedStateRef);
			builder = new EntityQueryBuilder(Allocator.Temp);
			builder = builder.WithAllRW<Gearbox>();
			builder = builder.WithAll<PartConnectedComponent>();
			m_gearboxQuery = builder.Build(ref base.CheckedStateRef);
			builder = new EntityQueryBuilder(Allocator.Temp);
			builder = builder.WithAll<MotorWheelRotorMember, PhysicsVelocity, LocalToWorld>();
			m_rotorMemberQuery = builder.Build(ref base.CheckedStateRef);
			m_localTransformLookup = base.CheckedStateRef.GetComponentLookup<LocalTransform>();
			m_localToWorldLookup = base.CheckedStateRef.GetComponentLookup<LocalToWorld>(isReadOnly: true);
			m_pivotLookup = base.CheckedStateRef.GetComponentLookup<WheelPivot>(isReadOnly: true);
			m_colliderLookup = base.CheckedStateRef.GetComponentLookup<PhysicsCollider>(isReadOnly: true);
			m_connectedLookup = base.CheckedStateRef.GetComponentLookup<PartConnectedComponent>(isReadOnly: true);
			m_velocityLookup = base.CheckedStateRef.GetComponentLookup<PhysicsVelocity>();
			m_massLookup = base.CheckedStateRef.GetComponentLookup<PhysicsMass>(isReadOnly: true);
			m_trackNetworkLookup = base.CheckedStateRef.GetComponentLookup<HingePlateCollisionNetwork>(isReadOnly: true);
			m_groupLookup = base.CheckedStateRef.GetBufferLookup<LinkedEntityGroup>(isReadOnly: true);
			builder = new EntityQueryBuilder(Allocator.Temp);
			builder = builder.WithAll<HingePlateCollisionNetwork, PhysicsVelocity, PhysicsMass, LocalTransform, PhysicsCollider>();
			m_trackHalfQuery = builder.Build(ref base.CheckedStateRef);
			m_rayHits = new NativeList<RaycastHit>(8, Allocator.Persistent);
			m_trackContacts = new NativeList<TrackContact>(8, Allocator.Persistent);
			m_trackDrives = new NativeList<TrackDrive>(4, Allocator.Persistent);
			m_grippingLinks = new NativeParallelHashSet<Entity>(16, Allocator.Persistent);
			m_contacts = new NativeParallelMultiHashMap<Entity, TreadContact>(64, Allocator.Persistent);
		}

		protected override void OnDestroy()
		{
			if (m_rayHits.IsCreated)
			{
				m_rayHits.Dispose();
			}
			m_contacts.Dispose();
			m_trackContacts.Dispose();
			m_trackDrives.Dispose();
			m_grippingLinks.Dispose();
		}

		protected override void OnUpdate()
		{
			PartManager manager = PartManager.Instance;
			if (manager == null || !manager.IsSimulating || manager.PartSimulator == null || m_wheelQuery.IsEmptyIgnoreFilter)
			{
				return;
			}
			if (!SystemAPI.TryGetSingleton(out PhysicsWorldSingleton physicsWorld))
			{
				// 物理世界还没建起来（例如场景里一个带碰撞体的部件都没有）。
				return;
			}
			float deltaTime = World.Time.DeltaTime;
			if (deltaTime <= 0f)
			{
				return;
			}
			Reference<PartSimulatorUnmanaged> simulator = manager.PartSimulator.UnmanagedRef;
			m_localTransformLookup.Update(ref base.CheckedStateRef);
			m_localToWorldLookup.Update(ref base.CheckedStateRef);
			m_pivotLookup.Update(ref base.CheckedStateRef);
			m_colliderLookup.Update(ref base.CheckedStateRef);
			m_connectedLookup.Update(ref base.CheckedStateRef);
			m_velocityLookup.Update(ref base.CheckedStateRef);
			m_massLookup.Update(ref base.CheckedStateRef);
			m_trackNetworkLookup.Update(ref base.CheckedStateRef);
			m_groupLookup.Update(ref base.CheckedStateRef);
			PhysicsWorld world = physicsWorld.PhysicsWorld;
			bool contactsCollected = !MegaStructure.Active && m_trackHalfQuery.IsEmptyIgnoreFilter;
			if (contactsCollected)
			{
				CollectContacts(world);
			}
			using NativeParallelHashSet<int> reversingComponents = CollectReversingComponents();
			using NativeArray<Entity> wheels = m_wheelQuery.ToEntityArray(Allocator.Temp);
			using NativeArray<Entity> tracks = MegaStructure.Active ? default : m_trackHalfQuery.ToEntityArray(Allocator.Temp);
			m_trackContacts.Clear();
			m_trackDrives.Clear();
			m_grippingLinks.Clear();
			m_sharedTrackContacts = false;
			for (int i = 0; i < wheels.Length; i++)
			{
				Tick(wheels[i], deltaTime, in world, simulator, reversingComponents, tracks, ref contactsCollected);
			}
			if (m_sharedTrackContacts) SolveSharedTrackGrip();
			UpdateTrackVisuals(deltaTime);
			DriveRotorMembers();
		}

		private void CollectContacts(PhysicsWorld world)
		{
			m_contacts.Clear();
			var wheels = GetComponentLookup<Wheel>(true);
			if (AnvilStepSystem.Active)
			{
				if (!SystemAPI.TryGetSingleton(out AnvilContactsSingleton contacts)) return;
				for (int i = 0; i < contacts.Count; i++)
				{
					var contact = contacts.Events[i];
					if (wheels.HasComponent(contact.EntityA))
						m_contacts.Add(contact.EntityA, new TreadContact
						{
							Other = contact.EntityB, Point = contact.Position, Normal = -contact.Normal, Load = contact.Impulse
						});
					if (wheels.HasComponent(contact.EntityB))
						m_contacts.Add(contact.EntityB, new TreadContact
						{
							Other = contact.EntityA, Point = contact.Position, Normal = contact.Normal, Load = contact.Impulse
						});
				}
			}
			else if (SystemAPI.TryGetSingleton(out SimulationSingleton simulation))
			{
				var job = new CollectContactsJob { Wheels = wheels, World = world, Contacts = m_contacts };
				Dependency = job.Schedule(simulation, Dependency);
				Dependency.Complete();
			}
		}

		private void DriveRotorMembers()
		{
			using NativeArray<Entity> members = m_rotorMemberQuery.ToEntityArray(Allocator.Temp);
			for (int i = 0; i < members.Length; i++)
			{
				Entity member = members[i];
				MotorWheelRotorMember rotor = EntityManager.GetComponentData<MotorWheelRotorMember>(member);
				if (!EntityManager.Exists(rotor.Wheel) || !EntityManager.HasComponent<Wheel>(rotor.Wheel)) continue;
				Wheel wheel = EntityManager.GetComponentData<Wheel>(rotor.Wheel);
				float angularSpeed = -wheel.SpinSpeed / math.max(wheel.Radius, 1e-3f);
				LocalToWorld world = EntityManager.GetComponentData<LocalToWorld>(member);
				PhysicsMass mass = m_massLookup[member];
				PhysicsVelocity velocity = EntityManager.GetComponentData<PhysicsVelocity>(member);
				if (mass.InverseMass <= 0f) continue;
				velocity.SetAngularVelocityWorldSpace(mass, world.Rotation, new float3(0f, 0f, angularSpeed));
				EntityManager.SetComponentData(member, velocity);
			}
		}

		/// <summary>
		/// 收集「已开启齿轮箱」的焊接组件索引。BPSS 的轮子每帧问
		/// <c>contraption.ConnectedToGearbox(this) &amp;&amp; GetGearbox(this).IsEnabled()</c>，
		/// 等价于「同一焊接组件里存在一个 Activated 的 Gearbox」。
		/// </summary>
		private NativeParallelHashSet<int> CollectReversingComponents()
		{
			NativeParallelHashSet<int> result = new NativeParallelHashSet<int>(8, Allocator.Temp);
			using NativeArray<Entity> gearboxes = m_gearboxQuery.ToEntityArray(Allocator.Temp);
			for (int i = 0; i < gearboxes.Length; i++)
			{
				Entity entity = gearboxes[i];
				if (!EntityManager.GetComponentData<Gearbox>(entity).Activated || !m_connectedLookup.HasComponent(entity))
				{
					continue;
				}
				int index = m_connectedLookup[entity].Index;
				if (index >= 0)
				{
					result.Add(index);
				}
			}
			return result;
		}

		private void Tick(Entity entity, float deltaTime, in PhysicsWorld physicsWorld, Reference<PartSimulatorUnmanaged> simulator,
			NativeParallelHashSet<int> reversingComponents, NativeArray<Entity> tracks, ref bool contactsCollected)
		{
			Wheel wheel = EntityManager.GetComponentData<Wheel>(entity);
			if (!wheel.Bound)
			{
				Bind(ref wheel, entity);
			}
			if (wheel.Radius <= 0f)
			{
				wheel.Radius = 0.45f;
			}
			wheel.Circumference = math.PI * 2f * wheel.Radius;
			int component = (m_connectedLookup.HasComponent(entity) ? m_connectedLookup[entity].Index : (-1));
			bool reversing = component >= 0 && reversingComponents.Contains(component);
			wheel.PowerFactor = (wheel.IsPowered ? GetPowerFactor(component, simulator) : 1f);
			wheel.MaximumForce = wheel.Force * wheel.PowerFactor;
			wheel.MaximumSpeed = SpeedPerPower * wheel.PowerFactor;
			if (!m_localToWorldLookup.TryGetComponent(entity, out LocalToWorld world))
			{
				EntityManager.SetComponentData(entity, wheel);
				return;
			}
			float3 treadCenter = world.Position + math.rotate(world.Rotation, wheel.TreadCenter);
			UpdateThrottle(ref wheel, deltaTime, reversing);
			wheel.HasContact = false;
			wheel.Grounded = false;
			if (!MegaStructure.Active)
			{
				if (wheel.Kind == WheelKind.OffRoad && DriveTrack(entity, ref wheel, deltaTime, tracks))
				{
					EntityManager.SetComponentData(entity, wheel);
					return;
				}
				wheel.TrackTreadSpeed *= AirborneSpinDecay;
				wheel.TrackRollingLink = Entity.Null;
				// Track grip uses plate geometry. Only wheels that fall through need collision events.
				if (!contactsCollected)
				{
					CollectContacts(physicsWorld);
					contactsCollected = true;
				}
				ApplyTreadContacts(entity, ref wheel, deltaTime, treadCenter);
			}
			if (!wheel.HasContact && (MegaStructure.Active || wheel.IsPowered))
			{
				RaycastGround(entity, ref wheel, treadCenter, physicsWorld.CollisionWorld, out RaycastHit hit);
				if (wheel.HasContact)
				{
					var contact = new TreadContact { Other = hit.Entity, Point = hit.Position, Normal = hit.SurfaceNormal };
					ApplyContactForce(entity, ref wheel, deltaTime, contact, treadCenter);
				}
			}
			if (!wheel.HasContact)
			{
				wheel.SpinSpeed = wheel.IsPowered && wheel.Enabled
					? (reversing ? -wheel.MaximumSpeed : wheel.MaximumSpeed)
					: wheel.SpinSpeed * AirborneSpinDecay;
			}
			UpdateVisual(ref wheel, world.Rotation, deltaTime);
			EntityManager.SetComponentData(entity, wheel);
		}

		/// <summary>
		/// 首帧绑定：在 <see cref="LinkedEntityGroup" /> 里找打了 <see cref="WheelPivot" /> 标记的子实体。
		/// 不能靠实体名字 —— 发行版里 <c>EntityManager.GetName</c> 恒为空串。
		/// </summary>
		private void Bind(ref Wheel wheel, Entity entity)
		{
			wheel.Bound = true;
			wheel.Pivot = Entity.Null;
			wheel.FakePivot = Entity.Null;
			if (!m_groupLookup.HasBuffer(entity))
			{
				return;
			}
			DynamicBuffer<LinkedEntityGroup> group = m_groupLookup[entity];
			for (int i = 1; i < group.Length; i++)
			{
				Entity child = group[i].Value;
				if (!m_pivotLookup.HasComponent(child))
				{
					continue;
				}
				if (m_pivotLookup[child].Fake)
				{
					wheel.FakePivot = child;
				}
				else
				{
					wheel.Pivot = child;
				}
			}
			BindTread(ref wheel, entity);
		}

		private unsafe void BindTread(ref Wheel wheel, Entity entity)
		{
			if (!m_colliderLookup.TryGetComponent(entity, out var physicsCollider) || !physicsCollider.Value.IsCreated) return;
			var collider = (Collider*)physicsCollider.Value.GetUnsafePtr();
			float radius = 0f;
			if (collider->Type == ColliderType.Compound)
			{
				var compound = (CompoundCollider*)collider;
				for (int i = 0; i < compound->NumChildren; i++)
				{
					ref var child = ref compound->Children[i];
					FindTread(child.Collider, child.CompoundFromChild, ref radius, ref wheel.TreadCenter);
				}
			}
			else
			{
				FindTread(collider, RigidTransform.identity, ref radius, ref wheel.TreadCenter);
			}
			if (radius > 0f) wheel.Radius = radius;
		}

		private static unsafe void FindTread(Collider* collider, RigidTransform frame, ref float radius, ref float3 center)
		{
			if (collider->Type != ColliderType.Sphere) return;
			var sphere = (SphereCollider*)collider;
			if (sphere->Radius <= radius) return;
			radius = sphere->Radius;
			center = math.transform(frame, sphere->Center);
		}

		/// <summary>BPSS <c>FixedUpdate</c> 开头的推力斜坡（含齿轮箱倒车）。</summary>
		private static void UpdateThrottle(ref Wheel wheel, float deltaTime, bool reversing)
		{
			if (!wheel.Enabled || !wheel.IsPowered)
			{
				wheel.ThrottleTimer = 0f;
				wheel.Throttle = 0f;
				return;
			}
			wheel.ThrottleTimer = math.min(wheel.ThrottleTimer + deltaTime, 1f);
			wheel.Throttle = math.pow(wheel.ThrottleTimer, 0.4f);
			if (reversing)
			{
				wheel.Throttle = 0f - wheel.Throttle;
			}
		}

		private void ApplyTreadContacts(Entity entity, ref Wheel wheel, float deltaTime, float3 center)
		{
			TreadContact primary = default;
			float totalLoad = 0f;
			if (m_contacts.TryGetFirstValue(entity, out var contact, out var iterator))
			{
				do
				{
					CanonicalizeContact(ref contact, center);
					float load = TreadLoad(contact, center, wheel.Radius);
					if (load > 0f && load > primary.Load)
					{
						primary = contact;
						primary.Load = load;
					}
					totalLoad += load;
				}
				while (m_contacts.TryGetNextValue(out contact, ref iterator));
			}

			if (totalLoad <= 0f) return;

			RecordContact(ref wheel, center, primary.Point, primary.Normal);
			if (wheel.Kind != WheelKind.OffRoad)
			{
				ApplyContactForce(entity, ref wheel, deltaTime, primary, center);
				return;
			}

			m_contacts.TryGetFirstValue(entity, out contact, out iterator);
			do
			{
				CanonicalizeContact(ref contact, center);
				float load = TreadLoad(contact, center, wheel.Radius);
				if (load > 0f)
					ApplyContactForce(entity, ref wheel, deltaTime * (load / totalLoad), contact, center);
			}
			while (m_contacts.TryGetNextValue(out contact, ref iterator));
			wheel.SpinSpeed = math.dot(RelativeVelocity(entity, primary.Other), wheel.LastForceDirection);
		}

		private void CollectTrackContacts(Entity wheel, float3 center, float radius, NativeArray<Entity> tracks)
		{
			byte layer = PartBuildLayerUtility.GetLayer(EntityManager, wheel);
			CollisionFilter filter = m_colliderLookup[wheel].Value.Value.GetCollisionFilter();
			foreach (Entity link in tracks)
			{
				var network = m_trackNetworkLookup[link];
				PhysicsMass linkMass = m_massLookup[link];
				if (!network.IsHalf || network.HalfLayer != layer || linkMass.InverseMass <= 0f)
					continue;

				// Use each variant's baked plate geometry, including ordinary plates in older loops.
				LocalTransform pose = m_localTransformLookup[link];
				PhysicsCollider collider = m_colliderLookup[link];
				var input = new PointDistanceInput
				{
					Position = math.rotate(math.inverse(pose.Rotation), center - pose.Position),
					MaxDistance = radius + TrackContactTolerance,
					Filter = filter
				};
				if (!collider.IsValid || !collider.Value.Value.CalculateDistance(input, out DistanceHit hit))
					continue;

				float3 point = pose.Position + math.rotate(pose.Rotation, hit.Position);
				float3 treadMotion = math.cross(new float3(0f, 0f, 1f), point - center);
				float lever = math.length(treadMotion);
				if (lever <= 1e-3f) continue;
				float3 tangent = treadMotion / lever;
				float linkInverseMass = InverseMassAlong(linkMass, pose, point, tangent);
				m_trackContacts.Add(new TrackContact
				{
					Link = link, Pose = pose, Mass = linkMass, Point = point, Tangent = tangent,
					LinkEffectiveMass = 1f / linkInverseMass, Distance = hit.Distance
				});
			}
		}

		private bool DriveTrack(Entity entity, ref Wheel wheel, float deltaTime, NativeArray<Entity> tracks)
		{
			if (tracks.Length == 0 || !m_colliderLookup.TryGetComponent(entity, out PhysicsCollider collider) || !collider.IsValid
				|| !m_massLookup.TryGetComponent(entity, out PhysicsMass mass) || mass.InverseMass <= 0f
				|| !m_velocityLookup.TryGetComponent(entity, out PhysicsVelocity wheelVelocity)) return false;

			LocalTransform pose = m_localTransformLookup[entity];
			float3 center = pose.Position + math.rotate(pose.Rotation, wheel.TreadCenter);
			// The wheel body can be welded to the vehicle. The tire spins about its own
			// pivot with the effective inertia of a disk (I = mR²/2).
			float inverseTreadMass = 2f * mass.InverseMass;
			int firstContact = m_trackContacts.Length;
			CollectTrackContacts(entity, center, wheel.Radius, tracks);
			int contactCount = m_trackContacts.Length - firstContact;
			if (contactCount == 0) return false;
			NativeArray<TrackContact> contacts = m_trackContacts.AsArray().GetSubArray(firstContact, contactCount);
			foreach (TrackContact contact in contacts)
				m_sharedTrackContacts |= !m_grippingLinks.Add(contact.Link);
			m_trackDrives.Add(new TrackDrive { Wheel = entity, FirstContact = firstContact, ContactCount = contactCount });

			float treadSpeed = wheel.TrackTreadSpeed;
			float motorDirection = -math.sign(wheel.Throttle);
			float drivenSpeed = motorDirection * treadSpeed;
			if (wheel.Enabled && wheel.MaximumSpeed > 0f && drivenSpeed < wheel.MaximumSpeed)
			{
				float falloff = math.sqrt(1f - math.saturate(drivenSpeed / wheel.MaximumSpeed));
				float drive = -wheel.Throttle * wheel.MaximumForce * falloff * deltaTime * inverseTreadMass;
				treadSpeed += motorDirection * math.min(math.abs(drive), wheel.MaximumSpeed - drivenSpeed);
			}

			SolveTrackGrip(contacts, mass, pose, inverseTreadMass, ref wheelVelocity, ref treadSpeed);
			m_velocityLookup[entity] = wheelVelocity;
			TrackContact first = contacts[0];
			RecordContact(ref wheel, center, first.Point, math.normalizesafe(center - first.Point));
			wheel.LastForceDirection = first.Tangent;
			wheel.TrackTreadSpeed = treadSpeed;
			return true;
		}

		private void SolveSharedTrackGrip()
		{
			// A tire can disturb a link that was already solved by another tire.
			// Repeat the contact solve until the shared links settle, without reapplying motor power.
			for (int pass = 0; pass < SharedTrackGripPasses; pass++)
			{
				float peakSlip = 0f;
				foreach (TrackDrive drive in m_trackDrives)
				{
					Entity entity = drive.Wheel;
					Wheel wheel = EntityManager.GetComponentData<Wheel>(entity);
					PhysicsMass mass = m_massLookup[entity];
					PhysicsVelocity velocity = m_velocityLookup[entity];
					NativeArray<TrackContact> contacts = m_trackContacts.AsArray().GetSubArray(drive.FirstContact, drive.ContactCount);
					float slip = SolveTrackGrip(contacts, mass, m_localTransformLookup[entity],
						2f * mass.InverseMass, ref velocity, ref wheel.TrackTreadSpeed);
					peakSlip = math.max(peakSlip, slip);
					m_velocityLookup[entity] = velocity;
					EntityManager.SetComponentData(entity, wheel);
				}
				if (peakSlip <= SharedTrackSlipTolerance) break;
			}
		}

		private void UpdateTrackVisuals(float deltaTime)
		{
			foreach (TrackDrive drive in m_trackDrives)
			{
				Entity entity = drive.Wheel;
				Wheel wheel = EntityManager.GetComponentData<Wheel>(entity);
				LocalTransform pose = m_localTransformLookup[entity];
				float3 center = pose.Position + math.rotate(pose.Rotation, wheel.TreadCenter);
				float angular = m_velocityLookup[entity].GetAngularVelocityWorldSpace(m_massLookup[entity], pose.Rotation).z;
				wheel.SpinSpeed = -(wheel.TrackTreadSpeed + angular * wheel.Radius);
				NativeArray<TrackContact> contacts = m_trackContacts.AsArray().GetSubArray(drive.FirstContact, drive.ContactCount);
				UpdateTrackRolling(contacts, ref wheel, center, deltaTime);
				UpdateVisual(ref wheel, m_localToWorldLookup[entity].Rotation, deltaTime);
				EntityManager.SetComponentData(entity, wheel);
			}
		}

		private float SolveTrackGrip(NativeArray<TrackContact> contacts, PhysicsMass mass, LocalTransform pose,
			float inverseTreadMass, ref PhysicsVelocity wheelVelocity, ref float treadSpeed)
		{
			float3 wheelCenter = mass.GetCenterOfMassWorldSpace(pose.Position, pose.Rotation);
			quaternion motionFromWorld = math.inverse(math.mul(pose.Rotation, mass.InertiaOrientation));
			float3 angularWeight = math.sqrt(mass.InverseInertia);
			float linearWeight = math.sqrt(mass.InverseMass);
			float treadWeight = math.sqrt(inverseTreadMass);
			double3x3 linear = double3x3.identity;
			double3x3 angular = double3x3.identity;
			double3x3 mixed = default;
			double3 linearSlip = default;
			double3 angularSlip = default;
			float peakSlip = 0f;

			// Each link is touched once by this tire. Eliminate its local response and
			// solve the shared wheel translation, rigid-body rotation and tread spin together.
			for (int i = 0; i < contacts.Length; i++)
			{
				TrackContact contact = contacts[i];
				PhysicsVelocity linkVelocity = m_velocityLookup[contact.Link];
				float3 tire = wheelVelocity.GetLinearVelocity(mass, pose.Position, pose.Rotation, contact.Point);
				float3 link = linkVelocity.GetLinearVelocity(contact.Mass, contact.Pose.Position, contact.Pose.Rotation, contact.Point);
				float3 torque = math.cross(contact.Point - wheelCenter, contact.Tangent);
				// Use the tread speed at the wheel radius. The closest point on a
				// thick plate can sit inside the tire's collision envelope.
				contact.Slip = math.dot(tire - link, contact.Tangent) + treadSpeed;
				peakSlip = math.max(peakSlip, math.abs(contact.Slip));
				contact.LinearJacobian = new double3(contact.Tangent.xy * linearWeight, treadWeight);
				contact.AngularJacobian = math.rotate(motionFromWorld, torque) * angularWeight;
				contacts[i] = contact;

				double3 weightedLinear = contact.LinearJacobian * contact.LinkEffectiveMass;
				double3 weightedAngular = contact.AngularJacobian * contact.LinkEffectiveMass;
				linear += OuterProduct(weightedLinear, contact.LinearJacobian);
				angular += OuterProduct(weightedAngular, contact.AngularJacobian);
				mixed += OuterProduct(weightedLinear, contact.AngularJacobian);
				linearSlip -= weightedLinear * contact.Slip;
				angularSlip -= weightedAngular * contact.Slip;
			}

			// Eliminate the three rigid-body angular degrees of freedom using the Schur complement.
			double3x3 inverseAngular = math.inverse(angular);
			double3x3 mixedTranspose = math.transpose(mixed);
			double3x3 linearFromAngular = math.mul(mixed, inverseAngular);
			double3x3 reducedLinear = linear - math.mul(linearFromAngular, mixedTranspose);
			double3 deltaLinear = math.mul(math.inverse(reducedLinear), linearSlip - math.mul(linearFromAngular, angularSlip));
			double3 deltaAngular = math.mul(inverseAngular, angularSlip - math.mul(mixedTranspose, deltaLinear));

			foreach (TrackContact contact in contacts)
			{
				double residual = contact.Slip + math.dot(contact.LinearJacobian, deltaLinear) + math.dot(contact.AngularJacobian, deltaAngular);
				float magnitude = (float)(residual * contact.LinkEffectiveMass);
				float3 impulse = contact.Tangent * magnitude;
				PhysicsVelocity linkVelocity = m_velocityLookup[contact.Link];
				linkVelocity.ApplyImpulse(contact.Mass, contact.Pose.Position, contact.Pose.Rotation, impulse, contact.Point);
				m_velocityLookup[contact.Link] = linkVelocity;
				wheelVelocity.ApplyImpulse(mass, pose.Position, pose.Rotation, -impulse, contact.Point);
				treadSpeed -= magnitude * inverseTreadMass;
			}
			return peakSlip;
		}

		private static double3x3 OuterProduct(double3 a, double3 b)
		{
			return new double3x3(a * b.x, a * b.y, a * b.z);
		}

		private static void UpdateTrackRolling(NativeArray<TrackContact> contacts, ref Wheel wheel, float3 center, float deltaTime)
		{
			TrackContact closest = contacts[0];
			foreach (TrackContact contact in contacts)
			{
				if (contact.Distance < closest.Distance) closest = contact;
				if (contact.Link != wheel.TrackRollingLink) continue;

				float2 previous = wheel.TrackRollingOffset;
				float2 current = (contact.Pose.Position + math.rotate(contact.Pose.Rotation, wheel.TrackRollingPoint) - center).xy;
				if (math.lengthsq(current) <= 1e-6f) continue;

				// The point is fixed to the plate. Its travel about the axle gives the
				// rotation that actually took place during the last physics step.
				float radians = math.atan2(previous.x * current.y - previous.y * current.x, math.dot(previous, current));
				wheel.SpinSpeed = -radians * wheel.Radius / deltaTime;
			}

			wheel.TrackRollingLink = closest.Link;
			wheel.TrackRollingPoint = math.rotate(math.inverse(closest.Pose.Rotation), closest.Point - closest.Pose.Position);
			wheel.TrackRollingOffset = (closest.Point - center).xy;
		}

		private static float InverseMassAlong(PhysicsMass mass, LocalTransform pose, float3 point, float3 direction)
		{
			float3 offset = point - mass.GetCenterOfMassWorldSpace(pose.Position, pose.Rotation);
			quaternion motionRotation = math.mul(pose.Rotation, mass.InertiaOrientation);
			float3 impulseArm = math.rotate(math.inverse(motionRotation), math.cross(offset, direction));
			return mass.InverseMass + math.dot(impulseArm * impulseArm, mass.InverseInertia);
		}

		private static float TreadLoad(TreadContact contact, float3 center, float radius)
		{
			float3 offset = center - contact.Point;
			// Unity.Physics reports the manifold point on the tire surface, while Havok and
			// Anvil may report the manifold centroid after solving the compound shape. The
			// latter can be well inside the tire, so the old radial-distance test discarded
			// real wheel-to-track contacts and left only the ground-ray fallback.
			float maxDistance = radius + 0.35f;
			if (math.lengthsq(offset) > maxDistance * maxDistance
				|| math.abs(contact.Normal.z) > 0.9f)
				return 0f;
			return math.max(0.001f, contact.Load);
		}

		private static void CanonicalizeContact(ref TreadContact contact, float3 center)
		{
			float3 radial = center - contact.Point;
			if (math.lengthsq(radial) <= 1e-8f) return;
			float3 normal = math.normalizesafe(contact.Normal, math.normalize(radial));
			if (math.dot(normal, radial) < 0f)
				contact.Normal = -normal;
			else
				contact.Normal = normal;
		}

		// Merged wheels have no individual body ID. Sticky wheels also need their
		// short ray reach to keep pulling towards a surface across small gaps.
		private void RaycastGround(Entity entity, ref Wheel wheel, float3 pivotPosition, CollisionWorld collisionWorld, out RaycastHit hit)
		{
			float3 down = math.normalizesafe(new float3(UserSettings.Instance.SimulationSettings.GravityX,
				UserSettings.Instance.SimulationSettings.GravityY, 0f), new float3(0f, -1f, 0f));
			float3 previous = math.normalizesafe(wheel.LastContactDirection, down);
			float distance = wheel.Radius + 0.1f;
			if (CastTreadRay(entity, pivotPosition, previous * distance, collisionWorld, out hit)
				|| (math.dot(previous, down) < 0.999f && CastTreadRay(entity, pivotPosition, down * distance, collisionWorld, out hit)))
				RecordContact(ref wheel, pivotPosition, hit.Position, hit.SurfaceNormal);
		}

		private bool CastTreadRay(Entity entity, float3 pivotPosition, float3 ray, CollisionWorld collisionWorld, out RaycastHit hit)
		{
			hit = default;
			RaycastInput input = new RaycastInput
			{
				Start = pivotPosition,
				End = pivotPosition + ray,
				Filter = MegaStructure.Active ? new CollisionFilter
				{
					BelongsTo = uint.MaxValue,
					CollidesWith = ~MegaStructure.VehicleCategory
				} : CollisionFilter.Default
			};
			m_rayHits.Clear();
			if (Bpsim.Physics.Anvil.AnvilStepSystem.Active)
			{
				// Anvil 后端：Unity.Physics 的 broadphase 在 Anvil 模式下不维护，射线直接问 box3d。
				// input.Filter 的 CollidesWith 位掩码原样透传（巨构模式下整车被剪掉）。
				var anvil = Bpsim.Physics.Anvil.AnvilStepSystem.Anvil;
				if (anvil == null || !anvil.IsCreated ||
					anvil.CastRayAll(m_rayHits, input.Start, input.End - input.Start, input.Filter.CollidesWith) <= 0)
				{
					return false;
				}
			}
			else
			{
				AllHitsCollector<RaycastHit> collector = new AllHitsCollector<RaycastHit>(1f, ref m_rayHits);
				if (!collisionWorld.CastRay(input, ref collector))
				{
					return false;
				}
			}
			bool found = false;
			float bestFraction = float.MaxValue;
			for (int i = 0; i < m_rayHits.Length; i++)
			{
				RaycastHit candidate = m_rayHits[i];
				if (candidate.Fraction <= 0f || candidate.Fraction >= bestFraction || MegaStructure.IsVehicleBody(candidate.Entity)
					|| BelongsToPart(candidate.Entity, entity) || math.abs(candidate.SurfaceNormal.z) > 0.9f)
				{
					continue;
				}
				bestFraction = candidate.Fraction;
				hit = candidate;
				found = true;
			}
			return found;
		}

		/// <summary>命中的实体是否属于这台轮子自己的部件层级。</summary>
		private bool BelongsToPart(Entity candidate, Entity root)
		{
			if (candidate == root)
			{
				return true;
			}
			if (!m_groupLookup.HasBuffer(root))
			{
				return false;
			}
			DynamicBuffer<LinkedEntityGroup> group = m_groupLookup[root];
			for (int i = 1; i < group.Length; i++)
			{
				if (group[i].Value == candidate)
				{
					return true;
				}
			}
			return false;
		}

		private static void RecordContact(ref Wheel wheel, float3 center, float3 point, float3 normal)
		{
			wheel.HasContact = true;
			wheel.Grounded = true;
			wheel.ContactTicks++;
			wheel.LastContactDirection = math.normalizesafe(point - center);
			wheel.LastForceDirection = math.normalizesafe(math.cross(normal, new float3(0f, 0f, 1f)));
		}

		private float3 RelativeVelocity(Entity wheel, Entity other)
		{
			float3 wheelVelocity = m_velocityLookup.TryGetComponent(wheel, out var velocity) ? velocity.Linear : float3.zero;
			return m_velocityLookup.TryGetComponent(other, out var surface) ? wheelVelocity - surface.Linear : wheelVelocity;
		}

		private void ApplyContactForce(Entity entity, ref Wheel wheel, float deltaTime, TreadContact contact, float3 pivotPosition)
		{
			float3 tangent = TreadTangent(contact, pivotPosition);
			float speed = math.dot(RelativeVelocity(entity, contact.Other), tangent);
			wheel.SpinSpeed = speed;
			if (wheel.Enabled && wheel.IsPowered && math.abs(speed) < wheel.MaximumSpeed)
			{
				float falloff = math.sqrt(1f - math.abs(speed) / wheel.MaximumSpeed);
				float force = wheel.Throttle * wheel.MaximumForce * falloff;
				float3 impulse = tangent * (force * deltaTime);
				ApplyImpulseAtPoint(entity, impulse, contact.Point);
				ApplyImpulseAtPoint(contact.Other, -impulse, contact.Point);
			}
			if (wheel.Kind == WheelKind.Sticky)
			{
				ApplyStickyForce(entity, ref wheel, deltaTime, contact.Normal, pivotPosition, contact);
			}
		}

		/// <summary>
		/// 轮胎在接触点上的线速度方向 = <c>ω × r</c> 的切向，也就是绕接触半径转 90°。
		/// <para>
		/// BPSS 用的是 <c>Vector3.Cross(hit.normal, Vector3.forward)</c>：它只在「射线从轮心往下打、
		/// 命中面法线朝上」时才对。大轮子咬进履带环时接触发生在轮子**侧面**，法线横向朝外，
		/// 那个公式给出的切向几乎是竖直的 —— 轮子把履带往上顶，而不是沿着履带环方向带走，
		/// 这正是「大轮子带不动铰链履带」的直接原因。改按轮缘切向取方向后，接地的那一支
		/// 与 BPSS 公式完全一致（radial 朝下 → <c>cross(z, -y) = +x</c>），侧面接触也对。
		/// </para>
		/// </summary>
		private static float3 TreadTangent(TreadContact contact, float3 center)
		{
			float3 radial = contact.Point - center;
			if (math.lengthsq(radial) > 1e-6f)
			{
				float3 rim = math.cross(new float3(0f, 0f, 1f), math.normalize(radial));
				if (math.lengthsq(rim) > 1e-6f) return math.normalize(rim);
			}
			return math.normalizesafe(math.cross(contact.Normal, new float3(0f, 0f, 1f)));
		}

		/// <summary>BPSS <c>StickyWheel</c> 的两段额外力：贴地阻尼 + 吸附地面的法向力。</summary>
		private void ApplyStickyForce(Entity entity, ref Wheel wheel, float deltaTime, float3 normal, float3 pivotPosition, TreadContact hit)
		{
			float3 midpoint = (pivotPosition + hit.Point) * 0.5f;
			float3 dragAxis = math.cross(normal, new float3(0f, 0f, -1f));
			float3 velocity = (m_velocityLookup.HasComponent(entity) ? m_velocityLookup[entity].Linear : float3.zero);
			float dragSpeed = math.dot(velocity, dragAxis);
			ApplyImpulseAtPoint(entity, dragAxis * (wheel.Drag * dragSpeed * deltaTime), midpoint);
			if (wheel.Stickiness <= 0f)
			{
				return;
			}
			// BPSS 只在命中静态地面（colliderRigidbody == null）时才加吸附力。
			if (m_massLookup.TryGetComponent(hit.Other, out PhysicsMass mass) && mass.InverseMass > 0f)
			{
				return;
			}
			float3 towardSurface = math.normalizesafe(hit.Point - pivotPosition, -normal);
			ApplyImpulseAtPoint(entity, towardSurface * (wheel.Stickiness * deltaTime), midpoint);
		}

		/// <summary>
		/// 复现 BPSS <c>rigidbody.AddForceAtPosition(force, point, ForceMode.Force)</c>：
		/// 力 × dt 转成冲量，同时施加线性与角冲量。
		/// </summary>
		private void ApplyImpulseAtPoint(Entity entity, float3 impulse, float3 point)
		{
			if (!m_velocityLookup.TryGetComponent(entity, out PhysicsVelocity velocity)
				|| !m_massLookup.TryGetComponent(entity, out PhysicsMass mass)
				|| !m_localToWorldLookup.TryGetComponent(entity, out LocalToWorld world))
			{
				return;
			}
			if (mass.InverseMass <= 0f)
			{
				return;
			}
			velocity.ApplyImpulse(mass, world.Position, world.Rotation, impulse, point);
			m_velocityLookup[entity] = velocity;
		}

		/// <summary>BPSS <c>Update()</c>：按滚动速度转 <c>WheelPivot</c>，<c>FakeWheelPivot</c> 只摆动。</summary>
		private void UpdateVisual(ref Wheel wheel, quaternion rotation, float deltaTime)
		{
			wheel.TrackPreviousAngle = wheel.Angle;
			if (wheel.Circumference > 0f)
			{
				wheel.Angle += -360f * wheel.SpinSpeed / wheel.Circumference * deltaTime;
			}
			ApplyVisualPose(wheel, rotation, wheel.Angle, ref m_localTransformLookup);
		}

		internal static void ApplyVisualPose(in Wheel wheel, quaternion rotation, float angle, ref ComponentLookup<LocalTransform> pivots)
		{
			float z = ZDegrees(rotation);
			if (wheel.Pivot != Entity.Null && pivots.HasComponent(wheel.Pivot))
			{
				LocalTransform transform = pivots[wheel.Pivot];
				transform.Rotation = quaternion.RotateZ(math.radians(angle - z));
				pivots[wheel.Pivot] = transform;
			}
			if (wheel.FakePivot != Entity.Null && pivots.HasComponent(wheel.FakePivot))
			{
				float swing = math.sin(2f * math.radians(angle)) * 8f;
				LocalTransform transform = pivots[wheel.FakePivot];
				transform.Rotation = quaternion.RotateZ(math.radians(swing - z));
				pivots[wheel.FakePivot] = transform;
			}
		}

		/// <summary>
		/// 复现 Unity 的 <c>transform.rotation.eulerAngles.z</c>。Unity 的欧拉角顺序是 ZXY，
		/// 旋转矩阵为 <c>Ry * Rx * Rz</c>，其 z 分量 = <c>atan2(m10, m11)</c>。
		/// </summary>
		private static float ZDegrees(quaternion rotation)
		{
			float4 q = rotation.value;
			float m10 = 2f * (q.x * q.y + q.w * q.z);
			float m11 = 1f - 2f * (q.x * q.x + q.z * q.z);
			return math.degrees(math.atan2(m10, m11));
		}

		/// <summary>
		/// 与 <c>FanPropellerSystem.GetPowerFactor</c> 相同的公式（BPSS
		/// <c>Contraption.GetEnginePowerFactor</c>）：焊接组件内 EnginePower / PowerConsumption。
		/// </summary>
		private static float GetPowerFactor(int componentIndex, Reference<PartSimulatorUnmanaged> simulator)
		{
			if (componentIndex < 0 || componentIndex >= simulator.Value.ConnectedComponents.Length)
			{
				return 1f;
			}
			ConnectedComponentInfo info = simulator.Value.ConnectedComponents[componentIndex];
			float factor = 0f;
			if (info.PowerConsumption > 1f)
			{
				factor = math.min(info.EnginePower / info.PowerConsumption, 20f);
			}
			else if (info.EnginePower > 0f)
			{
				factor = 1f;
			}
			return math.pow(factor, (factor > 1f) ? 0.585f : 0.75f);
		}
	}

	// Use the same interpolation fraction as the wheel body and the belt links.
	[UpdateInGroup(typeof(TransformSystemGroup))]
	[UpdateAfter(typeof(SmoothRigidBodiesGraphicalMotion))]
	[UpdateBefore(typeof(LocalToWorldSystem))]
	internal partial class TrackWheelVisualSystem : SystemBase
	{
		protected override void OnCreate() => RequireForUpdate<MostRecentFixedTime>();

		protected override void OnUpdate()
		{
			DynamicBuffer<MostRecentFixedTime> times = SystemAPI.GetSingletonBuffer<MostRecentFixedTime>(isReadOnly: true);
			if (times.Length == 0 || times[0].DeltaTime <= 0d) return;

			MostRecentFixedTime step = times[0];
			float interpolation = math.saturate((float)((SystemAPI.Time.ElapsedTime - step.ElapsedTime) / step.DeltaTime));
			var pivots = GetComponentLookup<LocalTransform>();
			foreach (var (state, world) in SystemAPI.Query<RefRO<Wheel>, RefRO<LocalToWorld>>()
				.WithAll<PhysicsGraphicalInterpolationBuffer>())
			{
				ref readonly Wheel wheel = ref state.ValueRO;
				if (wheel.TrackRollingLink == Entity.Null) continue;
				float angle = math.lerp(wheel.TrackPreviousAngle, wheel.Angle, interpolation);
				WheelSystem.ApplyVisualPose(wheel, world.ValueRO.Rotation, angle, ref pivots);
			}
		}
	}
}
