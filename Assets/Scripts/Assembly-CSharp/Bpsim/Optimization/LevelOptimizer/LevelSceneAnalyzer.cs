using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Bpsim.Optimization.LevelOptimizer
{
	public sealed class MaterialGroupStat
	{
		public Material Material;
		public string MaterialName;
		public string ShaderName;
		public int RendererCount;
		public int VertexCount;
		public int TriangleCount;
		public bool InstancingEnabled;
	}

	public sealed class RepeatedMeshStat
	{
		public Mesh Mesh;
		public Material Material;
		public string MeshName;
		public string MaterialName;
		public int InstanceCount;
		public int VerticesPerInstance;
	}

	/// <summary>
	/// Profile-guided scene/level statistics report (draw calls, SetPass calls, vertex memory,
	/// material fragmentation, instancing candidates and concrete recommendations).
	/// </summary>
	public sealed class LevelAnalysisReport
	{
		public string TargetName;
		public int TotalGameObjects;
		public int ActiveMeshRenderers;
		public int ActiveSkinnedMeshRenderers;
		public int ActiveSpriteRenderers;
		public int IndirectBatchRenderers;
		public int IndirectTotalInstances;
		public int UniqueMaterialCount;
		public int UniqueMeshCount;
		public int EstimatedDrawCalls;
		public int EstimatedSetPassCalls;
		public long TotalVertices;
		public long TotalTriangles;
		public long EstimatedMeshMemoryBytes;
		public int NonInstancedMaterialCount;
		public int ColorOnlyMergeableMaterials;
		public int AtlasableTextureCount;
		public int EstimatedDrawCallsAfterOptimize;
		public LevelOptimizerPreset RecommendedPreset = LevelOptimizerPreset.HighDensity2D;

		public readonly List<MaterialGroupStat> MaterialGroups = new List<MaterialGroupStat>();
		public readonly List<RepeatedMeshStat> RepeatedMeshes = new List<RepeatedMeshStat>();
		public readonly List<string> Findings = new List<string>();

		public string ToSummaryString()
		{
			float memMb = EstimatedMeshMemoryBytes / (1024f * 1024f);
			return $"[LevelAnalyzer] '{TargetName}' GOs={TotalGameObjects} MeshRenderers={ActiveMeshRenderers} "
				+ $"IndirectBatches={IndirectBatchRenderers}({IndirectTotalInstances} inst) "
				+ $"DrawCalls~={EstimatedDrawCalls} SetPass~={EstimatedSetPassCalls} "
				+ $"Mats={UniqueMaterialCount} Verts={TotalVertices} Tris={TotalTriangles} MeshMem~={memMb:F2}MB";
		}
	}

	/// <summary>
	/// Scans a GameObject hierarchy or active Unity Scene to identify draw-call, SetPass,
	/// vertex-attribute, texture-atlas and GPU-instancing bottlenecks.
	/// </summary>
	public static class LevelSceneAnalyzer
	{
		public static LevelAnalysisReport AnalyzeActiveScene(bool includeInactive = false)
		{
			Scene scene = SceneManager.GetActiveScene();
			GameObject[] roots = scene.IsValid() ? scene.GetRootGameObjects() : Array.Empty<GameObject>();
			return AnalyzeRoots(scene.IsValid() ? scene.name : "<none>", roots, includeInactive);
		}

		public static LevelAnalysisReport Analyze(GameObject root, bool includeInactive = false)
		{
			if (root == null)
			{
				return new LevelAnalysisReport { TargetName = "<null>" };
			}
			return AnalyzeRoots(root.name, new[] { root }, includeInactive);
		}

		public static LevelAnalysisReport AnalyzeRoots(string targetName, IList<GameObject> roots, bool includeInactive = false)
		{
			var report = new LevelAnalysisReport { TargetName = targetName };
			if (roots == null || roots.Count == 0)
			{
				return report;
			}

			var uniqueMeshes = new HashSet<Mesh>();
			var materialMap = new Dictionary<Material, MaterialGroupStat>();
			var repeatedMap = new Dictionary<(Mesh, Material), RepeatedMeshStat>();
			var colorMergeGroups = new Dictionary<(Shader, Texture, int), HashSet<Material>>();
			var atlasCandidates = new HashSet<Texture2D>();

			for (int r = 0; r < roots.Count; r++)
			{
				GameObject root = roots[r];
				if (root == null) continue;
				if (!includeInactive && !root.activeInHierarchy) continue;

				Transform[] transforms = root.GetComponentsInChildren<Transform>(includeInactive);
				report.TotalGameObjects += transforms.Length;

				MeshRenderer[] meshRenderers = root.GetComponentsInChildren<MeshRenderer>(includeInactive);
				for (int i = 0; i < meshRenderers.Length; i++)
				{
					MeshRenderer mr = meshRenderers[i];
					if (mr == null || (!includeInactive && (!mr.enabled || !mr.gameObject.activeInHierarchy))) continue;
					MeshFilter mf = mr.GetComponent<MeshFilter>();
					Mesh mesh = mf != null ? mf.sharedMesh : null;
					if (mesh == null || mesh.vertexCount == 0) continue;

					report.ActiveMeshRenderers++;
					int verts = mesh.vertexCount;
					int subMeshes = Mathf.Max(1, mesh.subMeshCount);
					int tris = CountTriangles(mesh);

					report.TotalVertices += verts;
					report.TotalTriangles += tris;
					report.EstimatedDrawCalls += subMeshes;

					if (uniqueMeshes.Add(mesh))
					{
						report.EstimatedMeshMemoryBytes += EstimateMeshBytes(mesh);
					}

					Material[] mats = mr.sharedMaterials;
					for (int s = 0; s < subMeshes; s++)
					{
						Material mat = (mats != null && s < mats.Length) ? mats[s] : null;
						if (mat == null) continue;
						if (!materialMap.TryGetValue(mat, out MaterialGroupStat stat))
						{
							stat = new MaterialGroupStat
							{
								Material = mat,
								MaterialName = mat.name,
								ShaderName = mat.shader != null ? mat.shader.name : "<missing>",
								InstancingEnabled = mat.enableInstancing
							};
							materialMap[mat] = stat;
						}
						stat.RendererCount++;
						stat.VertexCount += verts / subMeshes;
						stat.TriangleCount += tris / subMeshes;

						if (subMeshes == 1)
						{
							var pairKey = (mesh, mat);
							if (!repeatedMap.TryGetValue(pairKey, out RepeatedMeshStat rep))
							{
								rep = new RepeatedMeshStat
								{
									Mesh = mesh,
									Material = mat,
									MeshName = mesh.name,
									MaterialName = mat.name,
									VerticesPerInstance = verts
								};
								repeatedMap[pairKey] = rep;
							}
							rep.InstanceCount++;
						}

						if (mat.shader != null)
						{
							Texture mainTex = mat.HasProperty("_MainTex") ? mat.GetTexture("_MainTex") : null;
							if (LevelMeshCombiner.SupportsVertexColorMerge(mat.shader.name))
							{
								var mergeKey = (mat.shader, mainTex, mat.renderQueue);
								if (!colorMergeGroups.TryGetValue(mergeKey, out HashSet<Material> set))
								{
									set = new HashSet<Material>();
									colorMergeGroups[mergeKey] = set;
								}
								set.Add(mat);
							}
							if (mainTex is Texture2D tex2d && tex2d.width <= 1024 && tex2d.height <= 1024)
							{
								atlasCandidates.Add(tex2d);
							}
						}
					}
				}

				SkinnedMeshRenderer[] skinned = root.GetComponentsInChildren<SkinnedMeshRenderer>(includeInactive);
				for (int i = 0; i < skinned.Length; i++)
				{
					SkinnedMeshRenderer smr = skinned[i];
					if (smr == null || (!includeInactive && (!smr.enabled || !smr.gameObject.activeInHierarchy))) continue;
					if (smr.sharedMesh == null) continue;
					report.ActiveSkinnedMeshRenderers++;
					report.TotalVertices += smr.sharedMesh.vertexCount;
					report.TotalTriangles += CountTriangles(smr.sharedMesh);
					report.EstimatedDrawCalls += Mathf.Max(1, smr.sharedMesh.subMeshCount);
				}

				SpriteRenderer[] sprites = root.GetComponentsInChildren<SpriteRenderer>(includeInactive);
				for (int i = 0; i < sprites.Length; i++)
				{
					SpriteRenderer sr = sprites[i];
					if (sr == null || (!includeInactive && (!sr.enabled || !sr.gameObject.activeInHierarchy))) continue;
					report.ActiveSpriteRenderers++;
					report.EstimatedDrawCalls++;
				}

				GpuIndirectPropRenderer[] indirect = root.GetComponentsInChildren<GpuIndirectPropRenderer>(includeInactive);
				for (int i = 0; i < indirect.Length; i++)
				{
					GpuIndirectPropRenderer ind = indirect[i];
					if (ind == null || !ind.enabled || !ind.gameObject.activeInHierarchy) continue;
					report.IndirectBatchRenderers++;
					report.IndirectTotalInstances += ind.InstanceCount;
					report.EstimatedDrawCalls += 1;
				}
			}

			report.UniqueMeshCount = uniqueMeshes.Count;
			report.UniqueMaterialCount = materialMap.Count;
			report.EstimatedSetPassCalls = materialMap.Count + report.IndirectBatchRenderers;
			report.AtlasableTextureCount = atlasCandidates.Count;

			foreach (var kv in materialMap)
			{
				if (!kv.Value.InstancingEnabled)
				{
					report.NonInstancedMaterialCount++;
				}
				report.MaterialGroups.Add(kv.Value);
			}
			report.MaterialGroups.Sort((a, b) => b.RendererCount.CompareTo(a.RendererCount));

			foreach (var kv in colorMergeGroups)
			{
				if (kv.Value.Count > 1)
				{
					report.ColorOnlyMergeableMaterials += kv.Value.Count - 1;
				}
			}

			foreach (var kv in repeatedMap)
			{
				if (kv.Value.InstanceCount >= 8)
				{
					report.RepeatedMeshes.Add(kv.Value);
				}
			}
			report.RepeatedMeshes.Sort((a, b) => b.InstanceCount.CompareTo(a.InstanceCount));

			int mergedUniqueMats = Mathf.Max(1, report.UniqueMaterialCount - report.ColorOnlyMergeableMaterials);
			report.EstimatedDrawCallsAfterOptimize = Mathf.Min(
				report.EstimatedDrawCalls,
				mergedUniqueMats * 3 + report.ActiveSkinnedMeshRenderers + report.ActiveSpriteRenderers + report.IndirectBatchRenderers);

			BuildFindings(report);
			return report;
		}

		private static void BuildFindings(LevelAnalysisReport report)
		{
			if (report.ActiveMeshRenderers >= 64)
			{
				report.Findings.Add($"检测到 {report.ActiveMeshRenderers} 个静态 MeshRenderer（估算 Draw Calls ≈ {report.EstimatedDrawCalls}），建议开启空间分块静态合并（预计可压低至 ~{report.EstimatedDrawCallsAfterOptimize}）。");
			}
			if (report.ColorOnlyMergeableMaterials > 0)
			{
				report.Findings.Add($"发现 {report.ColorOnlyMergeableMaterials} 个仅 _Color 不同的同类材质，可通过烘焙顶点色合并为单一材质，直接减少 SetPass Calls。");
			}
			if (report.NonInstancedMaterialCount > 0)
			{
				report.Findings.Add($"有 {report.NonInstancedMaterialCount} 个材质未开启 enableInstancing，开启后可改善动态批处理/实例化效率。");
			}
			if (report.RepeatedMeshes.Count > 0)
			{
				report.Findings.Add($"发现 {report.RepeatedMeshes.Count} 组高重复静态网格（最高单组 {report.RepeatedMeshes[0].InstanceCount} 实例），适合静态分块合并或 GPU Indirect Instancing 视锥剔除渲染。");
			}
			if (report.AtlasableTextureCount >= 4)
			{
				report.Findings.Add($"发现 {report.AtlasableTextureCount} 张中小型独立纹理，非平铺图元可自动合图（Texture Atlas）以进一步压低材质切换开销。");
			}
			if (report.Findings.Count == 0)
			{
				report.Findings.Add("当前目标渲染批次数已处于健康水平，无显著合批瓶颈。");
			}

			if (report.TotalTriangles > 200000 || report.ActiveMeshRenderers > 500)
			{
				report.RecommendedPreset = Application.isMobilePlatform
					? LevelOptimizerPreset.MobileAndroid
					: LevelOptimizerPreset.HighDensity2D;
			}
			else
			{
				report.RecommendedPreset = LevelOptimizerPreset.HighDensity2D;
			}
		}

		private static int CountTriangles(Mesh mesh)
		{
			int tris = 0;
			int sub = mesh.subMeshCount;
			for (int i = 0; i < sub; i++)
			{
				tris += (int)(mesh.GetIndexCount(i) / 3);
			}
			return tris;
		}

		private static long EstimateMeshBytes(Mesh mesh)
		{
			int verts = mesh.vertexCount;
			int stride = 12; // position
			if (mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Normal)) stride += 12;
			if (mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Tangent)) stride += 16;
			if (mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Color)) stride += 4;
			if (mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord0)) stride += 8;
			if (mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord1)) stride += 8;
			long idxBytes = 0;
			int bytesPerIdx = mesh.indexFormat == UnityEngine.Rendering.IndexFormat.UInt32 ? 4 : 2;
			for (int i = 0; i < mesh.subMeshCount; i++)
			{
				idxBytes += mesh.GetIndexCount(i) * bytesPerIdx;
			}
			return (long)verts * stride + idxBytes;
		}
	}
}
