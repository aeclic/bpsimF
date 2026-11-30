using System.Collections.Generic;
using Bpsim.Parts.Simulation;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Physics;
using Unity.Transforms;

namespace Bpsim.Parts
{
	internal static class PartGroundPlacement
	{
		internal const float ContactTolerance = 0.003f;
		private const float CastLift = 0.02f;

		// One vertical offset for the entire vehicle. The highest contact among its
		// parts stops the drop, including contacts away from the vehicle's centre.
		internal static bool TryGetOffset(PartScene scene, IReadOnlyList<BlobAssetReference<Collider>> terrain, out float offset)
		{
			ref PartSceneUnmanaged build = ref scene.Unmanaged;
			build.Update();
			EntityManager manager = build.EntityManager;
			offset = float.NegativeInfinity;
			foreach (Entity part in build.Parts)
			{
				if (!manager.HasComponent<PhysicsCollider>(part))
				{
					continue;
				}
				var collider = manager.GetComponentData<PhysicsCollider>(part).Value;
				if (!collider.IsCreated)
				{
					continue;
				}

				var aspect = manager.GetAspect<PartAspect>(part);
				var pose = manager.GetComponentData<LocalTransform>(part);
				pose.Position = BasePart.MoveTo(in aspect);
				pose.Rotation = BasePart.RotateTo(ref aspect);
				PartFreeTransform free = build.GetPartFreeTransform(part);
				int layer = manager.HasComponent<PartBuildLayer>(part)
					? manager.GetComponentData<PartBuildLayer>(part).Value : PartBuildLayer.MinLayer;
				pose = PartFreeTransform.Compose(pose, in free, layer, out _);
				float2 scale = free.Scale * pose.Scale;
				var scaled = math.any(math.abs(scale - 1f) >= 1e-4f)
					? PartPhysics.CreateScaledPart(manager, part, collider, scale) : default;
				try
				{
					offset = math.max(offset, GetPartOffset(scaled.IsCreated ? scaled : collider,
						pose, scene.State.UseFlatGround, terrain));
				}
				finally
				{
					if (scaled.IsCreated)
					{
						scaled.Dispose();
					}
				}
			}
			return math.isfinite(offset);
		}

		private static float GetPartOffset(BlobAssetReference<Collider> collider, LocalTransform pose, bool flatGround,
			IReadOnlyList<BlobAssetReference<Collider>> terrain)
		{
			Aabb bounds = collider.Value.CalculateAabb(new RigidTransform(pose.Rotation, pose.Position));
			float offset = float.NegativeInfinity;
			if (flatGround && bounds.Max.x >= -SandboxMap.GroundWidth * 0.5f
				&& bounds.Min.x <= SandboxMap.GroundWidth * 0.5f)
			{
				offset = SandboxMap.GroundTop - bounds.Min.y;
			}
			if (terrain == null)
			{
				return offset;
			}
			foreach (var surface in terrain)
			{
				if (!surface.IsCreated)
				{
					continue;
				}
				Aabb surfaceBounds = surface.Value.CalculateAabb();
				float distance = bounds.Min.y - surfaceBounds.Min.y + CastLift + ContactTolerance;
				if (distance <= ContactTolerance || bounds.Min.x > surfaceBounds.Max.x || bounds.Max.x < surfaceBounds.Min.x)
				{
					continue;
				}
				float3 start = pose.Position + new float3(0f, CastLift, 0f);
				var input = new ColliderCastInput(collider, start, start - new float3(0f, distance, 0f), pose.Rotation);
				var hit = new GroundHitCollector { MaxFraction = 1f };
				if (surface.Value.CastCollider(input, ref hit))
				{
					offset = math.max(offset, CastLift - distance * hit.MaxFraction);
				}
			}
			return offset;
		}

		private struct GroundHitCollector : ICollector<ColliderCastHit>
		{
			public float MaxFraction { get; set; }
			public int NumHits { get; private set; }
			public bool EarlyOutOnFirstHit => false;

			public bool AddHit(ColliderCastHit hit)
			{
				if (hit.SurfaceNormal.y <= 0.01f)
				{
					return false;
				}
				MaxFraction = hit.Fraction;
				NumHits = 1;
				return true;
			}
		}
	}
}
