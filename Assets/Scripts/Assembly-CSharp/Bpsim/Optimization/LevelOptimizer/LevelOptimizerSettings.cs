using System;
using UnityEngine;

namespace Bpsim.Optimization.LevelOptimizer
{
	public enum LevelOptimizerPreset
	{
		MobileAndroid = 0,
		BalancedPC = 1,
		HighDensity2D = 2,
		Custom = 3
	}

	/// <summary>
	/// Configuration for the Bpsim Level Optimizer pipeline (inspired by Super Level Optimizer 2).
	/// Works both in Editor (bake/preview) and at Runtime (dynamically imported BPLE/RC2 levels).
	/// </summary>
	[Serializable]
	public sealed class LevelOptimizerSettings
	{
		public LevelOptimizerPreset Preset = LevelOptimizerPreset.HighDensity2D;

		/// <summary>Split combined meshes into a 2D spatial grid so frustum culling stays effective.</summary>
		public bool EnableSpatialChunking = true;

		/// <summary>World-space chunk width/height when spatial chunking is enabled.</summary>
		public float ChunkSize = 64f;

		/// <summary>Combine static MeshRenderers sharing compatible material, sorting order and chunk.</summary>
		public bool CombineStaticMeshes = true;

		/// <summary>Keep per-mesh vertex counts under 65535 so Unity uses compact 16-bit index buffers.</summary>
		public int MaxVerticesPerMesh = 60000;

		/// <summary>
		/// Merge materials that share the same shader + texture and differ only by _Color by baking
		/// the tint (including MaterialPropertyBlock _Color) into vertex Color32.
		/// </summary>
		public bool MergeColorOnlyMaterials = true;

		/// <summary>
		/// Pack non-tiling (UV in [0,1]) textures from compatible unlit materials into shared atlases
		/// to collapse multiple SetPass/Draw calls into one.
		/// </summary>
		public bool EnableTextureAtlasing = true;

		public int MaxAtlasSize = 2048;

		public int AtlasPadding = 2;

		/// <summary>
		/// Drop unused normals/tangents/extra UVs on unlit shaders and pack vertex color as Color32
		/// to cut vertex buffer memory and bandwidth by 40-60%.
		/// </summary>
		public bool StripUnusedVertexAttributes = true;

		/// <summary>Enable GPU Instancing on all eligible materials.</summary>
		public bool EnableGpuInstancing = true;

		/// <summary>
		/// Route repeated identical (Mesh, Material) groups with at least <see cref="MinIndirectInstances"/>
		/// instances to GPU Compute Frustum Culling + DrawMeshInstancedIndirect.
		/// </summary>
		public bool EnableGpuIndirectBatching = false;

		public int MinIndirectInstances = 16;

		public float IndirectMaxDrawDistance = 0f;

		/// <summary>
		/// Non-destructive mode: disable original MeshRenderers instead of destroying GameObjects,
		/// preserving colliders/scripts/transforms and enabling one-click rollback.
		/// </summary>
		public bool PreserveOriginals = true;

		/// <summary>Release CPU-side mesh memory after GPU upload (recommended at runtime).</summary>
		public bool MarkMeshesNoLongerReadable = true;

		public bool IncludeInactive = false;

		public static LevelOptimizerSettings CreatePreset(LevelOptimizerPreset preset)
		{
			switch (preset)
			{
				case LevelOptimizerPreset.MobileAndroid:
					return new LevelOptimizerSettings
					{
						Preset = LevelOptimizerPreset.MobileAndroid,
						EnableSpatialChunking = true,
						ChunkSize = 48f,
						CombineStaticMeshes = true,
						MaxVerticesPerMesh = 48000,
						MergeColorOnlyMaterials = true,
						EnableTextureAtlasing = true,
						MaxAtlasSize = 2048,
						AtlasPadding = 2,
						StripUnusedVertexAttributes = true,
						EnableGpuInstancing = true,
						EnableGpuIndirectBatching = false,
						MinIndirectInstances = 24,
						PreserveOriginals = true,
						MarkMeshesNoLongerReadable = true
					};
				case LevelOptimizerPreset.BalancedPC:
					return new LevelOptimizerSettings
					{
						Preset = LevelOptimizerPreset.BalancedPC,
						EnableSpatialChunking = true,
						ChunkSize = 96f,
						CombineStaticMeshes = true,
						MaxVerticesPerMesh = 60000,
						MergeColorOnlyMaterials = true,
						EnableTextureAtlasing = true,
						MaxAtlasSize = 4096,
						AtlasPadding = 2,
						StripUnusedVertexAttributes = true,
						EnableGpuInstancing = true,
						EnableGpuIndirectBatching = true,
						MinIndirectInstances = 20,
						PreserveOriginals = true,
						MarkMeshesNoLongerReadable = true
					};
				case LevelOptimizerPreset.HighDensity2D:
				default:
					return new LevelOptimizerSettings
					{
						Preset = LevelOptimizerPreset.HighDensity2D,
						EnableSpatialChunking = true,
						ChunkSize = 128f,
						CombineStaticMeshes = true,
						MaxVerticesPerMesh = 60000,
						MergeColorOnlyMaterials = true,
						EnableTextureAtlasing = true,
						MaxAtlasSize = 2048,
						AtlasPadding = 2,
						StripUnusedVertexAttributes = true,
						EnableGpuInstancing = true,
						EnableGpuIndirectBatching = false,
						MinIndirectInstances = 16,
						PreserveOriginals = true,
						MarkMeshesNoLongerReadable = true
					};
			}
		}

		public LevelOptimizerSettings Clone()
		{
			return (LevelOptimizerSettings)MemberwiseClone();
		}
	}
}
