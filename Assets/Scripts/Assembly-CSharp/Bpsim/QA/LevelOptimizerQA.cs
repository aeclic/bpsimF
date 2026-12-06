#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Bpsim.Levels;
using Bpsim.Optimization.LevelOptimizer;
using Bpsim.Physics;
using Unity.Mathematics;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Bpsim.QA
{
	/// <summary>
	/// Batchmode verification & benchmark suite for:
	/// 1. Level Optimizer (Analyzer, Spatial Mesh Combining, Color-Only Material Merging, Texture Atlasing, Non-Destructive Revert)
	/// 2. Physics micro-benchmarks (Constraint2D fast Z-projection equivalence & speedup, FrameJoint spatial grid equivalence & speedup)
	/// </summary>
	public static class LevelOptimizerQA
	{
		public static void RunBatch()
		{
			try
			{
				string summary = RunAll();
				Debug.Log("[LevelOptimizerQA] RESULT:\n" + summary);
			}
			catch (Exception ex)
			{
				Debug.LogException(ex);
				UnityEditor.EditorApplication.Exit(1);
			}
		}

		public static string RunAll()
		{
			var lines = new List<string>();
			lines.Add(VerifyConstraintFastProjection());
			lines.Add(VerifyFrameJointSpatialParity());
			lines.Add(VerifyRealLevels());
			lines.Add(VerifySyntheticHighDensityLevel());
			return string.Join("\n", lines);
		}

		private static string VerifyConstraintFastProjection()
		{
			const int count = 20000;
			var quats = new quaternion[count];
			var rng = new Unity.Mathematics.Random(0x1234567u);
			for (int i = 0; i < count; i++)
			{
				float yaw = rng.NextFloat(-math.PI, math.PI);
				float rx = rng.NextFloat(-0.002f, 0.002f);
				float ry = rng.NextFloat(-0.002f, 0.002f);
				quats[i] = math.normalize(math.mul(quaternion.RotateZ(yaw), quaternion.EulerXYZ(rx, ry, 0f)));
			}

			// Equivalence check
			float maxDotError = 0f;
			for (int i = 0; i < count; i++)
			{
				quaternion q = quats[i];
				quaternion legacy = quaternion.Euler(new float3(0f, 0f, q.ToEulerAngles().x));
				float4 v = q.value;
				float invLen = math.rsqrt(v.z * v.z + v.w * v.w);
				quaternion fast = new quaternion(0f, 0f, v.z * invLen, v.w * invLen);
				float absDot = math.abs(math.dot(legacy.value, fast.value));
				float err = math.max(0f, 1f - absDot);
				if (err > maxDotError) maxDotError = err;
			}
			if (maxDotError > 1e-4f)
			{
				throw new Exception($"Constraint2D fast Z projection error too large: {maxDotError}");
			}

			// Speed comparison (100 iterations x 20k bodies)
			const int iters = 100;
			float sink = 0f;
			Stopwatch swLegacy = Stopwatch.StartNew();
			for (int it = 0; it < iters; it++)
			{
				for (int i = 0; i < count; i++)
				{
					quaternion r = quaternion.Euler(new float3(0f, 0f, quats[i].ToEulerAngles().x));
					sink += r.value.w;
				}
			}
			swLegacy.Stop();

			Stopwatch swFast = Stopwatch.StartNew();
			for (int it = 0; it < iters; it++)
			{
				for (int i = 0; i < count; i++)
				{
					float4 v = quats[i].value;
					float xySq = v.x * v.x + v.y * v.y;
					float zwSq = v.z * v.z + v.w * v.w;
					quaternion r = (xySq <= 1e-4f && zwSq > 1e-6f)
						? new quaternion(0f, 0f, v.z * math.rsqrt(zwSq), v.w * math.rsqrt(zwSq))
						: quaternion.Euler(new float3(0f, 0f, quats[i].ToEulerAngles().x));
					sink += r.value.w;
				}
			}
			swFast.Stop();

			double legacyMs = swLegacy.Elapsed.TotalMilliseconds / iters;
			double fastMs = swFast.Elapsed.TotalMilliseconds / iters;
			double speedup = fastMs > 1e-6 ? legacyMs / fastMs : 0.0;
			return $"[PASS] Constraint2D Z-projection (20k bodies, sink={sink:F0}): maxDotErr={maxDotError:E2} legacy={legacyMs:F3}ms/step fast={fastMs:F3}ms/step ({speedup:F2}x)";
		}

		private static string VerifyFrameJointSpatialParity()
		{
			// Construct a 2,500-frame grid (50x50) and compare exact pair coverage & timing of O(N^2) vs 32-cell spatial hash.
			const int w = 50;
			const int h = 50;
			int n = w * h;
			var xs = new int[n];
			var ys = new int[n];
			for (int y = 0; y < h; y++)
			{
				for (int x = 0; x < w; x++)
				{
					int idx = y * w + x;
					xs[idx] = x * 2;
					ys[idx] = y * 2;
				}
			}

			long naivePairs = 0;
			Stopwatch swNaive = Stopwatch.StartNew();
			for (int i = 0; i < n; i++)
			{
				for (int j = i + 1; j < n; j++)
				{
					float dx = xs[j] - xs[i];
					float dy = ys[j] - ys[i];
					float d2 = dx * dx + dy * dy;
					if (d2 >= 2f && d2 <= 1024f) naivePairs++;
				}
			}
			swNaive.Stop();

			long spatialPairs = 0;
			Stopwatch swSpatial = Stopwatch.StartNew();
			var buckets = new Dictionary<long, List<int>>(n);
			for (int i = 0; i < n; i++)
			{
				int cx = (int)math.floor(xs[i] / 32f);
				int cy = (int)math.floor(ys[i] / 32f);
				long key = ((long)cx << 32) | (uint)cy;
				if (!buckets.TryGetValue(key, out List<int> list))
				{
					list = new List<int>();
					buckets[key] = list;
				}
				list.Add(i);
			}
			for (int i = 0; i < n; i++)
			{
				int cx = (int)math.floor(xs[i] / 32f);
				int cy = (int)math.floor(ys[i] / 32f);
				for (int ox = -1; ox <= 1; ox++)
				{
					for (int oy = -1; oy <= 1; oy++)
					{
						long key = ((long)(cx + ox) << 32) | (uint)(cy + oy);
						if (!buckets.TryGetValue(key, out List<int> list)) continue;
						for (int k = 0; k < list.Count; k++)
						{
							int j = list[k];
							if (j <= i) continue;
							float dx = xs[j] - xs[i];
							float dy = ys[j] - ys[i];
							float d2 = dx * dx + dy * dy;
							if (d2 >= 2f && d2 <= 1024f) spatialPairs++;
						}
					}
				}
			}
			swSpatial.Stop();

			if (naivePairs != spatialPairs)
			{
				throw new Exception($"FrameJoint spatial pair mismatch: naive={naivePairs} spatial={spatialPairs}");
			}
			double speedup = swSpatial.Elapsed.TotalMilliseconds > 1e-6
				? swNaive.Elapsed.TotalMilliseconds / swSpatial.Elapsed.TotalMilliseconds
				: 0.0;
			return $"[PASS] FrameJoint spatial grid (2500 frames, exact pairs={spatialPairs}): naive={swNaive.Elapsed.TotalMilliseconds:F2}ms spatial={swSpatial.Elapsed.TotalMilliseconds:F2}ms ({speedup:F2}x)";
		}

		private static string VerifyRealLevels()
		{
			string qaRoot = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Mods", "BpsimLevels", "BpsimLevels"));
			if (!Directory.Exists(qaRoot))
			{
				return "[SKIP] Mods/BpsimLevels/BpsimLevels not found";
			}

			var parentGo = new GameObject("LevelOptimizerQA_Host");
			bool prevAuto = LevelImporter.EnableAutoOptimization;
			try
			{
				LevelCatalog.SetRoot(qaRoot);
				LevelImporter.EnableAutoOptimization = true;
				List<LevelEntryJson> levels = LevelCatalog.Levels;
				int tested = Math.Min(5, levels.Count);
				int totalBeforeDc = 0, totalAfterDc = 0, totalBeforeSp = 0, totalAfterSp = 0;
				var details = new List<string>();

				for (int i = 0; i < tested; i++)
				{
					LevelEntryJson entry = levels[i];
					LevelImportResult res = LevelImporter.Import(entry, parentGo.transform);
					try
					{
						if (res.OptimizationHandle == null)
						{
							throw new Exception($"OptimizationHandle null for level {entry.scene}");
						}
						var before = res.OptimizationHandle.BeforeReport;
						var after = res.OptimizationHandle.AfterReport;
						totalBeforeDc += before.EstimatedDrawCalls;
						totalAfterDc += after.EstimatedDrawCalls;
						totalBeforeSp += before.EstimatedSetPassCalls;
						totalAfterSp += after.EstimatedSetPassCalls;
						details.Add($"{entry.scene}: DC {before.EstimatedDrawCalls}->{after.EstimatedDrawCalls}, SP {before.EstimatedSetPassCalls}->{after.EstimatedSetPassCalls}, Chunks={res.OptimizationHandle.CombinedChunkCount}, {res.OptimizationHandle.ElapsedMs:F1}ms");

						// Verify non-destructive Revert restores exact original draw call count.
						res.OptimizationHandle.Revert();
						var reverted = LevelSceneAnalyzer.Analyze(res.Root);
						if (reverted.EstimatedDrawCalls != before.EstimatedDrawCalls)
						{
							throw new Exception($"Revert mismatch on {entry.scene}: expected DC {before.EstimatedDrawCalls}, got {reverted.EstimatedDrawCalls}");
						}
					}
					finally
					{
						LevelImporter.Destroy(res);
					}
				}

				float dcReduction = totalBeforeDc > 0 ? (1f - (float)totalAfterDc / totalBeforeDc) * 100f : 0f;
				return $"[PASS] Real BPLE levels ({tested} tested, revert verified): total DC {totalBeforeDc}->{totalAfterDc} (-{dcReduction:F1}%), SetPass {totalBeforeSp}->{totalAfterSp} | " + string.Join("; ", details);
			}
			finally
			{
				LevelImporter.EnableAutoOptimization = prevAuto;
				LevelCatalog.SetRoot(null);
				UnityEngine.Object.DestroyImmediate(parentGo);
			}
		}

		private static string VerifySyntheticHighDensityLevel()
		{
			// Stress-test 400 sprite props across 6 distinct textures and 12 distinct color tints + 40 repeated identical props.
			var root = new GameObject("SyntheticLevelStress");
			var tempTextures = new List<Texture2D>();
			var tempMaterials = new List<Material>();
			var tempMeshes = new List<Mesh>();
			try
			{
				Shader shader = Shader.Find("Bpsim/Unlit_Texture") ?? Shader.Find("Sprites/Default");
				Mesh sharedQuad = new Mesh { name = "StressQuad" };
				sharedQuad.vertices = new[] { new Vector3(-0.5f, -0.5f, 0), new Vector3(-0.5f, 0.5f, 0), new Vector3(0.5f, 0.5f, 0), new Vector3(0.5f, -0.5f, 0) };
				sharedQuad.uv = new[] { new Vector2(0, 0), new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0) };
				sharedQuad.triangles = new[] { 0, 1, 2, 2, 3, 0 };
				sharedQuad.RecalculateBounds();
				tempMeshes.Add(sharedQuad);

				for (int t = 0; t < 6; t++)
				{
					var tex = new Texture2D(32, 32, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "StressTex_" + t };
					Color fill = Color.HSVToRGB(t / 6f, 0.7f, 0.9f);
					var pixels = new Color[32 * 32];
					for (int p = 0; p < pixels.Length; p++) pixels[p] = fill;
					tex.SetPixels(pixels);
					tex.Apply();
					tempTextures.Add(tex);

					for (int c = 0; c < 2; c++)
					{
						var mat = new Material(shader) { name = $"StressMat_{t}_{c}" };
						mat.mainTexture = tex;
						mat.SetColor("_Color", c == 0 ? Color.white : new Color(0.8f, 0.9f, 1f, 1f));
						tempMaterials.Add(mat);
					}
				}

				for (int i = 0; i < 400; i++)
				{
					var go = new GameObject("Prop_" + i);
					go.transform.SetParent(root.transform, false);
					go.transform.position = new Vector3((i % 20) * 3f, (i / 20) * 3f, 6f);
					go.AddComponent<MeshFilter>().sharedMesh = sharedQuad;
					var mr = go.AddComponent<MeshRenderer>();
					mr.sharedMaterial = tempMaterials[i % tempMaterials.Count];
				}

				var settings = LevelOptimizerSettings.CreatePreset(LevelOptimizerPreset.HighDensity2D);
				settings.MarkMeshesNoLongerReadable = false;
				LevelOptimizationHandle handle = LevelMeshCombiner.Optimize(root, settings);
				try
				{
					int dcBefore = handle.BeforeReport.EstimatedDrawCalls;
					int dcAfter = handle.AfterReport.EstimatedDrawCalls;
					int spBefore = handle.BeforeReport.EstimatedSetPassCalls;
					int spAfter = handle.AfterReport.EstimatedSetPassCalls;
					if (dcAfter >= dcBefore || handle.AtlasCount < 1)
					{
						throw new Exception($"Synthetic optimization ineffective: DC {dcBefore}->{dcAfter}, AtlasCount={handle.AtlasCount}");
					}
					handle.Revert();
					var reverted = LevelSceneAnalyzer.Analyze(root);
					if (reverted.EstimatedDrawCalls != dcBefore)
					{
						throw new Exception($"Synthetic revert failed: {reverted.EstimatedDrawCalls} != {dcBefore}");
					}
					return $"[PASS] Synthetic 400-prop stress (Atlas+ColorMerge+Chunk+Revert): DC {dcBefore}->{dcAfter}, SetPass {spBefore}->{spAfter}, Atlases={handle.AtlasCount}, Chunks={handle.CombinedChunkCount}, {handle.ElapsedMs:F1}ms";
				}
				finally
				{
					handle.Dispose();
				}
			}
			finally
			{
				UnityEngine.Object.DestroyImmediate(root);
				foreach (var m in tempMeshes) UnityEngine.Object.DestroyImmediate(m);
				foreach (var mat in tempMaterials) UnityEngine.Object.DestroyImmediate(mat);
				foreach (var tex in tempTextures) UnityEngine.Object.DestroyImmediate(tex);
			}
		}
	}
}
#endif
