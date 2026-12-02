using System;
using Bpsim.Parts;
using UnityEngine;

namespace Bpsim
{
	internal static class Screenshot
	{
		public static Texture2D Capture(Camera camera)
		{
			return Capture(camera, Screen.width, Screen.height);
		}

		public static Texture2D Capture(Camera camera, int width, int height)
		{
			if (!PartManager.Instance.HasActiveScene())
			{
				throw new NullReferenceException();
			}
			if (width <= 0)
			{
				throw new ArgumentOutOfRangeException("width");
			}
			if (height <= 0)
			{
				throw new ArgumentOutOfRangeException("height");
			}
			PartScene activeScene = PartManager.Instance.ActiveScene;
			bool gridEnabled = activeScene.GridEnabled;
			RenderTexture previousTarget = camera.targetTexture;
			RenderTexture previousActive = RenderTexture.active;
			RenderTexture target = RenderTexture.GetTemporary(width, height, 24);
			Texture2D texture = null;
			activeScene.GridEnabled = false;
			try
			{
				camera.targetTexture = target;
				camera.Render();
				RenderTexture.active = target;
				texture = new Texture2D(width, height, TextureFormat.RGB24, false);
				texture.ReadPixels(new Rect(0f, 0f, width, height), 0, 0);
				texture.Apply(false, false);
				return texture;
			}
			catch
			{
				if (texture != null) UnityEngine.Object.Destroy(texture);
				throw;
			}
			finally
			{
				camera.targetTexture = previousTarget;
				RenderTexture.active = previousActive;
				RenderTexture.ReleaseTemporary(target);
				activeScene.GridEnabled = gridEnabled;
			}
		}
	}
}
