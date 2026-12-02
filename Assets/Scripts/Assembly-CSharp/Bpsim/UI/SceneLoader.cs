using System;
using System.Collections.Generic;
using System.IO;
using Bpsim.Levels;
using Bpsim.Mods;
using Bpsim.Parts;
using Bpsim.Workshop;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;

namespace Bpsim.UI
{
	internal class SceneLoader : InterfaceBase
	{
		[SerializeField]
		private Text m_header;

		[SerializeField]
		private InputField m_path;

		[SerializeField]
		private List<Button> m_browseButtons;

		[SerializeField]
		private Dropdown m_loadFormat;

		[SerializeField]
		private Button m_applyButton;

		[SerializeField]
		private Button m_cancelButton;

		[SerializeField]
		private Text m_state;

		private bool m_dirty;
		private bool m_browsing;
		private FileSelection m_selection;
		private string m_selectionText;

		private SceneLoaderMode m_mode;

		private string m_bpsimDataPath;

		private string m_innovationDataPath;

		// 合并后的下半区：与文件读写控件共用同一个 SceneLoader 面板。
		private RectTransform m_visualSection;
		private Text m_visualSceneName;
		private Text m_visualSceneMeta;
		private Text m_visualEmpty;
		private RawImage m_visualPreview;
		private Texture2D m_visualTexture;
		private string m_visualSignature;
		private float m_visualNextRefresh;
		private RectTransform m_transferBar;

		public SceneLoaderMode Mode
		{
			get
			{
				return m_mode;
			}
			set
			{
				if (m_mode != value)
				{
					m_mode = value;
					SetDefaultFormat();
					SetDirty();
				}
			}
		}

		public void SetDirty()
		{
			m_dirty = true;
		}

		private void Awake()
		{
			m_browseButtons[0].onClick.AddListener(Browse);
			m_browseButtons[1].onClick.AddListener(BrowseBpsimData);
			m_browseButtons[2].onClick.AddListener(BrowseInnovationData);
			m_applyButton.onClick.AddListener(Apply);
			m_cancelButton.onClick.AddListener(Cancel);
			EnsureBpirFormatOption();
			SetDefaultFormat();
			string directoryName = GetDefaultDataDirectory();
			m_bpsimDataPath = Path.Combine(directoryName, "bput");
			m_innovationDataPath = Path.Combine(directoryName, "Rovio");
			BuildVisualSection();
			SetDirty();
			RefreshVisualSection(force: true);
		}

		/// <summary>
		/// 存档格式下拉框（prefab 里只有 4 项）。BPIR 与自动识别都是后加的，为了不改动
		/// prefab 的 yaml（手改容易破坏序列化），在运行期补上；重复打开界面也不会重复追加。
		/// </summary>
		private const string BpirFormatLabel = "BPIR 存档 (原版 Innovation Rebuild)";

		private const string AutoFormatLabel = "自动识别 (按文件内容)";

		private void SetDefaultFormat()
		{
			if (m_loadFormat == null) return;
			int automatic = m_loadFormat.options.FindIndex(option => option?.text == AutoFormatLabel);
			m_loadFormat.SetValueWithoutNotify(m_mode == SceneLoaderMode.Read && automatic >= 0 ? automatic : 0);
		}

		private void EnsureBpirFormatOption()
		{
			if (m_loadFormat == null)
			{
				return;
			}
			EnsureFormatOption(BpirFormatLabel);
			EnsureFormatOption(AutoFormatLabel);
		}

		private void EnsureFormatOption(string label)
		{
			foreach (Dropdown.OptionData option in m_loadFormat.options)
			{
				if (option != null && option.text == label)
				{
					return;
				}
			}
			m_loadFormat.options.Add(new Dropdown.OptionData(label));
			m_loadFormat.RefreshShownValue();
		}

		// The data folders are looked for two levels above persistentDataPath
		// (%USERPROFILE%\AppData\LocalLow\<company> on Windows).  That layout does not exist on
		// Android, where persistentDataPath is /storage/emulated/0/Android/data/<pkg>/files and
		// the old string manipulation produced an empty parent ("\bput"), which FileAPI then
		// rejected with "ArgumentException: Invalid path".  Fall back to persistentDataPath so
		// the picker always gets a directory that exists.
		private static string GetDefaultDataDirectory()
		{
			string path = Application.persistentDataPath;
			for (int i = 0; i < 2; i++)
			{
				DirectoryInfo parent = Directory.GetParent(path);
				if (parent == null)
				{
					return Application.persistentDataPath;
				}
				path = parent.FullName;
			}
			return string.IsNullOrEmpty(path) ? Application.persistentDataPath : path;
		}

		private void Update()
		{
			if (m_dirty)
			{
				m_dirty = false;
				switch (m_mode)
				{
				case SceneLoaderMode.Read:
					m_header.text = "加载存档";
					m_transferBar?.gameObject.SetActive(true);
					m_applyButton.transform.Find("Text").GetComponent<Text>().text = "加载";
					break;
				case SceneLoaderMode.Write:
					m_header.text = "保存场景";
					m_transferBar?.gameObject.SetActive(false);
					m_applyButton.transform.Find("Text").GetComponent<Text>().text = "保存";
					break;
				}
			}
			if (m_visualSection != null && Time.unscaledTime >= m_visualNextRefresh)
			{
				m_visualNextRefresh = Time.unscaledTime + 0.5f;
				RefreshVisualSection(force: false);
			}
		}

		private void BuildVisualSection()
		{
			Transform panel = transform.Find("Panel");
			if (panel == null)
			{
				return;
			}

			var panelRect = (RectTransform)panel;
			((RectTransform)transform).sizeDelta = new Vector2(1440f, 660f);
			SetTopRect((RectTransform)m_path.transform.parent, 32f, 76f, 1376f, 120f);
			SetTopRect((RectTransform)m_loadFormat.transform.parent, 32f, 211f, 480f, 120f);
			((RectTransform)m_loadFormat.transform).sizeDelta = new Vector2(480f, 54f);
			SetTopRect((RectTransform)m_path.transform, 0f, 52f, 1214f, 54f);
			SetTopRect((RectTransform)m_browseButtons[0].transform, 1226f, 52f, 150f, 54f);
			SetTopRect((RectTransform)m_browseButtons[1].transform, 1048f, 115f, 155f, 44f);
			SetTopRect((RectTransform)m_browseButtons[2].transform, 1213f, 115f, 163f, 44f);
			m_browseButtons[1].GetComponentInChildren<Text>().text = "BPSim 数据";
			m_browseButtons[2].GetComponentInChildren<Text>().text = "新创数据";
			if (m_path.placeholder is Text placeholder) placeholder.text = "选择或输入存档路径";
			SetTopRect((RectTransform)m_applyButton.transform, 1114f, 574f, 140f, 52f);
			SetTopRect((RectTransform)m_cancelButton.transform, 1268f, 574f, 140f, 52f);
			m_cancelButton.targetGraphic.color = UiTheme.Current.BarButton;
			m_cancelButton.GetComponentInChildren<Text>().color = UiTheme.Current.Text;
			SetTopRect((RectTransform)m_state.transform, 32f, 574f, 1048f, 52f);

			m_transferBar = ModUiKit.Panel(panelRect, Color.clear, 0);
			m_transferBar.GetComponent<Image>().raycastTarget = false;
			SetTopRect(m_transferBar, 32f, 490f, 1376f, 58f);
			CreateTransferButton("导入存档", 0f, ImportSave);
			CreateTransferButton("导出存档", 174f, () => ExportSave(share: false));
			CreateTransferButton("分享存档", 348f, () => ExportSave(share: true));

			GameObject sectionObject = new GameObject("SceneVisualSection", typeof(RectTransform), typeof(Image));
			m_visualSection = (RectTransform)sectionObject.transform;
			m_visualSection.SetParent(panel, worldPositionStays: false);
			m_visualSection.anchorMin = m_visualSection.anchorMax = new Vector2(0f, 1f);
			m_visualSection.pivot = new Vector2(0f, 1f);
			m_visualSection.anchoredPosition = new Vector2(32f, -343f);
			m_visualSection.sizeDelta = new Vector2(1376f, 128f);
			Image sectionImage = sectionObject.GetComponent<Image>();
			sectionImage.color = UiTheme.Current.Shade(0.82f);
			sectionImage.raycastTarget = true;

			m_visualEmpty = CreateVisualText(m_visualSection, "SceneVisualEmpty", "暂无当前场景", 16, TextAnchor.MiddleCenter,
				Vector2.zero, new Vector2(1376f, 128f), UiTheme.Current.TextMuted);

			GameObject cardObject = new GameObject("CurrentSceneCard", typeof(RectTransform), typeof(Image));
			RectTransform card = (RectTransform)cardObject.transform;
			card.SetParent(m_visualSection, worldPositionStays: false);
			card.anchorMin = card.anchorMax = new Vector2(0f, 1f);
			card.pivot = new Vector2(0f, 1f);
			card.anchoredPosition = Vector2.zero;
			card.sizeDelta = new Vector2(1376f, 128f);
			Image cardImage = cardObject.GetComponent<Image>();
			cardImage.color = UiTheme.Current.Shade(1.2f);
			cardImage.raycastTarget = true;

			GameObject previewObject = new GameObject("Preview", typeof(RectTransform), typeof(RawImage));
			RectTransform previewRect = (RectTransform)previewObject.transform;
			previewRect.SetParent(card, worldPositionStays: false);
			previewRect.anchorMin = previewRect.anchorMax = new Vector2(0f, 0.5f);
			previewRect.pivot = new Vector2(0f, 0.5f);
			previewRect.anchoredPosition = new Vector2(18f, 0f);
			previewRect.sizeDelta = new Vector2(168f, 94f);
			m_visualPreview = previewObject.GetComponent<RawImage>();
			m_visualPreview.color = Color.white;
			m_visualPreview.raycastTarget = false;

			m_visualSceneName = CreateVisualText(card, "Name", "当前场景", 24, TextAnchor.MiddleLeft,
				new Vector2(210f, -24f), new Vector2(1100f, 40f), UiTheme.Current.Text);
			m_visualSceneMeta = CreateVisualText(card, "Meta", string.Empty, 18, TextAnchor.MiddleLeft,
				new Vector2(210f, -69f), new Vector2(1100f, 32f), UiTheme.Current.TextMuted);
		}

		private static void SetTopRect(RectTransform rect, float x, float y, float width, float height)
		{
			rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
			rect.anchoredPosition = new Vector2(x, -y);
			rect.sizeDelta = new Vector2(width, height);
		}

		private void CreateTransferButton(string label, float x, Action action)
		{
			Button button = ModUiKit.Button(m_transferBar, label, UiTheme.Current.BarButton, action, 22);
			SetTopRect((RectTransform)button.transform, x, 0f, 160f, 52f);
		}

		private async void ImportSave()
		{
			if (m_browsing) return;
			m_browsing = true;
			try
			{
				using FileSelection selection = await FileAPI.OpenFile(null);
				if (this == null || selection == null) return;
				WorkshopSaveTransfer.Import(selection.Path);
				Close();
			}
			catch (Exception ex) { if (this != null) m_state.text = "导入失败 · " + ex.Message; }
			finally { m_browsing = false; }
		}

		private async void ExportSave(bool share)
		{
			if (m_browsing) return;
			m_browsing = true;
			try
			{
				string name = PartManager.Instance?.ActiveScene?.SceneName;
				byte[] bytes = WorkshopSaveTransfer.ExportCurrent(name);
				string fileName = WorkshopSaveTransfer.SafeName(name) + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".zip";
				bool saved = await FileAPI.SaveArchive(fileName, bytes, share);
				if (saved && this != null) m_state.text = share ? "存档已准备分享" : "存档已导出";
			}
			catch (Exception ex) { if (this != null) m_state.text = "存档打包失败 · " + ex.Message; }
			finally { m_browsing = false; }
		}

		private Text CreateVisualText(Transform parent, string name, string value, int size, TextAnchor alignment,
			Vector2 position, Vector2 dimensions, Color color)
		{
			GameObject textObject = new GameObject(name, typeof(RectTransform), typeof(Text));
			RectTransform rect = (RectTransform)textObject.transform;
			rect.SetParent(parent, worldPositionStays: false);
			rect.anchorMin = rect.anchorMax = new Vector2(0f, 1f);
			rect.pivot = new Vector2(0f, 1f);
			rect.anchoredPosition = position;
			rect.sizeDelta = dimensions;
			Text text = textObject.GetComponent<Text>();
			text.font = m_header != null ? m_header.font : Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
			text.fontSize = size;
			text.color = color;
			text.alignment = alignment;
			text.text = value;
			text.raycastTarget = false;
			text.horizontalOverflow = HorizontalWrapMode.Wrap;
			text.verticalOverflow = VerticalWrapMode.Overflow;
			return text;
		}

		private void RefreshVisualSection(bool force)
		{
			if (m_visualSection == null || PartManager.Instance == null)
			{
				return;
			}
			PartScene scene = PartManager.Instance.HasActiveScene() ? PartManager.Instance.ActiveScene : null;
			string sceneName = scene == null ? string.Empty : scene.SceneID + "|" + scene.SceneName + "|" + scene.Unmanaged.Parts.Length;
			string signature = sceneName + "|" + LevelSession.ScenePath;
			if (!force && signature == m_visualSignature)
			{
				return;
			}
			m_visualSignature = signature;
			bool hasScene = scene != null;
			if (m_visualEmpty != null) m_visualEmpty.gameObject.SetActive(!hasScene);
			if (m_visualSceneName != null) m_visualSceneName.gameObject.SetActive(hasScene);
			if (m_visualSceneMeta != null) m_visualSceneMeta.gameObject.SetActive(hasScene);
			if (m_visualPreview != null) m_visualPreview.gameObject.SetActive(hasScene);
			Transform card = m_visualSection.Find("CurrentSceneCard");
			if (card != null) card.gameObject.SetActive(hasScene);
			if (!hasScene)
			{
				ReleaseVisualTexture();
				return;
			}

			string name = string.IsNullOrEmpty(scene.SceneName) ? "当前场景" : scene.SceneName;
			if (m_visualSceneName != null) m_visualSceneName.text = name;
			string path = LevelSession.ScenePath;
			string file = string.IsNullOrEmpty(path) ? "（未保存）" : Path.GetFileName(path);
			if (m_visualSceneMeta != null) m_visualSceneMeta.text = scene.Unmanaged.Parts.Length + " 部件 · " + file;
			if (m_visualPreview != null)
			{
				ReleaseVisualTexture();
				if (SceneCamera.Instance != null && SceneCamera.Instance.Camera != null)
				{
					try
					{
						m_visualTexture = Screenshot.Capture(SceneCamera.Instance.Camera, 336, 188);
						m_visualPreview.texture = m_visualTexture;
					}
					catch (Exception ex)
					{
						Debug.LogException(ex);
					}
				}
			}
		}

		private void ReleaseVisualTexture()
		{
			if (m_visualTexture != null)
			{
				UnityEngine.Object.Destroy(m_visualTexture);
				m_visualTexture = null;
			}
			if (m_visualPreview != null)
			{
				m_visualPreview.texture = null;
			}
		}

		private void Browse()
		{
			BrowseAsync(null).Forget();
		}

		private void BrowseBpsimData()
		{
			BrowseAsync(m_bpsimDataPath).Forget();
		}

		private void BrowseInnovationData()
		{
			BrowseAsync(m_innovationDataPath).Forget();
		}

		private async UniTask BrowseAsync(string initialDirectory)
		{
			if (m_browsing) return;
#if UNITY_ANDROID && !UNITY_EDITOR
			if (m_mode == SceneLoaderMode.Write)
			{
				await ExportScene(SelectedFormat);
				return;
			}
#endif
			m_browsing = true;
			try
			{
				if (m_mode == SceneLoaderMode.Write)
				{
					string path = await FileAPI.CreateFile(initialDirectory);
					if (this != null && !string.IsNullOrEmpty(path)) m_path.text = path;
					return;
				}
				FileSelection selected = await FileAPI.OpenFile(initialDirectory, keepForSession: true);
				if (selected == null) return;
				if (this == null)
				{
					selected.Dispose();
					return;
				}
				m_selection?.Dispose();
				m_selection = selected;
#if UNITY_ANDROID && !UNITY_EDITOR
				m_selectionText = Path.GetFileName(selected.Path);
#else
				m_selectionText = selected.Path;
#endif
				m_path.text = m_selectionText;
				m_state.text = string.Empty;
			}
			catch (Exception ex)
			{
				Debug.LogException(ex);
				if (this != null) m_state.text = "无法选择文件：" + ex.Message;
			}
			finally { m_browsing = false; }
		}

		private SchematicsFormat SelectedFormat => m_loadFormat.value switch
		{
			0 => SchematicsFormat.Csv,
			1 => SchematicsFormat.Json,
			2 => SchematicsFormat.EncryptedXml,
			3 => SchematicsFormat.Xml,
			4 => SchematicsFormat.BpirCsv,
			5 => SchematicsFormat.Auto,
			_ => SchematicsFormat.None,
		};

		private void Apply()
		{
			if (m_browsing) return;
			string text = m_path.text;
			bool hasSelection = m_selection != null && text == m_selectionText;
			SchematicsFormat format = SelectedFormat;
			// 保存必须先落到具体格式：Auto 只有内容可嗅探，写盘时没有内容可看。
			// 这里拦住并留在对话框里，比让 CreateLoader 抛 InvalidOperationException 友好。
			if (m_mode == SceneLoaderMode.Write && format == SchematicsFormat.Auto)
			{
				m_state.text = "<color=#FFD080>保存需要先选一个具体格式（自动识别只用于读取）</color>";
				return;
			}
#if UNITY_ANDROID && !UNITY_EDITOR
			if (m_mode == SceneLoaderMode.Write && (string.IsNullOrWhiteSpace(text) || hasSelection))
			{
				ExportScene(format).Forget();
				return;
			}
#endif
			Exception ex = null;
			try
			{
				switch (m_mode)
				{
				case SceneLoaderMode.Read:
					LoadFromPath(hasSelection ? m_selection.Path : text, format);
					if (hasSelection && string.Equals(LevelSession.ScenePath, Path.GetFullPath(m_selection.Path), StringComparison.Ordinal))
						m_selection.Keep();
					break;
				case SceneLoaderMode.Write:
					Save(text, format);
					break;
				}
			}
			catch (Exception ex2)
			{
				Debug.LogException(ex2);
				ex = ex2;
			}
			if (ex == null)
			{
				m_state.text = string.Empty;
				Close();
			}
			else
			{
				m_state.text = $"<color=#FF8080>ERROR: {ex.GetType()}</color>";
			}
		}

#if UNITY_ANDROID && !UNITY_EDITOR
		private async UniTask ExportScene(SchematicsFormat format)
		{
			if (!PartManager.Instance.HasActiveScene())
			{
				m_state.text = "没有可保存的场景。";
				return;
			}
			string extension;
			string mimeType;
			switch (format)
			{
				case SchematicsFormat.Csv:
				case SchematicsFormat.BpirCsv:
					extension = ".csv";
					mimeType = "text/csv";
					break;
				case SchematicsFormat.Json:
					extension = ".json";
					mimeType = "application/json";
					break;
				case SchematicsFormat.Xml:
					extension = ".xml";
					mimeType = "text/xml";
					break;
				case SchematicsFormat.EncryptedXml:
					extension = ".bytes";
					mimeType = "application/octet-stream";
					break;
				default:
					m_state.text = "保存需要先选一个具体格式。";
					return;
			}
			string name = PartManager.Instance.ActiveScene.SceneName.Replace('/', '_').Replace('\\', '_');
			if (string.IsNullOrWhiteSpace(name)) name = "Bpsim-Scene";
			m_browsing = true;
			try
			{
				if (await FileAPI.ExportFile(name + extension, mimeType, path => Save(path, format)) && this != null) Close();
			}
			catch (Exception ex)
			{
				Debug.LogException(ex);
				if (this != null) m_state.text = "保存失败：" + ex.Message;
			}
			finally { m_browsing = false; }
		}
#endif

		/// <summary>
		/// Loads <paramref name="path"/> into a new scene and records it as the session's
		/// scene, so the next launch can put it back. A blank path creates an empty scene.
		/// </summary>
		/// <remarks>
		/// A loaded blueprint always lands on the super-flat ground: the player asked for
		/// 「加载存档」, so the result has to be a fresh buildable scene they can drop the
		/// contraption onto — not a scene floating in a void with whatever level terrain
		/// happened to be active. The blank path below produces the same kind of scene, which
		/// is why both branches call <c>LoadEmptyScene/LoadScene(..., flatGround: true)</c>.
		/// </remarks>
		internal static void LoadFromPath(string path, SchematicsFormat format)
		{
			if (string.IsNullOrWhiteSpace(path))
			{
				PartManager.Instance.LoadEmptyScene("Empty", flatGround: true);
				return;
			}
			if (WorkshopSaveTransfer.IsArchive(path))
			{
				WorkshopSaveTransfer.Import(path);
				return;
			}
			LoadSaveFile(path, format);
		}

		internal static void LoadSaveFile(string path, SchematicsFormat format)
		{
			if (!LevelSession.LoadSceneFile(path, format, out string error))
				throw new InvalidDataException(error);
		}

		private void Save(string path, SchematicsFormat format)
		{
			if (PartManager.Instance.HasActiveScene())
			{
				using (FileStream stream = new FileStream(path, FileMode.Create, FileAccess.Write))
				{
					int sceneID = PartManager.Instance.ActiveScene.SceneID;
					PartManager.Instance.SaveScene(stream, sceneID, format);
				}
			}
		}

		private void Cancel()
		{
			Close();
		}

		private new void Close()
		{
			UnityEngine.Object.Destroy(base.gameObject);
		}

		private void OnDestroy()
		{
			m_selection?.Dispose();
			ReleaseVisualTexture();
		}
	}
}
