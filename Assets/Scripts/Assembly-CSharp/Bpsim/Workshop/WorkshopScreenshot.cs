using System;
using System.Collections;
using UnityEngine;

namespace Bpsim.Workshop
{
	/// <summary>把当前游戏画面截成 PNG（等比缩到封面尺寸），用于工坊封面。</summary>
	public static class WorkshopScreenshot
	{
		/// <summary>封面最长边（像素）。控制体积，确保 ≤ 2 MB。</summary>
		public const int MaxEdge = 1280;

		public static IEnumerator CapturePng(Action<byte[]> done)
		{
			yield return new WaitForEndOfFrame();

			Texture2D texture = null;
			try
			{
				Camera camera = SceneCamera.Instance != null ? SceneCamera.Instance.Camera : null;
				if (camera != null)
				{
					float scale = Mathf.Min(1f, (float)MaxEdge / Mathf.Max(Screen.width, Screen.height));
					texture = Screenshot.Capture(camera, Mathf.Max(2, Mathf.RoundToInt(Screen.width * scale)),
						Mathf.Max(2, Mathf.RoundToInt(Screen.height * scale)));
				}
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Workshop] 截图失败: " + e.Message);
			}

			if (texture == null)
			{
				if (done != null) done(null);
				yield break;
			}

			byte[] png;
			try { png = texture.EncodeToPNG(); }
			finally { UnityEngine.Object.Destroy(texture); }
			if (done != null) done(png);
		}

		/// <summary>把任意 Texture2D 等比缩到 MaxEdge 并编码 PNG。</summary>
		public static byte[] Encode(Texture2D source)
		{
			if (source == null) return null;
			int w = source.width;
			int h = source.height;
			float scale = Mathf.Min(1f, (float)MaxEdge / Mathf.Max(w, h));
			int tw = Mathf.Max(2, Mathf.RoundToInt(w * scale));
			int th = Mathf.Max(2, Mathf.RoundToInt(h * scale));

			RenderTexture rt = RenderTexture.GetTemporary(tw, th, 0, RenderTextureFormat.ARGB32);
			RenderTexture previous = RenderTexture.active;
			try
			{
				Graphics.Blit(source, rt);
				RenderTexture.active = rt;
				Texture2D small = new Texture2D(tw, th, TextureFormat.RGB24, false);
				small.ReadPixels(new Rect(0, 0, tw, th), 0, 0);
				small.Apply(false, false);
				byte[] png = small.EncodeToPNG();
				UnityEngine.Object.Destroy(small);
				return png;
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Workshop] 封面编码失败: " + e.Message);
				return null;
			}
			finally
			{
				RenderTexture.active = previous;
				RenderTexture.ReleaseTemporary(rt);
			}
		}

		/// <summary>读本地图片文件并缩到封面尺寸（≤1MB 的头像用更小尺寸）。</summary>
		public static byte[] FromFile(string path, int maxEdge)
		{
			try
			{
				byte[] raw = System.IO.File.ReadAllBytes(path);
				Texture2D tex = new Texture2D(2, 2);
				if (!tex.LoadImage(raw))
				{
					Debug.LogWarning("[Workshop] 不是支持的图片格式（只支持 png / jpg）: " + path);
					UnityEngine.Object.Destroy(tex);
					return null;
				}
				int w = tex.width;
				int h = tex.height;
				float scale = Mathf.Min(1f, (float)maxEdge / Mathf.Max(w, h));
				int tw = Mathf.Max(2, Mathf.RoundToInt(w * scale));
				int th = Mathf.Max(2, Mathf.RoundToInt(h * scale));
				RenderTexture rt = RenderTexture.GetTemporary(tw, th, 0, RenderTextureFormat.ARGB32);
				RenderTexture previous = RenderTexture.active;
				try
				{
					Graphics.Blit(tex, rt);
					RenderTexture.active = rt;
					Texture2D small = new Texture2D(tw, th, TextureFormat.RGB24, false);
					small.ReadPixels(new Rect(0, 0, tw, th), 0, 0);
					small.Apply(false, false);
					byte[] png = small.EncodeToPNG();
					UnityEngine.Object.Destroy(small);
					return png;
				}
				finally
				{
					RenderTexture.active = previous;
					RenderTexture.ReleaseTemporary(rt);
					UnityEngine.Object.Destroy(tex);
				}
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Workshop] 读取图片失败 " + path + ": " + e.Message);
				return null;
			}
		}
	}
}
