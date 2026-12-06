using System;
using System.Collections.Generic;
using UnityEngine;

namespace Bpsim.Optimization.LevelOptimizer
{
	internal sealed class AtlasBuildOutput
	{
		public Texture2D AtlasTexture;
		public Material AtlasMaterial;
		public readonly Dictionary<Texture2D, Rect> UvRects = new Dictionary<Texture2D, Rect>();
	}

	/// <summary>
	/// Packs eligible non-tiling textures from compatible static materials into shared Texture2D atlases,
	/// using a RenderTexture GPU-blit fallback so non-readable textures never throw exceptions.
	/// </summary>
	internal static class TextureAtlasPacker
	{
		public static bool AreUvsInUnitRange(Vector2[] uvs)
		{
			if (uvs == null || uvs.Length == 0)
			{
				return false;
			}
			const float eps = 0.002f;
			for (int i = 0; i < uvs.Length; i++)
			{
				Vector2 uv = uvs[i];
				if (uv.x < -eps || uv.x > 1f + eps || uv.y < -eps || uv.y > 1f + eps)
				{
					return false;
				}
			}
			return true;
		}

		public static AtlasBuildOutput TryBuildAtlas(
			Shader shader,
			int renderQueue,
			IList<Texture2D> sourceTextures,
			int maxAtlasSize,
			int padding,
			bool enableInstancing)
		{
			if (shader == null || sourceTextures == null || sourceTextures.Count < 2)
			{
				return null;
			}

			int maxSize = Mathf.Clamp(Mathf.ClosestPowerOfTwo(maxAtlasSize), 256, 4096);
			var readableCopies = new List<Texture2D>(sourceTextures.Count);
			var originals = new List<Texture2D>(sourceTextures.Count);
			var tempCopiesToDestroy = new List<Texture2D>();

			try
			{
				for (int i = 0; i < sourceTextures.Count; i++)
				{
					Texture2D src = sourceTextures[i];
					if (src == null || src.width <= 0 || src.height <= 0) continue;
					if (src.width > maxSize / 2 || src.height > maxSize / 2) continue;

					Texture2D readable = src.isReadable ? src : CopyTextureViaRenderTexture(src);
					if (readable == null) continue;
					if (readable != src)
					{
						tempCopiesToDestroy.Add(readable);
					}
					originals.Add(src);
					readableCopies.Add(readable);
				}

				if (readableCopies.Count < 2)
				{
					return null;
				}

				Texture2D atlas = new Texture2D(maxSize, maxSize, TextureFormat.RGBA32, mipChain: false)
				{
					name = "BpsimLevelAtlas_" + shader.name.Replace('/', '_'),
					filterMode = FilterMode.Bilinear,
					wrapMode = TextureWrapMode.Clamp,
					hideFlags = HideFlags.DontSave
				};

				Rect[] rects = atlas.PackTextures(readableCopies.ToArray(), Mathf.Max(0, padding), maxSize, makeNoLongerReadable: false);
				if (rects == null || rects.Length != originals.Count)
				{
					DestroyTemp(atlas);
					return null;
				}

				Material atlasMat = new Material(shader)
				{
					name = "BpsimLevelAtlasMat_" + shader.name.Replace('/', '_'),
					renderQueue = renderQueue,
					enableInstancing = enableInstancing,
					hideFlags = HideFlags.DontSave
				};
				if (atlasMat.HasProperty("_MainTex"))
				{
					atlasMat.SetTexture("_MainTex", atlas);
				}
				if (atlasMat.HasProperty("_Color"))
				{
					atlasMat.SetColor("_Color", Color.white);
				}

				var output = new AtlasBuildOutput
				{
					AtlasTexture = atlas,
					AtlasMaterial = atlasMat
				};
				for (int i = 0; i < originals.Count; i++)
				{
					output.UvRects[originals[i]] = rects[i];
				}
				return output;
			}
			finally
			{
				for (int i = 0; i < tempCopiesToDestroy.Count; i++)
				{
					DestroyTemp(tempCopiesToDestroy[i]);
				}
			}
		}

		private static Texture2D CopyTextureViaRenderTexture(Texture2D source)
		{
			RenderTexture previous = RenderTexture.active;
			RenderTexture rt = RenderTexture.GetTemporary(source.width, source.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
			try
			{
				Graphics.Blit(source, rt);
				RenderTexture.active = rt;
				Texture2D copy = new Texture2D(source.width, source.height, TextureFormat.RGBA32, mipChain: false);
				copy.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0);
				copy.Apply(false, false);
				return copy;
			}
			catch (Exception)
			{
				return null;
			}
			finally
			{
				RenderTexture.active = previous;
				RenderTexture.ReleaseTemporary(rt);
			}
		}

		private static void DestroyTemp(UnityEngine.Object obj)
		{
			if (obj == null) return;
			if (Application.isPlaying) UnityEngine.Object.Destroy(obj);
			else UnityEngine.Object.DestroyImmediate(obj);
		}
	}
}
