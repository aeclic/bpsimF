using System.Collections.Generic;
using Bpsim.Parts.Gameplay;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Rendering;
using Unity.Transforms;

namespace Bpsim.Parts.Simulation
{
	[UpdateInGroup(typeof(PresentationSystemGroup))]
	[UpdateAfter(typeof(UpdatePresentationSystemGroup))]
	[UpdateBefore(typeof(SceneRenderSystem))]
	internal partial class JetExhaustVisualSystem : SystemBase
	{
		private struct Flame
		{
			public LocalTransform Initial;
			public float Length;
			public float LengthVelocity;
			public float Angle;
			public float AngleVelocity;
		}

		private EntityQuery m_visuals;
		private readonly Dictionary<Entity, Flame> m_flames = new Dictionary<Entity, Flame>();
		private readonly List<Entity> m_removed = new List<Entity>();

		protected override void OnCreate()
		{
			m_visuals = GetEntityQuery(new EntityQueryDesc
			{
				All = new[] { ComponentType.ReadOnly<JetExhaustVisual>(), ComponentType.ReadOnly<Parent>() },
				None = new[] { ComponentType.ReadOnly<Prefab>() }
			});
		}

		protected override void OnUpdate()
		{
			if (m_visuals.IsEmptyIgnoreFilter && m_flames.Count == 0) return;
			bool simulating = PartManager.Instance?.IsSimulating == true;
			float dt = math.min(UnityEngine.Time.deltaTime, 0.04f);
			using NativeArray<Entity> visuals = m_visuals.ToEntityArray(Allocator.Temp);
			foreach (Entity visual in visuals)
			{
				if (!EntityManager.HasComponent<LocalTransform>(visual)) continue;
				if (!m_flames.TryGetValue(visual, out Flame flame))
					flame.Initial = EntityManager.GetComponentData<LocalTransform>(visual);
				Entity root = EntityManager.GetComponentData<Parent>(visual).Value;
				bool hidden = EntityManager.HasComponent<DisableRendering>(visual);
				if (!simulating || PartGameplayManager.Instance?.Find(root) is not JetEngineBehavior jet
					|| !jet.Enabled || jet.RealForce == 0f)
				{
					if (!hidden) EntityManager.AddComponent<DisableRendering>(visual);
					flame.Length = flame.LengthVelocity = flame.Angle = flame.AngleVelocity = 0f;
				}
				else
				{
					float targetLength = jet.RealForce / 100f;
					float targetAngle = -math.radians(jet.AngleDegrees);
					flame.LengthVelocity += (-16f * flame.LengthVelocity + 32f * (targetLength - flame.Length)) * dt;
					flame.AngleVelocity += (-16f * flame.AngleVelocity + 32f * (targetAngle - flame.Angle)) * dt;
					flame.Length += flame.LengthVelocity * dt;
					flame.Angle += flame.AngleVelocity * dt;
					float flicker = 1f + 0.1f * math.sin(57f * UnityEngine.Time.time + visual.Index);
					float length = flame.Length * flicker / 20f;
					float width = 1.25f * math.min(0.5f * (math.abs(length) + 1f), 2f * math.abs(length));
					LocalTransform pose = flame.Initial;
					quaternion rotation = quaternion.RotateZ(flame.Angle);
					pose.Position += new float3(8.5f, 0f, 0f) - math.rotate(rotation, new float3(8.5f * length, 0f, 0f));
					pose.Rotation = math.mul(pose.Rotation, rotation);
					EntityManager.SetComponentData(visual, pose);
					PostTransformScale scale = new PostTransformScale { Value = float3x3.Scale(length, width, 1f) };
					if (EntityManager.HasComponent<PostTransformScale>(visual)) EntityManager.SetComponentData(visual, scale);
					else EntityManager.AddComponentData(visual, scale);
					// Presentation runs after the transform systems, so update the sprite matrix for this frame.
					if (EntityManager.HasComponent<LocalToWorld>(root) && EntityManager.HasComponent<LocalToWorld>(visual))
					{
						float4x4 local = float4x4.TRS(pose.Position, pose.Rotation, pose.Scale * new float3(length, width, 1f));
						EntityManager.SetComponentData(visual, new LocalToWorld
						{
							Value = math.mul(EntityManager.GetComponentData<LocalToWorld>(root).Value, local)
						});
					}
					if (hidden) EntityManager.RemoveComponent<DisableRendering>(visual);
				}
				m_flames[visual] = flame;
			}
			foreach (Entity visual in m_flames.Keys)
				if (!EntityManager.Exists(visual)) m_removed.Add(visual);
			foreach (Entity visual in m_removed) m_flames.Remove(visual);
			m_removed.Clear();
		}
	}
}
