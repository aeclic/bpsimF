using System;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;

namespace Bpsim.Parts
{
	public class PartScene : MonoBehaviour
	{
		private const string TiledGridShaderResource = "Bpsim/TiledGrid";

		// Unity 9-slice Tiled Continuous generates 4 vertices per tile and caps at 65535 vertices (16383 tiles).
		// Kept strictly below the limit for the fallback path if the tiled shader is unavailable.
		private const float MaxSafeTiledCells = 15000f;

		private const float FineGridTileSize = 1f;

		private const float LargeGridTileSize = 50f;

		private static readonly int s_tileSizeId = Shader.PropertyToID("_TileSize");

		private static readonly int s_tileOffsetId = Shader.PropertyToID("_TileOffset");

		private static Material s_gridMaterial;

		private static Material s_largeGridMaterial;

		[SerializeField]
		private GameObject m_grid;

		[SerializeField]
		private GameObject m_largeGrid;

		private SpriteRenderer m_gridRenderer;

		private SpriteRenderer m_largeGridRenderer;

		private Transform m_selectionTransform;

		private Vector2 m_gridSize;

		private bool m_useGpuGrid;

		private bool m_initialized;

		private bool m_gridEnabled;

		/// <summary>
		/// 无网格建造开关（与 BPRC 的 <c>NoGridMode</c> 对应）：开启后单击放置不再吸附格心，
		/// 而是把光标相对格心的偏移记进部件的 <see cref="PartFreeTransform" />。
		/// 只影响建造期表现，不改变网格占用表。
		/// </summary>
		private bool m_gridlessEnabled;

		private int m_id;

		private string m_name;

		private World m_world;

		private PartSceneState m_state;

		private Reference<PartSceneUnmanaged> m_unmanaged;

		public int SceneID => m_id;

		public PartSceneState State => m_state;

		public ref PartSceneUnmanaged Unmanaged => ref m_unmanaged.Value;

		public Reference<PartSceneUnmanaged> UnmanagedRef => m_unmanaged;

		internal PartSceneSystem System => m_world.GetOrCreateSystemManaged<PartSceneSystem>();

		public string SceneName
		{
			get
			{
				return m_name;
			}
			set
			{
				m_name = value;
			}
		}

		public bool GridEnabled
		{
			get
			{
				return m_gridEnabled;
			}
			set
			{
				m_gridEnabled = value;
				SetGridEnabled();
			}
		}

		/// <summary>无网格建造：放置时按光标位置记录自由偏移（见 <see cref="PartFreeTransform" />）。</summary>
		public bool GridlessEnabled
		{
			get
			{
				return m_gridlessEnabled;
			}
			set
			{
				m_gridlessEnabled = value;
				SetGridEnabled();
			}
		}

		/// <summary>
		/// 网格当前是否真的画在屏幕上。工具栏那颗按钮是三态的
		/// （显示+吸附 / 隐藏 / 自由放置），三态都由
		/// <see cref="GridEnabled" /> 与 <see cref="GridlessEnabled" /> 两个开关合成，
		/// 这里就是唯一的那条合成规则 —— UI 显示的状态必须从这里读，不要各自按单个开关猜。
		/// </summary>
		public bool GridVisible => m_gridEnabled && !m_gridlessEnabled;

		/// <summary>
		/// 网格平面中心的世界 X/Y。网格按 50 单位吸附跟随相机，背景锚在这里就会和网格一起走，
		/// 而不是跟着相机连续平移。
		/// </summary>
		internal Vector2 GridAnchor
		{
			get
			{
				GameObject grid = (m_grid != null) ? m_grid : m_largeGrid;
				if (grid != null)
				{
					Vector3 position = grid.transform.position;
					return new Vector2(position.x, position.y);
				}
				return Vector2.zero;
			}
		}

		/// <summary>
		/// 网格 SpriteRenderer 所在的世界 z。自定义背景要「贴在网格平面后面」，
		/// 必须比这个值更远（相机在 -Z 方向看向 +Z，越大的 z 越远），
		/// 否则会画在部件和网格上面，看起来像浮在半空的贴纸。
		/// </summary>
		internal float GridPlaneZ
		{
			get
			{
				if (m_grid != null)
				{
					return m_grid.transform.position.z;
				}
				if (m_largeGrid != null)
				{
					return m_largeGrid.transform.position.z;
				}
				return 5f;
			}
		}

		public void Initialize(int id, World world)
		{
			m_id = id;
			m_world = world;
			m_state = new PartSceneState();
			m_unmanaged = Reference<PartSceneUnmanaged>.Allocate(Allocator.Persistent);
			m_unmanaged.Value.Initialize(id, world.Unmanaged);
			m_initialized = true;
		}

		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
		private static void ResetGridMaterials()
		{
			s_gridMaterial = null;
			s_largeGridMaterial = null;
		}

		private static bool EnsureGridMaterials()
		{
			if (s_gridMaterial != null && s_largeGridMaterial != null)
			{
				return true;
			}
			Shader shader = Resources.Load<Shader>(TiledGridShaderResource);
			if (shader == null)
			{
				return false;
			}
			if (s_gridMaterial == null)
			{
				s_gridMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
				s_gridMaterial.SetFloat(s_tileSizeId, FineGridTileSize);
				s_gridMaterial.SetVector(s_tileOffsetId, new Vector4(0.5f, 0.5f, 0f, 0f));
			}
			if (s_largeGridMaterial == null)
			{
				s_largeGridMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
				s_largeGridMaterial.SetFloat(s_tileSizeId, LargeGridTileSize);
				s_largeGridMaterial.SetVector(s_tileOffsetId, new Vector4(0.5f, 0.5f, 0f, 0f));
			}
			return true;
		}

		private static Vector2 GetSpriteLocalSize(SpriteRenderer renderer, Vector2 fallback)
		{
			if (renderer != null && renderer.sprite != null)
			{
				Vector3 size = renderer.sprite.bounds.size;
				if (size.x > 0.0001f && size.y > 0.0001f)
				{
					return new Vector2(size.x, size.y);
				}
			}
			return fallback;
		}

		private static void ConfigureGpuGridRenderer(SpriteRenderer renderer, Material material)
		{
			if (renderer == null)
			{
				return;
			}
			renderer.drawMode = SpriteDrawMode.Simple;
			renderer.sharedMaterial = material;
		}

		private void Awake()
		{
			m_gridEnabled = true;
			m_gridRenderer = (m_grid != null) ? m_grid.GetComponent<SpriteRenderer>() : null;
			m_largeGridRenderer = (m_largeGrid != null) ? m_largeGrid.GetComponent<SpriteRenderer>() : null;
			m_selectionTransform = base.transform.Find("Selection");
			m_gridSize = (m_gridRenderer != null) ? m_gridRenderer.size : new Vector2(50f, 50f);
			m_useGpuGrid = EnsureGridMaterials();
			if (m_useGpuGrid)
			{
				ConfigureGpuGridRenderer(m_gridRenderer, s_gridMaterial);
				ConfigureGpuGridRenderer(m_largeGridRenderer, s_largeGridMaterial);
			}
		}

		private void Update()
		{
		}

		private void LateUpdate()
		{
			SceneCamera sceneCamera = SceneCamera.Instance;
			Camera camera = (sceneCamera != null) ? sceneCamera.Camera : null;
			if (camera != null)
			{
				Vector3 position = sceneCamera.transform.position;
				float ortho = camera.orthographicSize;
				float aspect = camera.aspect;
				bool validView = float.IsFinite(position.x) && float.IsFinite(position.y)
					&& float.IsFinite(ortho) && ortho > 0f
					&& float.IsFinite(aspect) && aspect > 0f;
				if (validView)
				{
					if (m_useGpuGrid)
					{
						float viewHeight = 2f * ortho;
						float viewWidth = viewHeight * aspect;
						if (m_grid != null && m_gridRenderer != null)
						{
							Vector2 spriteSize = GetSpriteLocalSize(m_gridRenderer, Vector2.one);
							Vector3 nextPos = new Vector3(Mathf.Round(position.x), Mathf.Round(position.y), m_grid.transform.position.z);
							Vector3 nextScale = new Vector3((viewWidth + 4f) / spriteSize.x, (viewHeight + 4f) / spriteSize.y, 1f);
							if (m_grid.transform.position != nextPos)
							{
								m_grid.transform.position = nextPos;
							}
							if (m_grid.transform.localScale != nextScale)
							{
								m_grid.transform.localScale = nextScale;
							}
						}
						if (m_largeGrid != null && m_largeGridRenderer != null)
						{
							Vector2 spriteSize = GetSpriteLocalSize(m_largeGridRenderer, new Vector2(10f, 10f));
							Vector3 nextPos = new Vector3(Round(position.x, -0.5f, 50f), Round(position.y, -0.5f, 50f), m_largeGrid.transform.position.z);
							// Add 60 world units margin so the 50-unit snap offset (+-25) never leaves gaps at screen edges.
							Vector3 nextScale = new Vector3((viewWidth + 60f) / spriteSize.x, (viewHeight + 60f) / spriteSize.y, 1f);
							if (m_largeGrid.transform.position != nextPos)
							{
								m_largeGrid.transform.position = nextPos;
							}
							if (m_largeGrid.transform.localScale != nextScale)
							{
								m_largeGrid.transform.localScale = nextScale;
							}
						}
					}
					else
					{
						bool useFlatGround = m_state != null && m_state.UseFlatGround;
						if (m_grid != null && m_gridRenderer != null)
						{
							if (useFlatGround && GridVisible && ortho < 50f)
							{
								float height = 2f * ortho;
								Vector2 size = ClampSafeTiledSize(new Vector2(GridCoverage(height * aspect), GridCoverage(height)));
								if (m_gridRenderer.size != size)
								{
									m_gridRenderer.size = size;
								}
								m_grid.transform.position = new Vector3(Mathf.Round(position.x), Mathf.Round(position.y), m_grid.transform.position.z);
							}
							else
							{
								Vector2 safeDefault = ClampSafeTiledSize(m_gridSize);
								if (m_gridRenderer.size != safeDefault)
								{
									m_gridRenderer.size = safeDefault;
								}
								m_grid.transform.position = new Vector3(Round(position.x, 24.5f, 50f), Round(position.y, 24.5f, 50f), m_grid.transform.position.z);
							}
						}
						if (m_largeGrid != null)
						{
							m_largeGrid.transform.position = new Vector3(Round(position.x, -0.5f, 50f), Round(position.y, -0.5f, 50f), m_largeGrid.transform.position.z);
						}
					}
				}
			}
			SetGridEnabled();
			if (m_selectionTransform != null && m_state != null)
			{
				m_selectionTransform.gameObject.SetActive(m_state.HasSelection);
				if (m_state.HasSelection)
				{
					RectInt selection = m_state.Selection;
					m_selectionTransform.position = new Vector3((float)selection.xMin + 0.5f * ((float)selection.width - 1f), (float)selection.yMin + 0.5f * ((float)selection.height - 1f), m_selectionTransform.position.z);
					m_selectionTransform.localScale = new Vector3(selection.width, selection.height, 1f);
				}
			}
		}

		private void OnDestroy()
		{
			if (!m_initialized)
			{
				return;
			}
			m_initialized = false;
			if (m_world != null && m_world.IsCreated)
			{
				m_unmanaged.Value.OnDestroy();
			}
			m_unmanaged.Value.Dispose();
			Reference<PartSceneUnmanaged>.Free(m_unmanaged, Allocator.Persistent);
		}

		private void SetGridEnabled()
		{
			SceneCamera sceneCamera = SceneCamera.Instance;
			Camera camera = (sceneCamera != null) ? sceneCamera.Camera : null;
			if (camera == null)
			{
				return;
			}
			bool gridVisible = GridVisible;
			float orthographicSize = camera.orthographicSize;
			bool useFlatGround = m_state != null && m_state.UseFlatGround;
			if (m_grid != null)
			{
				bool showGrid = gridVisible && orthographicSize < 50f;
				if (m_grid.activeSelf != showGrid)
				{
					m_grid.SetActive(showGrid);
				}
			}
			if (m_largeGrid != null)
			{
				bool showLargeGrid = gridVisible && (!useFlatGround || orthographicSize >= 50f);
				if (m_largeGrid.activeSelf != showLargeGrid)
				{
					m_largeGrid.SetActive(showLargeGrid);
				}
			}
		}

		// Odd dimensions put the centre of each tile at an integer coordinate.
		private static float GridCoverage(float span) => 2f * Mathf.Ceil(span * 0.5f) + 3f;

		private static Vector2 ClampSafeTiledSize(Vector2 size)
		{
			float w = Mathf.Max(1f, float.IsFinite(size.x) ? size.x : 1f);
			float h = Mathf.Max(1f, float.IsFinite(size.y) ? size.y : 1f);
			float area = w * h;
			if (area > MaxSafeTiledCells)
			{
				float scale = Mathf.Sqrt(MaxSafeTiledCells / area);
				w = Mathf.Max(1f, 2f * Mathf.Floor(w * scale * 0.5f) - 1f);
				h = Mathf.Max(1f, 2f * Mathf.Floor(h * scale * 0.5f) - 1f);
			}
			return new Vector2(w, h);
		}

		private static float Round(float value, float offset, float scale)
		{
			return MathF.Round((value - offset) / scale) * scale + offset;
		}
	}
}
