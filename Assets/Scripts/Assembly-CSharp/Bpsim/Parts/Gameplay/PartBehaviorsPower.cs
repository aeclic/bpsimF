using System.Collections.Generic;
using Bpsim.Parts.Simulation;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Physics;
using UnityEngine;

namespace Bpsim.Parts.Gameplay
{
	/// <summary>
	/// Applies a velocity change to a whole welded assembly.  A bpsim part is one
	/// rigid body of a compound, so a force applied to the balloon body alone would
	/// be absorbed by the joints; BPSS instead pulls the whole contraption through
	/// the balloon's spring joint.  The extra damping factor keeps very large builds
	/// from levitating on a single balloon.
	/// </summary>
	internal static class ComponentThrust
	{
		/// <summary>
		/// A part only reacts to an impulse when it owns a dynamic body.  Kinematic
		/// anchors (WoodenFrame) and massless parts (the balloon template has mass 0)
		/// have InverseMass 0, so writing PhysicsVelocity into them does nothing.
		/// </summary>
		public static bool Movable(Entity entity)
		{
			EntityManager em = PartGameplayUtil.Em;
			if (!PartGameplayUtil.Alive(entity) || !em.HasComponent<PhysicsMass>(entity))
			{
				return false;
			}
			return em.GetComponentData<PhysicsMass>(entity).InverseMass > 0f;
		}

		/// <summary>Sum of the dynamic masses of the welded assembly around a part.</summary>
		public static float TotalMass(Entity part)
		{
			PartManager manager = PartManager.Instance;
			if (manager == null || manager.PartSimulator == null)
			{
				return 0f;
			}
			PartSimulatorUnmanaged simulator = manager.PartSimulator.Unmanaged;
			int id = PartGameplayUtil.ConnectedComponent(part);
			EntityManager em = PartGameplayUtil.Em;
			float mass = 0f;
			for (int i = 0; i < simulator.Parts.Length; i++)
			{
				Entity candidate = simulator.Parts[i];
				if (!Movable(candidate) || PartGameplayUtil.ConnectedComponent(candidate) != id)
				{
					continue;
				}
				float inverseMass = em.GetComponentData<PhysicsMass>(candidate).InverseMass;
				if (inverseMass > 0f)
				{
					mass += 1f / inverseMass;
				}
			}
			return mass;
		}

		/// <summary>Highest upward speed among the dynamic parts around a balloon.</summary>
		public static float NearbyRiseSpeed(Entity part, float radius)
		{
			PartManager manager = PartManager.Instance;
			if (manager == null || manager.PartSimulator == null)
			{
				return 0f;
			}
			PartSimulatorUnmanaged simulator = manager.PartSimulator.Unmanaged;
			float3 origin = PartGameplayUtil.Position(part);
			float radiusSq = radius * radius;
			float best = 0f;
			for (int i = 0; i < simulator.Parts.Length; i++)
			{
				Entity candidate = simulator.Parts[i];
				if (!Movable(candidate))
				{
					continue;
				}
				if (math.lengthsq(PartGameplayUtil.Position(candidate) - origin) > radiusSq)
				{
					continue;
				}
				best = math.max(best, PartGameplayUtil.LinearVelocity(candidate).y);
			}
			return best;
		}

		public static void Apply(Entity part, float3 delta)
		{
			PartManager manager = PartManager.Instance;
			if (manager == null || manager.PartSimulator == null)
			{
				return;
			}
			PartSimulatorUnmanaged simulator = manager.PartSimulator.Unmanaged;
			int id = PartGameplayUtil.ConnectedComponent(part);
			if (id < 0)
			{
				if (Movable(part))
				{
					PartGameplayUtil.AddVelocity(part, delta);
				}
				return;
			}
			int count = 0;
			for (int i = 0; i < simulator.Parts.Length; i++)
			{
				Entity candidate = simulator.Parts[i];
				if (Movable(candidate) && PartGameplayUtil.ConnectedComponent(candidate) == id)
				{
					count++;
				}
			}
			if (count <= 0)
			{
				return;
			}
			float scale = 1f / (1f + 0.15f * (count - 1));
			float3 scaled = delta * scale;
			for (int j = 0; j < simulator.Parts.Length; j++)
			{
				Entity candidate = simulator.Parts[j];
				if (Movable(candidate) && PartGameplayUtil.ConnectedComponent(candidate) == id)
				{
					PartGameplayUtil.AddVelocity(candidate, scaled);
				}
			}
		}

		/// <summary>
		/// Balloons cannot be welded in bpsim (their extension data has
		/// connectionDirection None and mass 0), so BPSS's "spring joint to the
		/// chassis" is emulated by lifting every dynamic part that sits right next to
		/// the balloon.
		/// </summary>
		public static void LiftNearby(Entity part, float radius, float3 delta)
		{
			PartManager manager = PartManager.Instance;
			if (manager == null || manager.PartSimulator == null)
			{
				return;
			}
			PartSimulatorUnmanaged simulator = manager.PartSimulator.Unmanaged;
			float3 origin = PartGameplayUtil.Position(part);
			float radiusSq = radius * radius;
			int count = 0;
			for (int i = 0; i < simulator.Parts.Length; i++)
			{
				Entity candidate = simulator.Parts[i];
				if (!Movable(candidate))
				{
					continue;
				}
				float3 deltaPosition = PartGameplayUtil.Position(candidate) - origin;
				if (math.lengthsq(deltaPosition) <= radiusSq)
				{
					count++;
				}
			}
			if (count <= 0)
			{
				return;
			}
			float scale = 1f / (1f + 0.15f * (count - 1));
			float3 scaled = delta * scale;
			for (int j = 0; j < simulator.Parts.Length; j++)
			{
				Entity candidate = simulator.Parts[j];
				if (!Movable(candidate))
				{
					continue;
				}
				float3 deltaPosition = PartGameplayUtil.Position(candidate) - origin;
				if (math.lengthsq(deltaPosition) <= radiusSq)
				{
					PartGameplayUtil.AddVelocity(candidate, scaled);
				}
			}
		}
	}

	/// <summary>
	/// BPSS Balloon / Balloons2 / Balloons3 (气球): each balloon body carries a
	/// constant upward lift force and its vertical speed is limited, so a cluster
	/// of balloons lifts the attached contraption.  BPSS hangs the balloon off the
	/// chassis with a spring joint; bpsim's balloon template has mass 0 and cannot
	/// be connected (connectionDirection None), so the lift is applied to the
	/// dynamic parts around it instead.
	/// </summary>
	public sealed class BalloonBehavior : PartBehavior
	{
		public override void Init() => Enabled = true;
		public override void Trigger()
		{
			if (!Em.Exists(Part) || !Em.HasComponent<BalloonBody>(Part)) return;
			var body = Em.GetComponentData<BalloonBody>(Part);
			if (body.Popped) return;
			body.PopRequest = true; Em.SetComponentData(Part, body); Enabled = false;
		}
		public override void Tick(float deltaTime)
		{
			Enabled = Em.Exists(Part) && Em.HasComponent<BalloonBody>(Part)
				&& !Em.GetComponentData<BalloonBody>(Part).PopRequest && !Em.GetComponentData<BalloonBody>(Part).Popped;
		}
		public override string Describe()
		{
			if (!Em.Exists(Part)) return "balloon popped";
			var body = Em.GetComponentData<BalloonBody>(Part);
			return "balloon enabled=" + Enabled + " target=" + body.Target + " force=" + body.Force
				+ " maxSpeed=" + body.MaximumSpeed + " tether=" + body.TetherJoint;
		}
	}

	/// <summary>
	/// BPSS Umbrella: canopy stroke and seven aerodynamic/control modes.
	/// Implementation lives in PartBehaviorsAero.cs.
	/// </summary>
	public sealed partial class UmbrellaBehavior : PartBehavior
	{
	}

	/// <summary>
	/// BPSS PoweredUmbrella (动力雨伞): same canopy, but the powered variant
	/// pushes the contraption upwards while it is switched on.
	/// </summary>
	/// <summary>
	/// Per-fixed-step cache of the per-connected-component power aggregation that
	/// PoweredUmbrellaBehavior needs (engine power / consumption / part count).
	///
	/// Without it, every powered umbrella rescans ALL parts three times per fixed
	/// step: with 92 umbrellas on a 10 000 part save that is ~2.8 M managed
	/// EntityManager lookups per step, and because a long frame lets Unity catch up
	/// ~16 fixed steps (Fixed Timestep 0.02, Maximum Allowed Timestep 0.333), it
	/// inflated one frame from ~1.5 s to ~20 s.
	///
	/// Semantics are unchanged: the aggregation only depends on component
	/// membership and the engine extension values, which cannot change inside a
	/// single fixed step, so one pass per step is exactly equivalent.
	/// </summary>
	public static class ComponentPowerCache
	{
		public struct Summary
		{
			public float EnginePower;
			public float Consumption;
			public int Parts;
		}

		/// <summary>False restores the old per-umbrella rescan behaviour (for A/B tests).</summary>
		public static bool Enabled = true;

		private struct SpatialPowerEntry
		{
			public Entity Entity;
			public float3 Position;
			public float EnginePower;
			public float Consumption;
		}

		private static readonly Dictionary<int, Summary> s_map = new Dictionary<int, Summary>();
		private static readonly List<SpatialPowerEntry> s_spatialEntries = new List<SpatialPowerEntry>();
		private static int s_token = int.MinValue;
		private static int s_spatialPosToken = int.MinValue;
		private static int s_tokenNext;
		private static PartSimulator s_lastSimulator;
		private static int s_lastPartCount = -1;
		private static int s_lastJointCount = -1;
		private static int s_lastCompCount = -1;

		public static void SetEnabled(bool enabled)
		{
			Enabled = enabled;
		}

		public static string Status()
		{
			return "enabled=" + Enabled + " components=" + s_map.Count + " spatial=" + s_spatialEntries.Count + " token=" + s_token + "/" + s_tokenNext;
		}

		/// <summary>Called once per fixed step by PartGameplayManager before ticking behaviours.</summary>
		public static void AdvanceToken()
		{
			s_tokenNext++;
		}

		public static void Invalidate()
		{
			s_lastSimulator = null;
			s_lastPartCount = -1;
			s_lastJointCount = -1;
			s_lastCompCount = -1;
			s_token = int.MinValue;
			s_spatialPosToken = int.MinValue;
		}

		public static bool TryGet(int index, out Summary summary)
		{
			summary = default(Summary);
			if (!Enabled)
			{
				return false;
			}
			PartManager manager = PartManager.Instance;
			if (manager == null || manager.PartSimulator == null)
			{
				return false;
			}
			EnsureFresh(manager.PartSimulator);
			return s_map.TryGetValue(index, out summary);
		}

		/// <summary>
		/// Sums enginePower and consumption of all power-bearing parts within <paramref name="radius"/> of <paramref name="origin"/>
		/// using the per-step cached list of power-bearing parts (typically 0..50 entries instead of scanning 20,000 parts per umbrella).
		/// </summary>
		public static bool TrySumNearbyPower(float3 origin, float radius, out float enginePower, out float consumption)
		{
			enginePower = 0f;
			consumption = 0f;
			if (!Enabled)
			{
				return false;
			}
			PartManager manager = PartManager.Instance;
			if (manager == null || manager.PartSimulator == null)
			{
				return false;
			}
			EnsureFresh(manager.PartSimulator);
			if (s_spatialPosToken != s_tokenNext)
			{
				RefreshSpatialPositions();
				s_spatialPosToken = s_tokenNext;
			}
			float radiusSq = radius * radius;
			for (int i = 0; i < s_spatialEntries.Count; i++)
			{
				SpatialPowerEntry entry = s_spatialEntries[i];
				if (math.distancesq(entry.Position, origin) <= radiusSq)
				{
					enginePower += entry.EnginePower;
					consumption += entry.Consumption;
				}
			}
			return true;
		}

		private static void EnsureFresh(PartSimulator simObj)
		{
			PartSimulatorUnmanaged simulator = simObj.Unmanaged;
			int parts = simulator.Parts.Length;
			int joints = simulator.Joints.Length;
			int comps = simulator.ConnectedComponents.Length;
			if (s_lastSimulator != simObj || parts != s_lastPartCount || joints != s_lastJointCount || comps != s_lastCompCount)
			{
				Rebuild(simulator);
				s_lastSimulator = simObj;
				s_lastPartCount = parts;
				s_lastJointCount = joints;
				s_lastCompCount = comps;
				s_token = s_tokenNext;
				s_spatialPosToken = s_tokenNext;
			}
		}

		private static void RefreshSpatialPositions()
		{
			for (int i = 0; i < s_spatialEntries.Count; i++)
			{
				SpatialPowerEntry entry = s_spatialEntries[i];
				if (PartGameplayUtil.Alive(entry.Entity))
				{
					entry.Position = PartGameplayUtil.Position(entry.Entity);
					s_spatialEntries[i] = entry;
				}
			}
		}

		private static void Rebuild(PartSimulatorUnmanaged simulator)
		{
			s_map.Clear();
			s_spatialEntries.Clear();
			EntityManager em = PartGameplayUtil.Em;
			Unity.Collections.NativeList<Entity> parts = simulator.Parts;
			for (int i = 0; i < parts.Length; i++)
			{
				Entity candidate = parts[i];
				if (!PartGameplayUtil.Alive(candidate))
				{
					continue;
				}
				int index = PartGameplayUtil.ConnectedComponent(candidate);
				Summary summary;
				s_map.TryGetValue(index, out summary);
				summary.Parts++;
				if (em.HasComponent<PartExtensionComponent>(candidate))
				{
					PartExtensionComponent extension = em.GetComponentData<PartExtensionComponent>(candidate);
					float ep = extension.Value.EnginePower;
					float pc = extension.Value.PowerConsumption;
					summary.EnginePower += ep;
					summary.Consumption += pc;
					if (ep != 0f || pc != 0f)
					{
						s_spatialEntries.Add(new SpatialPowerEntry
						{
							Entity = candidate,
							Position = PartGameplayUtil.Position(candidate),
							EnginePower = ep,
							Consumption = pc
						});
					}
				}
				s_map[index] = summary;
			}
		}
	}

	public sealed class PoweredUmbrellaBehavior : PartBehavior
	{
		private const float Gravity = 9.81f;

		// BPSS: m_force = 80 on a 0.2 kg canopy and m_maximumForce = m_force * power
		// factor, applied as a real force to the welded body.
		private const float MaxForce = 80f;

		private const float MaxLiftAcceleration = 40f;

		private const float MaxRiseSpeed = 4.5f;

		private const float MaxFallSpeed = 3.2f;

		private int m_ticks;

		private float m_power = 1f;

		private float m_enginePower;

		private float m_consumption;

		private int m_componentParts;

		/// <summary>
		/// BPSS gates the powered umbrella on the contraption's engine power
		/// (CanBeEnabled => m_hasPower).  The same aggregation exists in bpsim as
		/// ConnectedComponentInfo.EnginePower / PowerConsumption.
		/// </summary>
		private void RefreshPower()
		{
			PartManager manager = PartManager.Instance;
			if (manager == null || manager.PartSimulator == null)
			{
				m_power = 0f;
				return;
			}
			PartSimulatorUnmanaged simulator = manager.PartSimulator.Unmanaged;
			int index = PartGameplayUtil.ConnectedComponent(Part);
			EntityManager em = PartGameplayUtil.Em;
			// Sum the extension data of the whole assembly directly: the aggregated
			// ConnectedComponents list is only refreshed by the simulation step and is
			// empty on the frame the contraption is built.
			float enginePower = 0f;
			float consumption = 0f;
			int componentParts = 0;
			ComponentPowerCache.Summary powerSummary;
			if (ComponentPowerCache.TryGet(index, out powerSummary))
			{
				enginePower = powerSummary.EnginePower;
				consumption = powerSummary.Consumption;
				componentParts = powerSummary.Parts;
			}
			else
			{
				// Legacy path (rescan every part, per umbrella): only for A/B tests.
				for (int i = 0; i < simulator.Parts.Length; i++)
				{
					Entity candidate = simulator.Parts[i];
					if (!PartGameplayUtil.Alive(candidate) || PartGameplayUtil.ConnectedComponent(candidate) != index)
					{
						continue;
					}
					if (!em.HasComponent<PartExtensionComponent>(candidate))
					{
						continue;
					}
					PartExtensionComponent extension = em.GetComponentData<PartExtensionComponent>(candidate);
					enginePower += extension.Value.EnginePower;
					consumption += extension.Value.PowerConsumption;
				}
				for (int i = 0; i < simulator.Parts.Length; i++)
				{
					if (PartGameplayUtil.Alive(simulator.Parts[i]) && PartGameplayUtil.ConnectedComponent(simulator.Parts[i]) == index)
					{
						componentParts++;
					}
				}
			}
			// Engine parts declare connectionDirection None in the extension map, so the
			// joint graph may leave them in their own component.  BPSS treats the engine
			// as powering everything it is physically attached to, so fall back to a
			// spatial aggregation when the welded component has no engine of its own.
			if (enginePower <= 0f)
			{
				float3 origin = PartGameplayUtil.Position(Part);
				if (ComponentPowerCache.TrySumNearbyPower(origin, 1.8f, out float nearbyPower, out float nearbyConsumption))
				{
					enginePower += nearbyPower;
					consumption += nearbyConsumption;
				}
				else
				{
					for (int i = 0; i < simulator.Parts.Length; i++)
					{
						Entity candidate = simulator.Parts[i];
						if (!PartGameplayUtil.Alive(candidate) || !em.HasComponent<PartExtensionComponent>(candidate))
						{
							continue;
						}
						if (math.distance(PartGameplayUtil.Position(candidate), origin) > 1.8f)
						{
							continue;
						}
						PartExtensionComponent extension = em.GetComponentData<PartExtensionComponent>(candidate);
						enginePower += extension.Value.EnginePower;
						consumption += extension.Value.PowerConsumption;
					}
				}
			}
			m_enginePower = enginePower;
			m_consumption = consumption;
			m_componentParts = componentParts;
			float factor = 0f;
			if (consumption > 1f)
			{
				factor = math.min(enginePower / consumption, 20f);
			}
			else if (enginePower > 0f)
			{
				factor = 1f;
			}
			m_power = (factor > 1f) ? math.pow(factor, 0.75f) : factor;
		}

		public override void Init()
		{
			RefreshPower();
			Enabled = false;
		}

		public override void Trigger()
		{
			RefreshPower();
			if (m_power <= 0f)
			{
				Manager.Log("poweredumbrella: no engine power");
				return;
			}
			Enabled = !Enabled;
			Manager.Log("poweredumbrella: " + (Enabled ? "enabled" : "disabled") + " power=" + m_power.ToString("F2"));
		}

		public override void Tick(float deltaTime)
		{
			if (!Enabled)
			{
				return;
			}
			// The engine-power aggregation is only filled once the simulation has
			// stepped, which happens after Begin(), so keep it fresh here.
			RefreshPower();
			float3 velocity = PartGameplayUtil.LinearVelocity(Part);
			m_ticks++;
			if (velocity.y < -MaxFallSpeed)
			{
				ComponentThrust.Apply(Part, new float3(0f, math.min(-velocity.y - MaxFallSpeed, 8f * deltaTime), 0f));
				return;
			}
			if (velocity.y >= MaxRiseSpeed)
			{
				return;
			}
			// Real force on the assembly: a = F/m, so a heavy cart climbs slower and a
			// light one climbs faster, exactly like BPSS's AddForce(maximumForce).
			float mass = math.max(ComponentThrust.TotalMass(Part), 0.1f);
			float acceleration = math.min(MaxForce * m_power / mass, MaxLiftAcceleration);
			float delta = acceleration * deltaTime;
			float remaining = MaxRiseSpeed - velocity.y;
			ComponentThrust.Apply(Part, new float3(0f, math.min(delta, math.max(0f, remaining)), 0f));
		}

		public override string Describe()
		{
			RefreshPower();
			float3 velocity = PartGameplayUtil.LinearVelocity(Part);
			return "poweredumbrella enabled=" + Enabled + " power=" + m_power.ToString("F2")
				+ " enginePower=" + m_enginePower.ToString("F1") + " consumption=" + m_consumption.ToString("F1")
				+ " parts=" + m_componentParts + " vy=" + velocity.y.ToString("F2") + " ticks=" + m_ticks;
		}
	}

	/// <summary>
	/// BPSS Spring (弹簧) and SpringBoxingGlove (拳套).  Both parts store energy
	/// and release it along their facing direction: the spring shoves everything
	/// in front of it, the boxing glove punches the part it points at.
	/// </summary>
	public sealed class SpringBehavior : PartBehavior
	{
		private const float Radius = 1.8f;

		private const float Strength = 9f;

		private const float PunchRange = 1.6f;

		private float m_cooldown;

		private int m_punches;

		public override void Trigger()
		{
			// Passive springs have a dedicated ECS joint; this legacy adapter is boxing-glove-only.
			if (Info.PartType != PartType.SpringBoxingGlove) return;
			if (m_cooldown > 0f)
			{
				return;
			}
			m_cooldown = 0.35f;
			float3 forward = Up();
			if (Info.PartType == PartType.SpringBoxingGlove)
			{
				Entity target = PartGameplayManager.FindTargetInCone(Part, forward, PunchRange, 0.6f);
				if (target != Entity.Null)
				{
					PartGameplayUtil.AddVelocity(target, forward * Strength);
					PartGameplayUtil.AddVelocity(Part, -forward * (Strength * 0.25f));
					m_punches++;
					Manager.Log("boxingglove: punched " + target.Index);
					return;
				}
			}
			PartGameplayManager.ApplyRadialImpulse(Position() + forward * 0.5f, Radius, Strength, Part, Entity.Null);
			m_punches++;
			Manager.Log("spring: released towards (" + forward.x.ToString("F2") + "," + forward.y.ToString("F2") + ")");
		}

		public override void Tick(float deltaTime)
		{
			if (m_cooldown > 0f)
			{
				m_cooldown -= deltaTime;
			}
		}

		public override string Describe()
		{
			return (Info.PartType == PartType.SpringBoxingGlove ? "boxingglove" : "spring") + " punches=" + m_punches;
		}
	}

	/// <summary>
	/// BPSS Kicker: separator, automatic connector, elastic links and team marker.
	/// Implementation lives in PartBehaviorsKicker.cs.
	/// </summary>
	public sealed partial class KickerBehavior : PartBehavior
	{
	}

	/// <summary>
	/// BPSS TimeBomb: touch immediately fires a directional charge.
	/// </summary>
	public sealed class TimeBombBehavior : PartBehavior
	{
		private bool m_exploded;

		public override void Trigger()
		{
			if (m_exploded)
			{
				return;
			}
			m_exploded = true;
			Enabled = false;
			float3 center = PartVariantPhysics.Position(Part);
			PartGameplayUtil.TryGetGrid(Part, out _, out _, out int rotation, out _);
			float3 direction = math.rotate(PartGameplayUtil.GridRotation(rotation, true), new float3(0,-1,0));
			foreach (Entity target in PartGameplayUtil.Simulator.Parts)
			{
				if (target == Part || !PartGameplayUtil.Alive(target)) continue;
				float3 delta = PartVariantPhysics.Position(target) - center; delta.z = 0;
				float distance = math.length(delta), mass = PartVariantPhysics.Mass(target);
				if (distance < 1E-5f || distance > 48 || mass <= 0 || math.dot(delta / distance, direction) < .97f) continue;
				float d = math.max(distance, 1);
				float3 impulse;
				if (d < 5)
				{
					float strength = 56 * 25f;
					strength *= mass < 5.5f ? mass / d : mass < 25 ? (5.5f + .1f * (mass - 5.5f)) / d : 1 / d;
					impulse = delta * strength;
				}
				else
				{
					float strength = 270 * 25f / math.pow(d, 1.5f);
					strength *= mass < .1f ? mass : mass < .4f ? mass / .4f : 1;
					impulse = direction * strength;
				}
				TNTImpulse.Apply(target, impulse);
			}
			Manager.Retire(Part);
			Manager.Log("timebomb: directional explosion");
		}

		public override string Describe()
		{
			return "timebomb exploded=" + m_exploded;
		}
	}

	/// <summary>
	/// BPSS Bellows (风箱): a puffer that blasts a short burst of air in its
	/// facing direction.  The original uses a 0.5 s boost window with a
	/// 1-(1-t/0.5)^2 ramp, then a 0.3 s wait and a 0.3 s re-inflate before it can
	/// fire again; the visual squeezes to a 0.3 scale while deflated.
	/// </summary>
	public sealed class BellowsBehavior : PartBehavior
	{
		public override void Init()
		{
			Enabled = Em.HasComponent<Bellows>(Part) && Em.GetComponentData<Bellows>(Part).Enabled;
		}
		public override void Trigger()
		{
			if (!Em.HasComponent<Bellows>(Part)) return;
			Bellows state = Em.GetComponentData<Bellows>(Part);
			state.TriggerRequest = true;
			Em.SetComponentData(Part, state);
		}
		public override void Tick(float deltaTime)
		{
			// Compatibility/UI observation only; time, impulse and scale belong to BellowsSystem.
			Enabled = Em.HasComponent<Bellows>(Part) && Em.GetComponentData<Bellows>(Part).Enabled;
		}
		public override string Describe()
		{
			if (!Em.HasComponent<Bellows>(Part)) return "bellows (component missing)";
			Bellows state = Em.GetComponentData<Bellows>(Part);
			return "bellows enabled=" + state.Enabled + " cycles=" + state.Cycles
				+ " elapsed=" + state.Elapsed.ToString("F2") + " scale=" + state.Compression.ToString("F2")
				+ " impulse=" + state.DeliveredImpulse.ToString("F3");
		}
	}

	/// <summary>
	/// BPSS Contraption.GetEnginePowerFactor for the dynamic power system: sum the
	/// engine power and consumption of the welded assembly (with the same spatial
	/// fallback the powered umbrella needs, because engine parts declare
	/// connectionDirection None), then reduce the ratio to the force multiplier.
	/// </summary>
	internal static class PowerFactor
	{
		public static float Compute(Entity part, out float enginePower, out float consumption, out int componentParts)
		{
			enginePower = 0f;
			consumption = 0f;
			componentParts = 0;
			PartManager manager = PartManager.Instance;
			if (manager == null || manager.PartSimulator == null)
			{
				return 0f;
			}
			PartSimulatorUnmanaged simulator = manager.PartSimulator.Unmanaged;
			int index = PartGameplayUtil.ConnectedComponent(part);
			EntityManager em = PartGameplayUtil.Em;
			if (ComponentPowerCache.TryGet(index, out ComponentPowerCache.Summary cached))
			{
				enginePower = cached.EnginePower;
				consumption = cached.Consumption;
				componentParts = cached.Parts;
			}
			else
			{
				for (int i = 0; i < simulator.Parts.Length; i++)
				{
					Entity candidate = simulator.Parts[i];
					if (!PartGameplayUtil.Alive(candidate) || PartGameplayUtil.ConnectedComponent(candidate) != index)
					{
						continue;
					}
					componentParts++;
					if (!em.HasComponent<PartExtensionComponent>(candidate))
					{
						continue;
					}
					PartExtensionComponent extension = em.GetComponentData<PartExtensionComponent>(candidate);
					enginePower += extension.Value.EnginePower;
					consumption += extension.Value.PowerConsumption;
				}
			}
			if (enginePower <= 0f)
			{
				float3 origin = PartGameplayUtil.Position(part);
				if (ComponentPowerCache.TrySumNearbyPower(origin, 1.8f, out float nearbyPower, out float nearbyConsumption))
				{
					enginePower += nearbyPower;
					consumption += nearbyConsumption;
				}
				else
				{
					for (int j = 0; j < simulator.Parts.Length; j++)
					{
						Entity candidate = simulator.Parts[j];
						if (!PartGameplayUtil.Alive(candidate) || !em.HasComponent<PartExtensionComponent>(candidate))
						{
							continue;
						}
						if (math.distance(PartGameplayUtil.Position(candidate), origin) > 1.8f)
						{
							continue;
						}
						PartExtensionComponent extension = em.GetComponentData<PartExtensionComponent>(candidate);
						enginePower += extension.Value.EnginePower;
						consumption += extension.Value.PowerConsumption;
					}
				}
			}
			float factor = 0f;
			if (consumption > 1f)
			{
				factor = math.min(enginePower / consumption, 20f);
			}
			else if (enginePower > 0f)
			{
				factor = 1f;
			}
			return (factor > 1f) ? math.pow(factor, 0.585f) : math.pow(factor, 0.75f);
		}
	}

	/// <summary>A jet's controls and the force produced by the current fuel step.</summary>
	public sealed class JetEngineBehavior : PartBehavior
	{
		private const float IdleRate = 0.1f;
		private const float FuelPerThousandForce = 0.2f;
		private readonly List<(Entity Part, float Along, float Side)> m_exhaustTargets = new List<(Entity, float, float)>();

		public float RequestedForce { get; private set; }
		public float AngleDegrees { get; private set; }
		public float RealForce { get; private set; }
		public bool CanStart => FuelSystem.Instance?.HasTank(Part) == true;
		public float3 ThrustDirection => math.rotate(quaternion.RotateZ(-math.radians(AngleDegrees)), Forward());

		public override void Init()
		{
			PartJetSettings settings = PartJetSettings.Read(Em, Part, Info);
			RequestedForce = settings.RequestedForce;
			AngleDegrees = settings.AngleDegrees;
			if (!Em.HasComponent<FuelConsumer>(Part)) Em.AddComponentData(Part, default(FuelConsumer));
			FuelSystem.MarkDirty();
		}

		public override void Trigger()
		{
			if (!Enabled && !CanStart) return;
			Enabled = !Enabled;
			if (!Enabled)
			{
				RealForce = 0f;
				Em.SetComponentData(Part, default(FuelConsumer));
			}
		}

		internal void SetSlider(int button, float value)
		{
			if (button != 2 && (button != 3 || Info.PartIndex != 1)) return;
			PartJetSettings settings = PartJetSettings.Clamp(Info,
				button == 2 ? value : RequestedForce, button == 3 ? value : AngleDegrees);
			RequestedForce = settings.RequestedForce;
			AngleDegrees = settings.AngleDegrees;
		}

		internal void RequestFuel(float deltaTime)
		{
			Em.SetComponentData(Part, Enabled ? new FuelConsumer
			{
				Requesting = 1,
				Required = (math.abs(RequestedForce) / 1000f * FuelPerThousandForce + IdleRate) * deltaTime
			} : default);
		}

		internal void ConsumeFuel(float deltaTime)
		{
			if (!Enabled) return;
			FuelConsumer consumer = Em.GetComponentData<FuelConsumer>(Part);
			float idle = IdleRate * deltaTime;
			float usable = consumer.Supplied - idle;
			if (usable < 0f || (usable == 0f && RequestedForce != 0f))
			{
				Enabled = false;
				RealForce = 0f;
				consumer.Requesting = 0;
				consumer.Required = 0f;
				Em.SetComponentData(Part, consumer);
				return;
			}
			if (RequestedForce == 0f)
			{
				RealForce = 0f;
				return;
			}
			float ratio = math.saturate(usable / (consumer.Required - idle));
			RealForce = RequestedForce * ratio * math.cos(math.radians(AngleDegrees));
			if (RealForce < 0f) RealForce *= 0.5f;
			TNTImpulse.Apply(Part, ThrustDirection * (RealForce * deltaTime));
		}

		internal void ApplyExhaustHeat(float deltaTime)
		{
			if (math.abs(RealForce) <= 750f) return;
			float force = math.abs(RealForce) / 1000f;
			float strength = math.min((5f / 6f) * (force - 0.75f), 0.25f * (force + 1f));
			float length = 8f * force;
			float width = 3.5f * strength;
			float nozzle = RealForce > 0f ? 1.5f : 0.5f;
			float3 thrust = ThrustDirection;
			float2 direction = thrust.xy * (RealForce > 0f ? -1f : 1f);
			float2 origin = Position().xy;
			m_exhaustTargets.Clear();
			foreach (Entity target in PartGameplayUtil.Simulator.Parts)
			{
				if (target == Part || !Em.Exists(target) || !Em.HasComponent<PhysicsMass>(target)) continue;
				float2 offset = PartGameplayUtil.Position(target).xy - origin;
				float along = math.dot(offset, direction) - nozzle;
				float side = math.abs(direction.x * offset.y - direction.y * offset.x);
				if (along > side && along / length + side / width < 1f)
					m_exhaustTargets.Add((target, along, side));
			}
			m_exhaustTargets.Sort((a, b) => a.Along.CompareTo(b.Along));
			// Nearer bodies attenuate the plume in 0.1-unit lateral bins.
			System.Span<float> plume = stackalloc float[71];
			int bins = 1 + (int)math.round(20f * width);
			plume.Slice(0, bins).Fill(1f);
			foreach (var hit in m_exhaustTargets)
			{
				PartTypeInfo type = PartGameplayUtil.TypeInfo(hit.Part);
				float resistance = 0.3f;
				if (type.PartType == PartType.JetEngine && type.PartIndex != 4) resistance = 0.7f;
				else if (Em.HasComponent<PartExtensionComponent>(hit.Part))
				{
					float connection = Em.GetComponentData<PartExtensionComponent>(hit.Part).Value.ConnectionStrength;
					resistance = connection >= 2400f ? 1f : connection >= 1200f ? 0.6f : connection >= 800f ? 0.4f : 0.3f;
				}
				float remaining = 1f - hit.Along / length - hit.Side / width;
				int bin = math.clamp((int)math.round((hit.Side + width) * 10f), 0, bins - 1);
				float exposure = 0.05f * strength * remaining * math.max(plume[bin], 0.1f) / resistance;
				if (exposure > 0.025f)
				{
					float burn = exposure - 0.025f;
					if (UnityEngine.Random.value < math.max(0f, exposure - 0.05f) * 0.1f
						&& Manager.Find(hit.Part) is FuelBoxBehavior tank) tank.Explode();
					TNTDamage.BurnJoints(hit.Part, burn);
					TNTImpulse.Apply(hit.Part, -thrust * (1000f * burn * deltaTime));
				}
				if (!Em.HasComponent<BpleLightBodyBounds>(hit.Part)) continue;
				float radius = Em.GetComponentData<BpleLightBodyBounds>(hit.Part).Bounds.R;
				if (radius <= 0f) continue;
				for (int i = 0; i < bins; i++)
				{
					float distance = math.abs(i * 0.1f - width - hit.Side);
					if (distance < radius) plume[i] *= 1f - 0.5f * resistance * (1f - distance / radius);
				}
			}
		}

		public override string Describe()
		{
			FuelConsumer fuel = Em.HasComponent<FuelConsumer>(Part) ? Em.GetComponentData<FuelConsumer>(Part) : default;
			return $"jetengine enabled={Enabled} force={RealForce:F1}/{RequestedForce:F1} angle={AngleDegrees:F1}"
				+ $" required={fuel.Required:F4} supplied={fuel.Supplied:F4} requesting={fuel.Requesting != 0}";
		}
	}

	/// <summary>
	/// BPSS wings and tails: distinct lift curves with actual body rotation,
	/// mirrored orientation and relative airflow. See PartBehaviorsAero.cs.
	/// </summary>
	public sealed partial class WingBehavior : PartBehavior
	{
	}
}
