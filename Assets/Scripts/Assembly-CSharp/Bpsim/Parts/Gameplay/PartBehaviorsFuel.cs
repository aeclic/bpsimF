using Bpsim.Parts.Simulation;
using System.Collections.Generic;
using Unity.Mathematics;
using Unity.Physics;
using UnityEngine;

namespace Bpsim.Parts.Gameplay
{
	/// <summary>Fuel tank supply, mass, liquid level and impact damage.</summary>
	public sealed class FuelBoxBehavior : PartBehavior
	{
		private const float DefaultCapacity = 4f;

		private const float InfiniteCapacity = 1E+10f;

		private const float LevelEpsilon = 0.002f;

		private float m_lastRatio = -1f;

		private int m_writes;
		private bool m_explosive;
		private bool m_spent;
		private float m_weightedSpeed, m_otherMass, m_lightSpeed;
		private readonly Queue<(float Time, float Speed)> m_impacts = new Queue<(float, float)>();
		private float m_recentImpact;

		public override void Init()
		{
			PartGameplayUtil.TryGetGrid(Part, out int _, out int __, out int rotation, out bool _);
			float capacity = DefaultCapacity;
			bool infinite = false;
			bool explosive = true;
			// Both projects serialize 0/90/180/270/45/135/225/315, not consecutive 45-degree steps.
			switch (rotation)
			{
			case 1:
			case 4:
				// Deg_45 / Deg_90：立着放的油箱不可爆。
				explosive = false;
				break;
			case 5:
			case 2:
				// Deg_135 / Deg_180：容量拉到 1E+10（原版就是这么做"接近无限"的）。
				capacity = InfiniteCapacity;
				infinite = true;
				break;
			case 6:
			case 3:
				// Deg_225 / Deg_270：容量 1E+10 且标记为无限。
				capacity = InfiniteCapacity;
				infinite = true;
				explosive = false;
				break;
			}
			FuelContainer container = new FuelContainer
			{
				Amount = capacity,
				Capacity = capacity,
				SuppliedStep = 0f,
				Infinite = (byte)(infinite ? 1 : 0)
			};
			if (Em.HasComponent<FuelContainer>(Part))
			{
				Em.SetComponentData(Part, container);
			}
			else
			{
				Em.AddComponentData(Part, container);
			}
			Enabled = true;
			m_explosive = explosive;
			if (m_explosive) TNTCollisionSetup.EnableEvents(Part);
			FuelSystem.MarkDirty();
			m_lastRatio = -1f;
			Manager.Log("fuelbox#" + Info.PartIndex + ": capacity=" + capacity.ToString("F1")
				+ " infinite=" + infinite + " explosive=" + explosive);
			UpdateVisual(force: true);
			UpdateMass(container);
		}

		public override void Trigger()
		{
			// BPSS FuelBox 没有 OnTouch（IsTriggerable 也是 false），点它不该有反应。
		}

		internal void UpdateFuel()
		{
			UpdateMass(Em.GetComponentData<FuelContainer>(Part));
			UpdateVisual(force: false);
		}

		internal void OnImpact(float speed, float otherMass)
		{
			if (!m_explosive || m_spent || otherMass <= 0f) return;
			m_weightedSpeed += speed * otherMass;
			m_otherMass += otherMass;
		}

		internal void OnLightImpact(float speed)
		{
			if (m_explosive && !m_spent) m_lightSpeed += speed;
		}

		public override void Tick(float deltaTime)
		{
			if (!m_explosive || m_spent) return;
			float time = Time.fixedTime;
			float impact = m_lightSpeed + 2f * m_weightedSpeed / (2f + m_otherMass);
			m_weightedSpeed = m_otherMass = m_lightSpeed = 0f;
			while (m_impacts.Count > 0 && m_impacts.Peek().Time < time - 1f)
				m_recentImpact -= m_impacts.Dequeue().Speed;
			if (impact <= 50f) return;
			m_impacts.Enqueue((time, impact));
			m_recentImpact += impact;
			if (m_recentImpact > 250f) Explode();
		}

		internal void Explode()
		{
			if (!m_explosive || m_spent) return;
			m_spent = true;
			Enabled = false;
			TNTCollisionSetup.StopEvents(Part);
			float3 origin = Position();
			foreach (var target in PartGameplayUtil.Simulator.Parts)
			{
				if (target == Part || !Em.Exists(target) || !Em.HasComponent<PhysicsMass>(target)) continue;
				float3 offset = PartGameplayUtil.Position(target) - origin;
				float distance = math.length(offset.xy);
				if (distance > 8f) continue;
				offset.z = 0f;
				float impulse = 200f / math.pow(math.max(distance, 1f), 1.5f);
				float inverseMass = Em.GetComponentData<PhysicsMass>(target).InverseMass;
				if (inverseMass > 2.5f) impulse /= inverseMass > 10f ? inverseMass : 0.4f * inverseMass;
				TNTImpulse.Apply(target, math.normalizesafe(offset) * impulse);
				if (Manager.Find(target) is TNTBehavior tnt) tnt.Explode();
			}
			BpsimExplosionVisual.Spawn(origin);
			BplePartAudio.Play("TNT_explosion");
			Manager.Retire(Part);
		}

		private void UpdateMass(FuelContainer container)
		{
			if (Em.HasComponent<MegaPartOffset>(Part) || !Em.HasComponent<PhysicsMass>(Part)) return;
			PhysicsMass mass = Em.GetComponentData<PhysicsMass>(Part);
			if (mass.InverseMass <= 0f) return;
			float inverseMass = math.rcp(2f + math.min(container.Amount, DefaultCapacity));
			if (mass.InverseMass == inverseMass) return;
			mass.InverseInertia *= inverseMass / mass.InverseMass;
			mass.InverseMass = inverseMass;
			Em.SetComponentData(Part, mass);
		}

		private void UpdateVisual(bool force)
		{
			if (!Em.HasComponent<FuelContainer>(Part))
			{
				return;
			}
			FuelContainer container = Em.GetComponentData<FuelContainer>(Part);
			float ratio = (container.Capacity > 0f) ? math.saturate(container.Amount / container.Capacity) : 0f;
			if (!force && math.abs(ratio - m_lastRatio) < LevelEpsilon)
			{
				return;
			}
			m_lastRatio = ratio;
			m_writes += PartGameplayUtil.SetFuelLevel(Part, ratio);
		}

		public override string Describe()
		{
			FuelContainer container = Em.HasComponent<FuelContainer>(Part) ? Em.GetComponentData<FuelContainer>(Part) : default(FuelContainer);
			float ratio = (container.Capacity > 0f) ? math.saturate(container.Amount / container.Capacity) : 0f;
			return "fuelbox#" + Info.PartIndex + " amount=" + container.Amount.ToString("F3")
				+ " capacity=" + container.Capacity.ToString("F1")
				+ " ratio=" + ratio.ToString("F3")
				+ " infinite=" + (container.Infinite != 0)
				+ " supplied=" + container.SuppliedStep.ToString("F4")
				+ " levelWrites=" + m_writes;
		}
	}

	/// <summary>Fuel pipe ports and the normally closed valve.</summary>
	public sealed class FuelTubeBehavior : PartBehavior
	{
		private FuelTubeKind m_kind;

		public override void Init()
		{
			// 索引映射照 BPSS CurrentTubeType。
			m_kind = Info.PartIndex switch
			{
				3 => FuelTubeKind.Auto,
				5 => FuelTubeKind.Valve,
				_ => FuelTubeKind.Common
			};
			FuelTubeLink link = new FuelTubeLink
			{
				Kind = (byte)m_kind,
				Open = (byte)(m_kind == FuelTubeKind.Valve ? 0 : 1)
			};
			if (Em.HasComponent<FuelTubeLink>(Part))
			{
				Em.SetComponentData(Part, link);
			}
			else
			{
				Em.AddComponentData(Part, link);
			}
			Enabled = false;
			FuelSystem.MarkDirty();
			if (m_kind == FuelTubeKind.Auto) ConfigureAutoPipe();
			Manager.Log("fueltube#" + Info.PartIndex + ": kind=" + m_kind);
		}

		private unsafe void ConfigureAutoPipe()
		{
			PartTransform grid = Em.GetComponentData<PartTransform>(Part);
			int ports = FuelTubeVisual.UpdateAuto(Em, PartGameplayUtil.Simulator.PartMap, Part,
				grid.X, grid.Y, PartBuildLayerUtility.GetLayer(Em, Part));
			var (sprite, turns) = FuelTubeVisual.Shape(ports);
			if (sprite == 4 || Em.HasComponent<MegaPartOffset>(Part) || !Em.HasComponent<PhysicsCollider>(Part)) return;
			PhysicsCollider previous = Em.GetComponentData<PhysicsCollider>(Part);
			if (!previous.Value.IsCreated || previous.Value.Value.Type != ColliderType.Box) return;
			var box = (Unity.Physics.BoxCollider*)previous.Value.GetUnsafePtr();
			BoxGeometry original = box->Geometry;
			int rotation = (turns - (grid.Rotation & 3)) & 3;
			quaternion orientation = quaternion.RotateZ(rotation * math.PI / 2f);
			float3 center = sprite == 2 ? new float3(0.15f, -0.15f, 0) : new float3(0, 0.1f, 0);
			float3 size = sprite == 2 ? new float3(0.7f, 0.7f, 1f) : new float3(1f, 0.8f, 1f);
			BoxGeometry shape = new BoxGeometry
			{
				Center = original.Center + math.rotate(orientation, center) * original.Size,
				Size = size * ((rotation & 1) == 0 ? original.Size : original.Size.yxz),
				Orientation = orientation,
			};
			shape.BevelRadius = math.min(original.BevelRadius, 0.5f * math.cmin(shape.Size));
			var collider = Unity.Physics.BoxCollider.Create(shape, box->GetCollisionFilter(), box->Material);
			PartGameplayUtil.Simulator.TrackScaledCollider(collider);
			if (!Em.HasComponent<PartIsolatedCollider>(Part)) Em.AddComponent<PartIsolatedCollider>(Part);
			Em.SetComponentData(Part, new PhysicsCollider { Value = collider });
			if (Em.HasComponent<PhysicsMass>(Part))
			{
				PhysicsMass mass = Em.GetComponentData<PhysicsMass>(Part);
				if (mass.InverseMass > 0f)
					Em.SetComponentData(Part, PhysicsMass.CreateDynamic(collider.Value.MassProperties, math.rcp(mass.InverseMass)));
			}
		}

		public override void Trigger()
		{
			if (m_kind != FuelTubeKind.Valve || !Em.HasComponent<FuelTubeLink>(Part))
			{
				return;
			}
			FuelTubeLink link = Em.GetComponentData<FuelTubeLink>(Part);
			link.Open = (byte)((link.Open != 0) ? 0 : 1);
			Em.SetComponentData(Part, link);
			Enabled = link.Open != 0;
			FuelSystem.MarkDirty();
			// 立刻重建：同一帧里紧接着点击发动机时，HasFuelSource() 必须已经看到
			// 「阀门关掉 → 组里没有燃料箱」，否则发动机会带着空油箱启动一次。
			FuelSystem system = FuelSystem.Instance;
			if (system != null)
			{
				system.RebuildNow();
			}
			Manager.Log("fueltube#" + Info.PartIndex + ": valve " + ((link.Open != 0) ? "open" : "closed"));
		}

		public override string Describe()
		{
			bool open = !Em.HasComponent<FuelTubeLink>(Part) || Em.GetComponentData<FuelTubeLink>(Part).Open != 0;
			return "fueltube#" + Info.PartIndex + " kind=" + m_kind
				+ " open=" + open
				+ " enabled=" + Enabled;
		}
	}
}
