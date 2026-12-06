using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bpsim.Optimization.LevelOptimizer
{
	/// <summary>
	/// Non-destructive handle for one optimization pass. Supports one-click Revert (restoring all
	/// original MeshRenderers and destroying generated meshes/materials/atlases) and clean Dispose.
	/// </summary>
	public sealed class LevelOptimizationHandle : IDisposable
	{
		public string TargetName;
		public DateTime Timestamp;
		public LevelAnalysisReport BeforeReport;
		public LevelAnalysisReport AfterReport;
		public double ElapsedMs;
		public int CombinedChunkCount;
		public int CombinedSourceRendererCount;
		public int AtlasCount;
		public int IndirectBatchCount;
		public int IndirectInstanceCount;
		public bool Reverted { get; private set; }

		internal GameObject ContainerRoot;
		internal readonly List<MeshRenderer> DisabledRenderers = new List<MeshRenderer>();
		internal readonly List<Mesh> CreatedMeshes = new List<Mesh>();
		internal readonly List<Material> CreatedMaterials = new List<Material>();
		internal readonly List<Texture2D> CreatedTextures = new List<Texture2D>();
		internal readonly List<GameObject> CreatedObjects = new List<GameObject>();

		public IReadOnlyList<Mesh> GeneratedMeshes => CreatedMeshes;

		public void Revert()
		{
			if (Reverted) return;
			Reverted = true;

			for (int i = 0; i < DisabledRenderers.Count; i++)
			{
				MeshRenderer mr = DisabledRenderers[i];
				if (mr != null)
				{
					mr.enabled = true;
				}
			}
			DisabledRenderers.Clear();
			DestroyGeneratedAssets();
		}

		public void Dispose()
		{
			DisabledRenderers.Clear();
			DestroyGeneratedAssets();
		}

		private void DestroyGeneratedAssets()
		{
			if (ContainerRoot != null)
			{
				DestroyObject(ContainerRoot);
				ContainerRoot = null;
			}
			for (int i = 0; i < CreatedObjects.Count; i++)
			{
				DestroyObject(CreatedObjects[i]);
			}
			CreatedObjects.Clear();

			for (int i = 0; i < CreatedMeshes.Count; i++)
			{
				DestroyObject(CreatedMeshes[i]);
			}
			CreatedMeshes.Clear();

			for (int i = 0; i < CreatedMaterials.Count; i++)
			{
				DestroyObject(CreatedMaterials[i]);
			}
			CreatedMaterials.Clear();

			for (int i = 0; i < CreatedTextures.Count; i++)
			{
				DestroyObject(CreatedTextures[i]);
			}
			CreatedTextures.Clear();
		}

		private static void DestroyObject(UnityEngine.Object obj)
		{
			if (obj == null) return;
			if (Application.isPlaying) UnityEngine.Object.Destroy(obj);
			else UnityEngine.Object.DestroyImmediate(obj);
		}
	}

	/// <summary>
	/// Core static-level optimization engine (spatial chunk mesh combining, vertex-color material
	/// collapsing, non-tiling texture atlasing, lightweight vertex attribute stripping, GPU instancing
	/// and optional GPU Compute Frustum Culling indirect batching).
	/// </summary>
	public static class LevelMeshCombiner
	{
		private sealed class CandidateEntry
		{
			public MeshRenderer Renderer;
			public MeshFilter Filter;
			public Mesh Mesh;
			public Material OriginalMaterial;
			public Material EffectiveMaterial;
			public Color TintColor;
			public Rect UvRemap;
			public bool HasUvRemap;
			public int SortingLayerID;
			public int SortingOrder;
			public int Layer;
			public Bounds WorldBounds;
			public bool ConsumedByIndirect;
		}

		private struct BucketKey : IEquatable<BucketKey>
		{
			public Material Material;
			public int SortingLayerID;
			public int SortingOrder;
			public int Layer;
			public int ChunkX;
			public int ChunkY;

			public bool Equals(BucketKey other)
			{
				return ReferenceEquals(Material, other.Material)
					&& SortingLayerID == other.SortingLayerID
					&& SortingOrder == other.SortingOrder
					&& Layer == other.Layer
					&& ChunkX == other.ChunkX
					&& ChunkY == other.ChunkY;
			}

			public override bool Equals(object obj) => obj is BucketKey other && Equals(other);

			public override int GetHashCode()
			{
				unchecked
				{
					int hash = Material != null ? Material.GetInstanceID() : 0;
					hash = (hash * 397) ^ SortingLayerID;
					hash = (hash * 397) ^ SortingOrder;
					hash = (hash * 397) ^ Layer;
					hash = (hash * 397) ^ ChunkX;
					hash = (hash * 397) ^ ChunkY;
					return hash;
				}
			}
		}

		private struct ColorMergeKey : IEquatable<ColorMergeKey>
		{
			public Shader Shader;
			public Texture MainTex;
			public int RenderQueue;
			public Vector2 Scale;
			public Vector2 Offset;

			public bool Equals(ColorMergeKey other)
			{
				return ReferenceEquals(Shader, other.Shader)
					&& ReferenceEquals(MainTex, other.MainTex)
					&& RenderQueue == other.RenderQueue
					&& Scale == other.Scale
					&& Offset == other.Offset;
			}

			public override bool Equals(object obj) => obj is ColorMergeKey other && Equals(other);

			public override int GetHashCode()
			{
				unchecked
				{
					int h = Shader != null ? Shader.GetInstanceID() : 0;
					h = (h * 397) ^ (MainTex != null ? MainTex.GetInstanceID() : 0);
					h = (h * 397) ^ RenderQueue;
					h = (h * 397) ^ Scale.GetHashCode();
					h = (h * 397) ^ Offset.GetHashCode();
					return h;
				}
			}
		}

		public static bool SupportsVertexColorMerge(string shaderName)
		{
			if (string.IsNullOrEmpty(shaderName)) return false;
			return shaderName == "Bpsim/Unlit_Texture"
				|| shaderName == "Bpsim/Terrain_Fill"
				|| shaderName == "Sprites/Default"
				|| shaderName == "Unlit/Texture"
				|| shaderName == "Unlit/Transparent"
				|| shaderName == "Universal Render Pipeline/Unlit"
				|| shaderName == "Universal Render Pipeline/2D/Sprite-Unlit-Default";
		}

		public static bool IsUnlitShader(string shaderName)
		{
			if (string.IsNullOrEmpty(shaderName)) return false;
			return SupportsVertexColorMerge(shaderName)
				|| shaderName == "Bpsim/Terrain_Curve"
				|| shaderName.IndexOf("Unlit", StringComparison.OrdinalIgnoreCase) >= 0;
		}

		public static LevelOptimizationHandle Optimize(GameObject root, LevelOptimizerSettings settings = null)
		{
			if (root == null)
			{
				throw new ArgumentNullException(nameof(root));
			}
			settings = settings ?? LevelOptimizerSettings.CreatePreset(LevelOptimizerPreset.HighDensity2D);

			Stopwatch sw = Stopwatch.StartNew();
			var handle = new LevelOptimizationHandle
			{
				TargetName = root.name,
				Timestamp = DateTime.Now,
				BeforeReport = LevelSceneAnalyzer.Analyze(root, settings.IncludeInactive)
			};

			List<CandidateEntry> candidates = CollectCandidates(root, settings);
			if (candidates.Count == 0)
			{
				handle.AfterReport = handle.BeforeReport;
				handle.ElapsedMs = sw.Elapsed.TotalMilliseconds;
				return handle;
			}

			GameObject container = new GameObject("[BpsimLevelOptimized]");
			container.transform.SetParent(root.transform, false);
			container.transform.localPosition = Vector3.zero;
			container.transform.localRotation = Quaternion.identity;
			container.transform.localScale = Vector3.one;
			handle.ContainerRoot = container;

			// 1. Optional GPU Instancing enable on all eligible materials.
			if (settings.EnableGpuInstancing)
			{
				for (int i = 0; i < candidates.Count; i++)
				{
					Material mat = candidates[i].OriginalMaterial;
					if (mat != null && !mat.enableInstancing)
					{
						mat.enableInstancing = true;
					}
				}
			}

			// 2. Optional GPU Indirect Instancing for repeated identical meshes.
			if (settings.EnableGpuIndirectBatching && settings.MinIndirectInstances >= 2)
			{
				BuildGpuIndirectBatches(candidates, container.transform, settings, handle);
			}

			// 3. Optional Texture Atlasing for non-tiling compatible materials.
			if (settings.EnableTextureAtlasing && settings.CombineStaticMeshes)
			{
				BuildTextureAtlases(candidates, settings, handle);
			}

			// 4. Optional Color-Only Material Merging (bake _Color into vertex Color32).
			if (settings.MergeColorOnlyMaterials && settings.CombineStaticMeshes)
			{
				CollapseColorOnlyMaterials(candidates, settings, handle);
			}

			// 5. Spatial-Chunk Static Mesh Combining.
			if (settings.CombineStaticMeshes)
			{
				CombineStaticBuckets(candidates, root.transform, container.transform, settings, handle);
			}

			// If nothing was actually generated, remove empty container.
			if (handle.CombinedChunkCount == 0 && handle.IndirectBatchCount == 0)
			{
				if (Application.isPlaying) UnityEngine.Object.Destroy(container);
				else UnityEngine.Object.DestroyImmediate(container);
				handle.ContainerRoot = null;
			}

			handle.AfterReport = LevelSceneAnalyzer.Analyze(root, settings.IncludeInactive);
			handle.ElapsedMs = sw.Elapsed.TotalMilliseconds;
			return handle;
		}

		private static List<CandidateEntry> CollectCandidates(GameObject root, LevelOptimizerSettings settings)
		{
			var result = new List<CandidateEntry>();
			MeshRenderer[] renderers = root.GetComponentsInChildren<MeshRenderer>(settings.IncludeInactive);
			MaterialPropertyBlock mpb = new MaterialPropertyBlock();

			for (int i = 0; i < renderers.Length; i++)
			{
				MeshRenderer mr = renderers[i];
				if (mr == null) continue;
				if (!settings.IncludeInactive && (!mr.enabled || !mr.gameObject.activeInHierarchy)) continue;
				// Do not re-combine already-optimized containers.
				if (mr.gameObject.name.StartsWith("BpsimChunk_", StringComparison.Ordinal)) continue;
				if (IsDynamicOrAnimated(mr)) continue;

				MeshFilter mf = mr.GetComponent<MeshFilter>();
				if (mf == null || mf.sharedMesh == null || mf.sharedMesh.vertexCount == 0) continue;
				Mesh mesh = mf.sharedMesh;
				if (mesh.subMeshCount != 1) continue;
				if (!mesh.isReadable) continue;

				Material mat = mr.sharedMaterial;
				if (mat == null || mat.shader == null) continue;
				// Skip runtime-animated waterfall or special custom shaders.
				if (mat.HasProperty("_Rc2Time")) continue;

				Color tint = Color.white;
				if (SupportsVertexColorMerge(mat.shader.name))
				{
					if (mat.HasProperty("_Color"))
					{
						tint = mat.GetColor("_Color");
					}
					if (mr.HasPropertyBlock())
					{
						mr.GetPropertyBlock(mpb);
						Vector4 blockColor = mpb.GetVector("_Color");
						if (blockColor != Vector4.zero)
						{
							tint = new Color(blockColor.x, blockColor.y, blockColor.z, blockColor.w);
						}
					}
				}

				result.Add(new CandidateEntry
				{
					Renderer = mr,
					Filter = mf,
					Mesh = mesh,
					OriginalMaterial = mat,
					EffectiveMaterial = mat,
					TintColor = tint,
					UvRemap = new Rect(0f, 0f, 1f, 1f),
					HasUvRemap = false,
					SortingLayerID = mr.sortingLayerID,
					SortingOrder = mr.sortingOrder,
					Layer = mr.gameObject.layer,
					WorldBounds = mr.bounds
				});
			}

			return result;
		}

		private static bool IsDynamicOrAnimated(MeshRenderer mr)
		{
			GameObject go = mr.gameObject;
			if (go.GetComponent<Rigidbody>() != null || go.GetComponent<Rigidbody2D>() != null) return true;
			if (go.GetComponent<Animator>() != null || go.GetComponent<Animation>() != null) return true;
			if (go.GetComponent<ParticleSystem>() != null) return true;
			if (go.GetComponent<GpuIndirectPropRenderer>() != null) return true;
			return false;
		}

		private static void BuildGpuIndirectBatches(
			List<CandidateEntry> candidates,
			Transform container,
			LevelOptimizerSettings settings,
			LevelOptimizationHandle handle)
		{
			var groups = new Dictionary<(Mesh, Material, int), List<CandidateEntry>>();
			for (int i = 0; i < candidates.Count; i++)
			{
				CandidateEntry e = candidates[i];
				if (e.Mesh == null || e.OriginalMaterial == null) continue;
				var key = (e.Mesh, e.OriginalMaterial, e.Layer);
				if (!groups.TryGetValue(key, out List<CandidateEntry> list))
				{
					list = new List<CandidateEntry>();
					groups[key] = list;
				}
				list.Add(e);
			}

			int batchIndex = 0;
			foreach (var kv in groups)
			{
				List<CandidateEntry> list = kv.Value;
				if (list.Count < settings.MinIndirectInstances) continue;

				Mesh mesh = kv.Key.Item1;
				Material mat = kv.Key.Item2;
				int layer = kv.Key.Item3;

				var records = new List<GpuIndirectPropRenderer.InstanceRecord>(list.Count);
				for (int i = 0; i < list.Count; i++)
				{
					CandidateEntry entry = list[i];
					Bounds wb = entry.WorldBounds;
					float radius = wb.extents.magnitude;
					records.Add(new GpuIndirectPropRenderer.InstanceRecord
					{
						ObjectToWorld = entry.Renderer.transform.localToWorldMatrix,
						BoundsSphere = new Vector4(wb.center.x, wb.center.y, wb.center.z, Mathf.Max(0.1f, radius)),
						Color = new Vector4(entry.TintColor.r, entry.TintColor.g, entry.TintColor.b, entry.TintColor.a)
					});
					entry.ConsumedByIndirect = true;
					DisableOriginal(entry.Renderer, settings, handle);
				}

				GameObject go = new GameObject($"BpsimIndirect_{batchIndex++}_{mesh.name}");
				go.transform.SetParent(container, false);
				go.layer = layer;
				GpuIndirectPropRenderer ind = go.AddComponent<GpuIndirectPropRenderer>();
				ind.Initialize(mesh, mat, records, settings.IndirectMaxDrawDistance, layer);

				handle.CreatedObjects.Add(go);
				handle.IndirectBatchCount++;
				handle.IndirectInstanceCount += list.Count;
			}
		}

		private static void BuildTextureAtlases(
			List<CandidateEntry> candidates,
			LevelOptimizerSettings settings,
			LevelOptimizationHandle handle)
		{
			// Group eligible non-tiling candidates by (Shader, RenderQueue).
			var shaderGroups = new Dictionary<(Shader, int), List<CandidateEntry>>();
			var textureSets = new Dictionary<(Shader, int), HashSet<Texture2D>>();

			for (int i = 0; i < candidates.Count; i++)
			{
				CandidateEntry e = candidates[i];
				if (e.ConsumedByIndirect) continue;
				Material mat = e.OriginalMaterial;
				if (mat == null || mat.shader == null || !SupportsVertexColorMerge(mat.shader.name)) continue;
				if (!mat.HasProperty("_MainTex")) continue;
				if (!(mat.GetTexture("_MainTex") is Texture2D tex2d)) continue;
				if (tex2d.wrapMode == TextureWrapMode.Repeat) continue;
				if (mat.GetTextureScale("_MainTex") != Vector2.one || mat.GetTextureOffset("_MainTex") != Vector2.zero) continue;

				Vector2[] uvs = e.Mesh.uv;
				if (!TextureAtlasPacker.AreUvsInUnitRange(uvs)) continue;

				var key = (mat.shader, mat.renderQueue);
				if (!shaderGroups.TryGetValue(key, out List<CandidateEntry> list))
				{
					list = new List<CandidateEntry>();
					shaderGroups[key] = list;
					textureSets[key] = new HashSet<Texture2D>();
				}
				list.Add(e);
				textureSets[key].Add(tex2d);
			}

			foreach (var kv in textureSets)
			{
				if (kv.Value.Count < 2) continue;
				var texList = new List<Texture2D>(kv.Value);
				AtlasBuildOutput atlas = TextureAtlasPacker.TryBuildAtlas(
					kv.Key.Item1,
					kv.Key.Item2,
					texList,
					settings.MaxAtlasSize,
					settings.AtlasPadding,
					settings.EnableGpuInstancing);

				if (atlas == null) continue;
				handle.CreatedTextures.Add(atlas.AtlasTexture);
				handle.CreatedMaterials.Add(atlas.AtlasMaterial);
				handle.AtlasCount++;

				List<CandidateEntry> entries = shaderGroups[kv.Key];
				for (int i = 0; i < entries.Count; i++)
				{
					CandidateEntry e = entries[i];
					if (e.OriginalMaterial.GetTexture("_MainTex") is Texture2D tex2d
						&& atlas.UvRects.TryGetValue(tex2d, out Rect uvRect))
					{
						e.EffectiveMaterial = atlas.AtlasMaterial;
						e.UvRemap = uvRect;
						e.HasUvRemap = true;
					}
				}
			}
		}

		private static void CollapseColorOnlyMaterials(
			List<CandidateEntry> candidates,
			LevelOptimizerSettings settings,
			LevelOptimizationHandle handle)
		{
			var groups = new Dictionary<ColorMergeKey, List<CandidateEntry>>();
			for (int i = 0; i < candidates.Count; i++)
			{
				CandidateEntry e = candidates[i];
				if (e.ConsumedByIndirect || e.HasUvRemap) continue;
				Material mat = e.EffectiveMaterial;
				if (mat == null || mat.shader == null || !SupportsVertexColorMerge(mat.shader.name)) continue;

				Texture mainTex = mat.HasProperty("_MainTex") ? mat.GetTexture("_MainTex") : null;
				Vector2 scale = mat.HasProperty("_MainTex") ? mat.GetTextureScale("_MainTex") : Vector2.one;
				Vector2 offset = mat.HasProperty("_MainTex") ? mat.GetTextureOffset("_MainTex") : Vector2.zero;

				var key = new ColorMergeKey
				{
					Shader = mat.shader,
					MainTex = mainTex,
					RenderQueue = mat.renderQueue,
					Scale = scale,
					Offset = offset
				};
				if (!groups.TryGetValue(key, out List<CandidateEntry> list))
				{
					list = new List<CandidateEntry>();
					groups[key] = list;
				}
				list.Add(e);
			}

			foreach (var kv in groups)
			{
				List<CandidateEntry> list = kv.Value;
				if (list.Count < 2) continue;

				// Check if more than one distinct Material or non-white tint exists.
				Material firstMat = list[0].OriginalMaterial;
				bool needsMergedMat = false;
				for (int i = 0; i < list.Count; i++)
				{
					if (!ReferenceEquals(list[i].OriginalMaterial, firstMat) || list[i].TintColor != Color.white)
					{
						needsMergedMat = true;
						break;
					}
				}
				if (!needsMergedMat) continue;

				Material mergedMat = new Material(firstMat)
				{
					name = firstMat.name + "_Merged",
					enableInstancing = settings.EnableGpuInstancing,
					hideFlags = HideFlags.DontSave
				};
				if (mergedMat.HasProperty("_Color"))
				{
					mergedMat.SetColor("_Color", Color.white);
				}
				handle.CreatedMaterials.Add(mergedMat);

				for (int i = 0; i < list.Count; i++)
				{
					list[i].EffectiveMaterial = mergedMat;
				}
			}
		}

		private static void CombineStaticBuckets(
			List<CandidateEntry> candidates,
			Transform rootTransform,
			Transform container,
			LevelOptimizerSettings settings,
			LevelOptimizationHandle handle)
		{
			float invChunk = settings.EnableSpatialChunking && settings.ChunkSize > 1f
				? 1f / settings.ChunkSize
				: 0f;

			var buckets = new Dictionary<BucketKey, List<CandidateEntry>>();
			for (int i = 0; i < candidates.Count; i++)
			{
				CandidateEntry e = candidates[i];
				if (e.ConsumedByIndirect) continue;

				int cx = 0;
				int cy = 0;
				if (invChunk > 0f)
				{
					Vector3 center = e.WorldBounds.center;
					cx = Mathf.FloorToInt(center.x * invChunk);
					cy = Mathf.FloorToInt(center.y * invChunk);
				}

				var key = new BucketKey
				{
					Material = e.EffectiveMaterial,
					SortingLayerID = e.SortingLayerID,
					SortingOrder = e.SortingOrder,
					Layer = e.Layer,
					ChunkX = cx,
					ChunkY = cy
				};

				if (!buckets.TryGetValue(key, out List<CandidateEntry> list))
				{
					list = new List<CandidateEntry>();
					buckets[key] = list;
				}
				list.Add(e);
			}

			Matrix4x4 worldToContainer = container.worldToLocalMatrix;
			int maxVerts = Mathf.Clamp(settings.MaxVerticesPerMesh, 4096, 65000);
			int chunkSerial = 0;

			foreach (var kv in buckets)
			{
				List<CandidateEntry> list = kv.Value;
				// Only combine if there are 2+ renderers OR texture atlas / material merge remapped this entry.
				if (list.Count < 2 && !list[0].HasUvRemap && ReferenceEquals(list[0].EffectiveMaterial, list[0].OriginalMaterial))
				{
					continue;
				}

				// Preserve deterministic back-to-front Z order inside transparent buckets.
				list.Sort((a, b) => b.WorldBounds.center.z.CompareTo(a.WorldBounds.center.z));

				int start = 0;
				while (start < list.Count)
				{
					int vertexSum = 0;
					int end = start;
					while (end < list.Count)
					{
						int vCount = list[end].Mesh.vertexCount;
						if (end > start && vertexSum + vCount > maxVerts)
						{
							break;
						}
						vertexSum += vCount;
						end++;
					}

					Mesh combined = BuildCombinedMesh(
						list,
						start,
						end,
						kv.Key.Material,
						worldToContainer,
						settings,
						$"BpsimChunk_{chunkSerial}_{kv.Key.ChunkX}_{kv.Key.ChunkY}");

					if (combined != null)
					{
						GameObject chunkGo = new GameObject(combined.name);
						chunkGo.transform.SetParent(container, false);
						chunkGo.layer = kv.Key.Layer;
						chunkGo.isStatic = true;

						MeshFilter mf = chunkGo.AddComponent<MeshFilter>();
						mf.sharedMesh = combined;

						MeshRenderer mr = chunkGo.AddComponent<MeshRenderer>();
						mr.sharedMaterial = kv.Key.Material;
						mr.sortingLayerID = kv.Key.SortingLayerID;
						mr.sortingOrder = kv.Key.SortingOrder;
						mr.shadowCastingMode = ShadowCastingMode.Off;
						mr.receiveShadows = false;
						mr.lightProbeUsage = LightProbeUsage.Off;
						mr.reflectionProbeUsage = ReflectionProbeUsage.Off;

						handle.CreatedMeshes.Add(combined);
						handle.CreatedObjects.Add(chunkGo);
						handle.CombinedChunkCount++;
						chunkSerial++;

						for (int i = start; i < end; i++)
						{
							DisableOriginal(list[i].Renderer, settings, handle);
							handle.CombinedSourceRendererCount++;
						}
					}

					start = end;
				}
			}
		}

		private static Mesh BuildCombinedMesh(
			List<CandidateEntry> list,
			int start,
			int end,
			Material effectiveMaterial,
			Matrix4x4 worldToContainer,
			LevelOptimizerSettings settings,
			string meshName)
		{
			bool isUnlit = effectiveMaterial != null && effectiveMaterial.shader != null
				&& IsUnlitShader(effectiveMaterial.shader.name);
			bool includeNormals = !settings.StripUnusedVertexAttributes || !isUnlit;
			bool bakeTint = effectiveMaterial != null && effectiveMaterial.shader != null
				&& SupportsVertexColorMerge(effectiveMaterial.shader.name);

			int totalVerts = 0;
			int totalIndices = 0;
			bool anyColors = bakeTint;
			bool anyUvs = false;

			for (int i = start; i < end; i++)
			{
				Mesh m = list[i].Mesh;
				totalVerts += m.vertexCount;
				totalIndices += (int)m.GetIndexCount(0);
				if (!anyColors && m.HasVertexAttribute(VertexAttribute.Color)) anyColors = true;
				if (!anyUvs && m.HasVertexAttribute(VertexAttribute.TexCoord0)) anyUvs = true;
			}
			if (totalVerts == 0 || totalIndices == 0) return null;

			Vector3[] outVerts = new Vector3[totalVerts];
			Vector3[] outNormals = includeNormals ? new Vector3[totalVerts] : null;
			Vector2[] outUvs = anyUvs ? new Vector2[totalVerts] : null;
			Color32[] outColors = anyColors ? new Color32[totalVerts] : null;
			int[] outIndices = new int[totalIndices];

			int vCursor = 0;
			int iCursor = 0;

			for (int i = start; i < end; i++)
			{
				CandidateEntry entry = list[i];
				Mesh src = entry.Mesh;
				Matrix4x4 mat = worldToContainer * entry.Renderer.transform.localToWorldMatrix;
				bool flipWinding = mat.determinant < 0f;

				Vector3[] srcVerts = src.vertices;
				Vector3[] srcNormals = includeNormals ? src.normals : null;
				Vector2[] srcUvs = anyUvs ? src.uv : null;
				Color32[] srcColors = anyColors ? src.colors32 : null;
				int[] srcTris = src.GetTriangles(0);

				int vCount = srcVerts.Length;
				Color tint = bakeTint ? entry.TintColor : Color.white;
				Color32 tint32 = tint;
				bool hasTint = tint != Color.white;
				Rect uvRect = entry.UvRemap;
				bool remapUv = entry.HasUvRemap;

				for (int v = 0; v < vCount; v++)
				{
					outVerts[vCursor + v] = mat.MultiplyPoint3x4(srcVerts[v]);
				}

				if (outNormals != null)
				{
					if (srcNormals != null && srcNormals.Length == vCount)
					{
						for (int v = 0; v < vCount; v++)
						{
							outNormals[vCursor + v] = mat.MultiplyVector(srcNormals[v]).normalized;
						}
					}
					else
					{
						Vector3 fallbackNormal = Vector3.back;
						for (int v = 0; v < vCount; v++)
						{
							outNormals[vCursor + v] = fallbackNormal;
						}
					}
				}

				if (outUvs != null)
				{
					if (srcUvs != null && srcUvs.Length == vCount)
					{
						if (remapUv)
						{
							for (int v = 0; v < vCount; v++)
							{
								Vector2 uv = srcUvs[v];
								outUvs[vCursor + v] = new Vector2(
									uvRect.x + uv.x * uvRect.width,
									uvRect.y + uv.y * uvRect.height);
							}
						}
						else
						{
							Array.Copy(srcUvs, 0, outUvs, vCursor, vCount);
						}
					}
				}

				if (outColors != null)
				{
					if (srcColors != null && srcColors.Length == vCount)
					{
						if (hasTint)
						{
							for (int v = 0; v < vCount; v++)
							{
								Color32 c = srcColors[v];
								outColors[vCursor + v] = new Color32(
									(byte)((c.r * tint32.r) / 255),
									(byte)((c.g * tint32.g) / 255),
									(byte)((c.b * tint32.b) / 255),
									(byte)((c.a * tint32.a) / 255));
							}
						}
						else
						{
							Array.Copy(srcColors, 0, outColors, vCursor, vCount);
						}
					}
					else
					{
						for (int v = 0; v < vCount; v++)
						{
							outColors[vCursor + v] = tint32;
						}
					}
				}

				if (!flipWinding)
				{
					for (int t = 0; t < srcTris.Length; t++)
					{
						outIndices[iCursor + t] = srcTris[t] + vCursor;
					}
				}
				else
				{
					for (int t = 0; t < srcTris.Length; t += 3)
					{
						outIndices[iCursor + t] = srcTris[t] + vCursor;
						outIndices[iCursor + t + 1] = srcTris[t + 2] + vCursor;
						outIndices[iCursor + t + 2] = srcTris[t + 1] + vCursor;
					}
				}

				vCursor += vCount;
				iCursor += srcTris.Length;
			}

			Mesh combined = new Mesh
			{
				name = meshName,
				indexFormat = totalVerts > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16
			};
			combined.vertices = outVerts;
			if (outNormals != null) combined.normals = outNormals;
			if (outUvs != null) combined.uv = outUvs;
			if (outColors != null) combined.colors32 = outColors;
			combined.triangles = outIndices;
			combined.RecalculateBounds();
			if (settings.MarkMeshesNoLongerReadable && Application.isPlaying)
			{
				combined.UploadMeshData(markNoLongerReadable: true);
			}
			return combined;
		}

		private static void DisableOriginal(MeshRenderer mr, LevelOptimizerSettings settings, LevelOptimizationHandle handle)
		{
			if (mr == null) return;
			if (settings.PreserveOriginals)
			{
				if (mr.enabled)
				{
					mr.enabled = false;
					handle.DisabledRenderers.Add(mr);
				}
			}
			else
			{
				mr.enabled = false;
			}
		}
	}
}
