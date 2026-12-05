using UnityEngine;

namespace Bpsim
{
	/// <summary>BPUltra-style terrain for Empty and other flat sandbox scenes.</summary>
	public static class SandboxMap
	{
		// Grid rows are centred on integers. The top of the ground is the bottom edge of row -9.
		internal const float GroundTop = -9.5f;
		internal const float GroundWidth = 100000f;

		private const string GroundShaderResource = "Bpsim/SandboxGround";

		private static bool s_created;
		private static bool s_visible;
		private static GameObject s_root;
		private static Camera s_camera;
		private static CameraClearFlags s_previousClearFlags;
		private static Color s_previousBackground;

		/// <summary>场景里是否已经建好了超平坦视觉根节点。</summary>
		public static bool Exists => s_created && s_root != null;

		/// <summary>
		/// Create the dark backdrop and ground in front of the build grid.
		/// </summary>
		public static void Create()
		{
			if (Exists)
			{
				return;
			}
			s_created = true;

			Camera camera = SceneCamera.Instance != null ? SceneCamera.Instance.Camera : Camera.main;
			if (camera != null)
			{
				s_camera = camera;
				s_previousClearFlags = camera.clearFlags;
				s_previousBackground = camera.backgroundColor;
				ApplyCamera(camera);
			}

			GameObject root = new GameObject("SandboxMap");
			CreateGround(root.transform);
			s_root = root;
			s_visible = true;
			root.SetActive(true);
		}

		private static void ApplyCamera(Camera camera)
		{
			camera.clearFlags = CameraClearFlags.SolidColor;
			camera.backgroundColor = Color.black;
		}

		private static void RestoreCamera(Camera camera)
		{
			camera.clearFlags = s_previousClearFlags;
			camera.backgroundColor = s_previousBackground;
		}

		private static void CreateGround(Transform parent)
		{
			var material = new Material(Resources.Load<Shader>(GroundShaderResource));
			material.SetFloat("_GroundTop", GroundTop);
			var sprite = Sprite.Create(Texture2D.whiteTexture, new Rect(0f, 0f, 1f, 1f),
				new Vector2(0.5f, 1f), 1f, 0, SpriteMeshType.FullRect);
			GameObject go = new GameObject("Ground");
			go.transform.SetParent(parent, false);
			// Depth-write above the z=5 build grid and behind the parts.
			go.transform.localPosition = new Vector3(0f, GroundTop, 4.9f);
			go.transform.localScale = new Vector3(GroundWidth, 10000f, 1f);
			SpriteRenderer renderer = go.AddComponent<SpriteRenderer>();
			renderer.sprite = sprite;
			renderer.sharedMaterial = material;
			renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
			renderer.receiveShadows = false;
		}

		/// <summary>按当前激活场景是否是超平坦场景，显示/隐藏超平坦视觉并切换相机背景。</summary>
		public static void Sync(bool visible)
		{
			// 懒创建保险：万一某个超平坦场景通过非 LoadEmptyScene 的路径变成激活场景，
			// 也能在第一次需要显示时把视觉根节点补上。
			if (visible && !Exists)
			{
				Create();
			}
			if (!s_created || s_root == null)
			{
				return;
			}
			if (s_visible == visible)
			{
				return;
			}
			s_visible = visible;
			s_root.SetActive(visible);
			if (s_camera != null)
			{
				if (visible)
				{
					ApplyCamera(s_camera);
				}
				else
				{
					RestoreCamera(s_camera);
				}
			}
		}

		/// <summary>兼容旧外置 Mod 的二进制调用（网格由 Bpsim/SandboxGround 着色器绘制）。</summary>
		public static void SetGridVisible(bool visible)
		{
		}

		/// <summary>域重载 / 退出 Play Mode 后清理静态状态。</summary>
		public static void ResetStatics()
		{
			s_created = false;
			s_visible = false;
			s_root = null;
			s_camera = null;
		}
	}
}
