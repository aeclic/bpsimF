using System.Collections.Generic;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Physics;
using Unity.Transforms;

namespace Bpsim.Parts.Gameplay
{
	internal sealed partial class BpleLightRuntime
	{
		private readonly HashSet<Entity> m_autoFrames = new HashSet<Entity>();
		private readonly Dictionary<Entity, CollisionFilter> m_autoFilters = new Dictionary<Entity, CollisionFilter>();
		private readonly List<(Source, VoidLightBehavior)> m_controlLights = new List<(Source, VoidLightBehavior)>();
		private readonly List<(Source, VoidLightBehavior, float2)> m_detectedControlLights = new List<(Source, VoidLightBehavior, float2)>();
		private readonly HashSet<Entity> m_hiddenControlFrames = new HashSet<Entity>();
		private readonly List<Entity> m_removedControlFrames = new List<Entity>();

		private void UpdateControlLights(float dt, bool refreshBodies = false)
		{
			m_controlLights.Clear();
			foreach (Source source in m_sources.Values)
				if (source.Info.PartType == PartType.PointLight && source.Info.PartIndex == 6
					&& PartGameplayManager.Instance.Find(source.Part) is VoidLightBehavior behavior) m_controlLights.Add((source, behavior));
			if (m_controlLights.Count == 0 && m_autoFrames.Count == 0) return;
			if (refreshBodies)
			{
				bool needsBodies = false;
				for (int i = 0; i < m_controlLights.Count; i++)
					if (m_controlLights[i].Item2.Enabled && m_controlLights[i].Item1.EnclosedInto != Entity.Null) { needsBodies = true; break; }
				if (needsBodies) CaptureBodies();
			}
			m_detectedControlLights.Clear();
			EntityManager em = Em;
			for (int i = 0; i < m_controlLights.Count; i++)
			{
				Source source = m_controlLights[i].Item1;
				VoidLightBehavior behavior = m_controlLights[i].Item2;
				if (!behavior.Enabled || source.EnclosedInto == Entity.Null)
				{ behavior.SetDetected(false, true, dt); continue; }
				bool detected = behavior.Full, collided = false;
				float2 origin = em.GetComponentData<LocalTransform>(source.Part).Position.xy;
				float2 down = -source.Direction;
				foreach (Body body in m_bodies.Values)
				{
					if (!em.Exists(body.Entity)) continue;
					float2 delta = em.GetComponentData<LocalTransform>(body.Entity).Position.xy - origin;
					float x = math.dot(down, delta), y = down.y * delta.x - down.x * delta.y;
					bool inDetect = !behavior.Full && x >= -2 && x < 6.5f && y >= -2.5f && y < 2.5f;
					bool inCollision = x >= -2.5f && x < 2.5f && y >= -2.5f && y < 2.5f;
					if (!inDetect && !inCollision) continue;
					int component = PartGameplayUtil.ConnectedComponent(body.Entity);
					bool isPart = em.HasComponent<PartTypeValue>(body.Entity);
					detected |= inDetect && (!isPart || component != source.Component);
					collided |= inCollision && isPart && component != source.Component;
					if (detected && collided) break;
				}
				behavior.SetDetected(detected, false, dt);
				behavior.SetCollided(collided);
				if (behavior.Enabled && behavior.Detected)
					m_detectedControlLights.Add((source, behavior, origin));
			}
			// Fast exit: when no AutoControlLight is enabled & detecting and no frames are currently hidden,
			// skip the O(Parts * ControlLights) frame scan completely.
			if (m_detectedControlLights.Count == 0 && m_autoFrames.Count == 0) return;
			m_hiddenControlFrames.Clear();
			if (m_detectedControlLights.Count > 0)
			{
				var parts = PartGameplayUtil.Simulator.Parts;
				for (int p = 0; p < parts.Length; p++)
				{
					Entity part = parts[p];
					if (!em.Exists(part)) continue;
					PartType type = PartVariants.Resolve(PartGameplayUtil.TypeInfo(part)).PartType;
					if (type != PartType.WoodenFrame && type != PartType.MetalFrame) continue;
					int partComp = PartGameplayUtil.ConnectedComponent(part);
					float2 position = em.GetComponentData<LocalTransform>(part).Position.xy;
					for (int i = 0; i < m_detectedControlLights.Count; i++)
					{
						var entry = m_detectedControlLights[i];
						Source source = entry.Item1;
						if (source.Component != partComp) continue;
						float2 delta = position - entry.Item3;
						float2 down = -source.Direction;
						float x = math.dot(down, delta), y = down.y * delta.x - down.x * delta.y;
						if (x >= -2.5f && x < 2.5f && y >= -2.5f && y < 2.5f) { m_hiddenControlFrames.Add(part); break; }
					}
				}
			}
			m_removedControlFrames.Clear();
			foreach (Entity part in m_autoFrames) if (!m_hiddenControlFrames.Contains(part)) m_removedControlFrames.Add(part);
			foreach (Entity part in m_removedControlFrames)
			{
				PartGameplayUtil.SetCollisionEnabled(part, true, m_autoFilters);
				PartGameplayUtil.RestoreAlphaFor(part, VoidLightBehavior.AlphaRestore);
				m_autoFrames.Remove(part);
			}
			foreach (Entity part in m_hiddenControlFrames)
			{
				PartGameplayUtil.SetCollisionEnabled(part, false, m_autoFilters);
				PartGameplayUtil.SetAlpha(part, .25f, VoidLightBehavior.AlphaRestore);
				m_autoFrames.Add(part);
			}
		}

		private void RestoreControlFrames()
		{
			if (PartManager.Instance?.System != null)
				foreach (Entity part in m_autoFrames)
				{
					PartGameplayUtil.SetCollisionEnabled(part, true, m_autoFilters);
					PartGameplayUtil.RestoreAlphaFor(part, VoidLightBehavior.AlphaRestore);
				}
			m_autoFrames.Clear(); m_autoFilters.Clear();
		}
	}
}
