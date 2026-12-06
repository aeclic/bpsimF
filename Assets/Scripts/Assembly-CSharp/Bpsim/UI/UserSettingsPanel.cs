using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Bpsim.Background;
using Bpsim.ComponentModel;
using Bpsim.Updates;
using UnityEngine;
using UnityEngine.UI;

namespace Bpsim.UI
{
	internal class UserSettingsPanel : InterfaceBase
	{
		[SerializeField]
		private GameObject m_content;

		[SerializeField]
		private GameObject m_buttonGroup;

		[SerializeField]
		private Button m_resetButton;

		[SerializeField]
		private Button m_closeButton;

		[SerializeField]
		private GameObject m_toggleTemplate;

		[SerializeField]
		private GameObject m_inputFieldTemplate;

		[SerializeField]
		private GameObject m_dropdownTemplate;

		private List<GameObject> m_settingItems;

		private DependencyProxy<SimulationSettings> m_simulationSettingsProxy;

		private DependencyProxy<ButtonSettings> m_buttonSettingsProxy;

		private DependencyProxy<InteractionSettings> m_interactionSettingsProxy;

		// ---- 自定义背景 ----

		private DependencyProxy<CustomBackgroundSettings> m_backgroundProxy;

		private InputField m_backgroundProgressField;

		private Slider m_backgroundProgressSlider;

		private Text m_backgroundStatusText;

		private bool m_backgroundFillApplied;

		private float m_backgroundStashedScaleX = 1f;

		private float m_backgroundStashedScaleY = 1f;

		private bool m_backgroundDirty;

		// ---- 自定义背景抽屉 ----

		/// <summary>抽屉展开/收起的动画时长（秒）。用 unscaledTime 推进，暂停时也能播完。</summary>
		private const float DrawerAnimationDuration = 0.22f;

		/// <summary>收起时箭头的 Z 旋转角度：▾ 顺时针转 90° 变成 ▸。</summary>
		private const float DrawerArrowClosedAngle = 90f;

		/// <summary>
		/// 抽屉里的小号行高：常规行是 90，抽屉里的从属选项压到 72，
		/// 和保持原尺寸的标题行拉开层次（参考视频里标题大、内容行细）。
		/// </summary>
		private const float DrawerRowHeight = 72f;

		/// <summary>小号行的等比缩放 0.8 = 72 / 90：行板、字号、开关、输入框一起缩，视觉高度正好等于分配的行高。</summary>
		private const float DrawerRowScale = DrawerRowHeight / 90f;

		private GameObject m_backgroundDrawer;

		private RectTransform m_backgroundDrawerRect;

		private Text m_backgroundDrawerArrow;

		private RectTransform m_backgroundDrawerArrowRect;

		/// <summary>箭头当前角度。动画被打断（连点）时从这里接着转，不会跳回原来的角度。</summary>
		private float m_backgroundDrawerArrowAngle;

		private float m_backgroundDrawerAnimationTime;

		private float m_backgroundDrawerAnimationFromHeight;

		private float m_backgroundDrawerAnimationToHeight;

		private float m_backgroundDrawerAnimationFromAngle;

		private float m_backgroundDrawerAnimationToAngle;

		private bool m_backgroundDrawerAnimating;

		private Transform m_rowParent;

		/// <summary>新行挂到哪个容器：抽屉打开时是抽屉，平时是面板 Content。</summary>
		private Transform RowParent
		{
			get
			{
				return (m_rowParent != null) ? m_rowParent : m_content.transform;
			}
		}

		// ---- 帧率上限快捷预设 ----

		private static readonly int[] s_frameRatePresetValues = new int[] { 30, 60, 90, 120, 144, 240, 0 };

		private static readonly string[] s_frameRatePresetLabels = new string[]
		{
			"30 FPS", "60 FPS", "90 FPS", "120 FPS", "144 FPS", "240 FPS", "无限制", "自定义"
		};

		private Dropdown m_frameRatePresetDropdown;

		private bool m_syncingFrameRatePreset;

		// ---- Debug 控制台 ----

		private DependencyProxy<DebugConsoleSettings> m_debugConsoleProxy;

		// ---- 界面配色 ----

		private readonly List<GameObject> m_swatchMarks = new List<GameObject>();

		private readonly List<string> m_swatchIds = new List<string>();

		private void Start()
		{
			Bind();
			UiTheme.Changed += OnThemeChanged;
		}

		private void OnThemeChanged(UiPalette palette)
		{
			RefreshSwatchSelection();
		}

		private void Update()
		{
			UpdateBackgroundDrawerAnimation();
			UpdateBackgroundPlayback();
			if (m_backgroundDirty)
			{
				m_backgroundDirty = false;
				UserSettings.Save();
			}
		}

		private void Bind()
		{
			m_closeButton.onClick.AddListener(Close);
			m_resetButton.onClick.AddListener(Reset);
			m_settingItems = new List<GameObject>();
			m_simulationSettingsProxy = new DependencyProxy<SimulationSettings>(UserSettings.Instance.SimulationSettings);
			AddSettingItems(m_simulationSettingsProxy);
			m_buttonSettingsProxy = new DependencyProxy<ButtonSettings>(UserSettings.Instance.ButtonSettings);
			AddSectionHeader("按键系统设置");
			AddSettingItems(m_buttonSettingsProxy);
			m_interactionSettingsProxy = new DependencyProxy<InteractionSettings>(UserSettings.Instance.InteractionSettings);
			AddSettingItems(m_interactionSettingsProxy);
			BindFrameRatePresetRow();
			BindCustomBackground();
			BindModSection();
			BindDebugConsoleSection();
			BuildPalettePicker();
			UiThemeApplicator.ApplyTo(gameObject);
		}

		/// <summary>
		/// 帧率上限快捷下拉（30/60/90/120/144/240/无限制/自定义），与 TargetFrameRate 输入框双向同步。
		/// </summary>
		private void BindFrameRatePresetRow()
		{
			InteractionSettings settings = UserSettings.Instance?.InteractionSettings;
			if (settings == null || m_dropdownTemplate == null)
			{
				return;
			}
			GameObject row = UnityEngine.Object.Instantiate(m_dropdownTemplate);
			row.SetActive(value: true);
			row.transform.SetParent(RowParent, worldPositionStays: false);
			row.transform.Find("Name").GetComponent<Text>().text = "帧率上限预设";
			Dropdown dropdown = row.transform.Find("Value").GetComponent<Dropdown>();
			dropdown.options = new List<Dropdown.OptionData>(s_frameRatePresetLabels.Length);
			for (int i = 0; i < s_frameRatePresetLabels.Length; i++)
			{
				dropdown.options.Add(new Dropdown.OptionData(s_frameRatePresetLabels[i]));
			}
			m_frameRatePresetDropdown = dropdown;
			SyncFrameRatePresetDropdown(settings.TargetFrameRate);
			dropdown.onValueChanged.AddListener(OnFrameRatePresetChanged);
			settings.PropertyChanged += OnInteractionSettingChanged;
			m_settingItems.Add(row);
		}

		private void OnFrameRatePresetChanged(int index)
		{
			if (m_syncingFrameRatePreset || index < 0 || index >= s_frameRatePresetValues.Length)
			{
				return;
			}
			InteractionSettings settings = UserSettings.Instance?.InteractionSettings;
			if (settings != null)
			{
				settings.TargetFrameRate = s_frameRatePresetValues[index];
			}
		}

		private void OnInteractionSettingChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
		{
			if (e == null || e.PropertyName == nameof(InteractionSettings.TargetFrameRate))
			{
				InteractionSettings settings = UserSettings.Instance?.InteractionSettings;
				if (settings != null)
				{
					SyncFrameRatePresetDropdown(settings.TargetFrameRate);
				}
			}
		}

		private void SyncFrameRatePresetDropdown(int targetFrameRate)
		{
			if (m_frameRatePresetDropdown == null)
			{
				return;
			}
			int match = s_frameRatePresetValues.Length; // "自定义"
			int normalized = targetFrameRate <= 0 ? 0 : targetFrameRate;
			for (int i = 0; i < s_frameRatePresetValues.Length; i++)
			{
				if (s_frameRatePresetValues[i] == normalized)
				{
					match = i;
					break;
				}
			}
			m_syncingFrameRatePreset = true;
			m_frameRatePresetDropdown.SetValueWithoutNotify(match);
			m_frameRatePresetDropdown.RefreshShownValue();
			m_syncingFrameRatePreset = false;
		}

		/// <summary>
		/// Mod 分组：一个「打开 Mod 管理器」按钮，放在设置里，玩家不必知道 F10 快捷键。
		/// </summary>
		private void BindModSection()
		{
			AddSectionHeader("Mod");
			AddButton("打开 Mod 管理器", OpenModManager);
			AddButton("检查游戏更新", CheckGameUpdate);
		}

		private void OpenModManager()
		{
			Bpsim.Mods.ModManagerUI.Open();
		}

		private void CheckGameUpdate()
		{
			BpsimUpdater.Check(Bpsim.Mods.ModManager.Ensure(), (update, error) =>
			{
				if (update == null)
				{
					Bpsim.Mods.ModManager.Ensure().Toast(error ?? "更新检查失败");
					return;
				}
				if (!update.HasUpdate)
				{
					Bpsim.Mods.ModManager.Ensure().Toast("当前已是最新版本 v" + update.Version);
					return;
				}
				Bpsim.Mods.ModManagerUI.ShowBpsimUpdate(update);
			});
			Bpsim.Mods.ModManager.Ensure().Toast("正在检查游戏更新");
		}

		/// <summary>
		/// Debug 控制台分组：一个开关，决定整个控制台组件存不存在。
		/// </summary>
		/// <remarks>
		/// 用显式的中文标题行而不是 <see cref="AddSettingItems{T}"/> 的自动行，因为自动行会把属性名
		/// （<c>Enabled</c>）直接当标题显示，看不出这是哪个功能的开关。
		/// </remarks>
		private void BindDebugConsoleSection()
		{
			DebugConsoleSettings settings = UserSettings.Instance.DebugConsole;
			if (settings == null)
			{
				return;
			}
			m_debugConsoleProxy = new DependencyProxy<DebugConsoleSettings>(settings);
			AddSectionHeader("调试");
			DependencyProperty<bool> property = m_debugConsoleProxy.GetProperty<bool>("Enabled");
			GameObject row = UnityEngine.Object.Instantiate(m_toggleTemplate);
			row.transform.Find("Value").GetComponent<ToggleSwitch>().Bind(property);
			row.SetActive(value: true);
			row.transform.SetParent(RowParent, worldPositionStays: false);
			CompactDrawerRow(row);
			row.transform.Find("Name").GetComponent<Text>().text = "启用 debug 控制台";
			m_settingItems.Add(row);
		}

		private void AddSettingItems<T>(DependencyProxy<T> proxy) where T : ObservableObject
		{
			foreach (KeyValuePair<string, DependencyProperty> item in proxy.Properties)
			{
				DependencyProperty value = item.Value;
				GameObject gameObject;
				if (value is DependencyProperty<bool> property)
				{
					gameObject = UnityEngine.Object.Instantiate(m_toggleTemplate);
					gameObject.transform.Find("Value").GetComponent<ToggleSwitch>().Bind(property);
				}
				else if (value.PropertyType.IsEnum)
				{
					gameObject = UnityEngine.Object.Instantiate(m_dropdownTemplate);
					Dropdown component = gameObject.transform.Find("Value").GetComponent<Dropdown>();
					string[] names = Enum.GetNames(value.PropertyType);
					component.options = new List<Dropdown.OptionData>(names.Length);
					string[] array = names;
					foreach (string text in array)
					{
						component.options.Add(new Dropdown.OptionData(text));
					}
					typeof(Binding).GetMethod("Bind", new Type[2]
					{
						typeof(Dropdown),
						typeof(DependencyProperty<>).MakeGenericType(Type.MakeGenericMethodParameter(0))
					}).MakeGenericMethod(value.PropertyType).Invoke(this, new object[2] { component, value });
				}
				else
				{
					gameObject = UnityEngine.Object.Instantiate(m_inputFieldTemplate);
					InputField component2 = gameObject.transform.Find("Value").GetComponent<InputField>();
					typeof(Binding).GetMethod("Bind", new Type[2]
					{
						typeof(InputField),
						typeof(DependencyProperty<>).MakeGenericType(Type.MakeGenericMethodParameter(0))
					}).MakeGenericMethod(value.PropertyType).Invoke(this, new object[2] { component2, value });
				}
				gameObject.SetActive(value: true);
				gameObject.transform.SetParent(RowParent, worldPositionStays: false);
				gameObject.transform.Find("Name").GetComponent<Text>().text = item.Key switch
				{
					"ContinuousPlacement" => "长按连续放置",
					"LevelGridSize" => "关卡网格大小（0.25–4，重载关卡生效）",
					"TargetFrameRate" => "帧率上限（0 = 不设限制）",
					"BpleLightSystem" => "BPLE 实体光（光柱 / 光盾 / 光箱）",
					"BpleSpecialUmbrellas" => "BPLE 特殊雨伞功能",
					"StableHingePlate" => "稳定化铰链板",
					"CanHingePlateConnectComponents" => "铰链板可连通载具",
					"BpleSeparatedLightButtons" => "灯光按方向和连通块分组",
					"BpleDarkness" => "BPLE 夜景照明与夜视",
					"BpleLightReaction" => "实体光反作用力（实验功能）",
					"BpleLightTriggerExplosions" => "实体光触发爆炸（实验功能）",
					"TNTExplosionForce" => "TNT 爆炸力度",
					"TNTExplosionRadius" => "TNT 爆炸范围倍率",
					"AlienTNTExplosionForce" => "外星 TNT 爆炸力度",
					"AlienTNTExplosionRadius" => "外星 TNT 爆炸范围倍率",
					"AlienTNTExplosionCoolingTime" => "外星 TNT 冷却时间（秒）",
					"AlienTNTTriggerGun" => "外星 TNT 触发手动枪",
					"BlasterTNTDestroy" => "冲击波 TNT 爆炸后销毁",
					"ButtonScale" => "按键大小比例",
					"ScrollViewHeightScale" => "滑动高度比例",
					"LayoutMode" => "按键布局模式（0=均衡换行，1=填满首行）",
					"HighPartTypePriority" => "部件类型优先",
					"MaxSeparationCount" => "最大载具分离数",
					"DisplayButtonIndex" => "显示按键索引标记",
					"ButtonIndexQwerty" => "按键索引优化（QWERTY）",
					"SwitchColorSeparate" => "开关染色分离（染色框按钮变色）",
					_ => item.Key
				};
				m_settingItems.Add(gameObject);
			}
		}

		private void Reset()
		{
			// Reset() 会把所有子设置（含 CustomBackground）恢复成默认值；Path 变空后
			// 背景系统下一帧就会释放媒体资源，所以这里不需要额外通知。
			UserSettings.Instance.Reset();
			m_backgroundFillApplied = false;
			UserSettings.Save();
			UiTheme.Set(UiTheme.DefaultId);
			RefreshSwatchSelection();
		}

		// ============================================================================================
		// 界面配色分组：一排色板（Swatch），点击即切换全局配色并持久化。
		// 结构照 taffy：64x48 色块 + 顶部两条 8px 主/副色带 + 右上角 ✓ 选中标记。
		// ============================================================================================

		private void BuildPalettePicker()
		{
			if (m_content == null || m_content.transform.Find("PalettePicker") != null)
			{
				return;
			}
			AddSectionHeader("界面配色");
			GameObject picker = new GameObject("PalettePicker", typeof(RectTransform),
				typeof(GridLayoutGroup), typeof(LayoutElement));
			picker.transform.SetParent(m_content.transform, worldPositionStays: false);
			RectTransform rect = picker.GetComponent<RectTransform>();
			rect.anchorMin = new Vector2(0f, 1f);
			rect.anchorMax = new Vector2(0f, 1f);
			rect.pivot = new Vector2(0.5f, 0.5f);
			rect.sizeDelta = new Vector2(900f, 146f);
			GridLayoutGroup layout = picker.GetComponent<GridLayoutGroup>();
			layout.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
			layout.constraintCount = 5;
			layout.cellSize = new Vector2(108f, 60f);
			layout.spacing = new Vector2(10f, 10f);
			layout.childAlignment = TextAnchor.MiddleLeft;
			layout.padding = new RectOffset(8, 8, 8, 8);
			LayoutElement element = picker.GetComponent<LayoutElement>();
			element.minHeight = 146f;
			element.preferredHeight = 146f;
			element.minWidth = 0f;
			element.preferredWidth = 900f;
			Font font = null;
			if (m_toggleTemplate != null)
			{
				Text templateText = m_toggleTemplate.transform.Find("Name")?.GetComponent<Text>();
				if (templateText != null)
				{
					font = templateText.font;
				}
			}
			m_swatchMarks.Clear();
			m_swatchIds.Clear();
			foreach (UiPalette palette in UiTheme.Palettes)
			{
				CreateSwatch(picker.transform, palette, font);
			}
			m_settingItems.Add(picker);
			Button resetPalette = AddButton("恢复默认配色", delegate
			{
				UiTheme.Set(UiTheme.DefaultId);
				RefreshSwatchSelection();
			});
			resetPalette.name = "ResetPaletteButton";
			RefreshSwatchSelection();
		}

		private void CreateSwatch(Transform parent, UiPalette palette, Font font)
		{
			GameObject swatch = new GameObject("Swatch_" + palette.Id, typeof(RectTransform),
				typeof(Image), typeof(Button), typeof(LayoutElement));
			swatch.transform.SetParent(parent, worldPositionStays: false);
			RectTransform rect = swatch.GetComponent<RectTransform>();
			rect.sizeDelta = new Vector2(108f, 60f);
			LayoutElement element = swatch.GetComponent<LayoutElement>();
			element.minWidth = 108f;
			element.preferredWidth = 108f;
			element.minHeight = 60f;
			Image image = swatch.GetComponent<Image>();
			image.color = palette.Panel;
			Button button = swatch.GetComponent<Button>();
			button.targetGraphic = image;
			ColorBlock colors = button.colors;
			colors.normalColor = colors.selectedColor = Color.white;
			colors.highlightedColor = new Color(1.16f, 1.16f, 1.16f, 1f);
			colors.pressedColor = new Color(0.85f, 0.85f, 0.85f, 1f);
			button.colors = colors;
			Outline outline = swatch.AddComponent<Outline>();
			outline.effectColor = palette.AccentBright;
			outline.effectDistance = new Vector2(1f, -1f);
			outline.enabled = false;
			string id = palette.Id;
			button.onClick.AddListener(delegate
			{
				UiTheme.Set(id);
				RefreshSwatchSelection();
			});
			m_swatchIds.Add(palette.Id);
			m_swatchMarks.Add(CreateSelectedMark(swatch.transform, font));
			CreateSwatchBand(swatch.transform, palette.Accent, 0f);
			CreateSwatchBand(swatch.transform, palette.Second, 0.5f);
			GameObject labelGo = new GameObject("Label", typeof(RectTransform), typeof(Text));
			labelGo.transform.SetParent(swatch.transform, worldPositionStays: false);
			RectTransform labelRect = labelGo.GetComponent<RectTransform>();
			labelRect.anchorMin = Vector2.zero;
			labelRect.anchorMax = Vector2.one;
			labelRect.offsetMin = new Vector2(2f, 2f);
			labelRect.offsetMax = new Vector2(-2f, -2f);
			Text label = labelGo.GetComponent<Text>();
			label.font = Bpsim.Mods.ModUiKit.CjkFont ?? font;
			label.text = palette.Name;
			label.fontSize = 16;
			label.alignment = TextAnchor.MiddleCenter;
			label.color = palette.Text;
			label.raycastTarget = false;
		}

		private static void CreateSwatchBand(Transform parent, Color color, float anchorMinX)
		{
			GameObject band = new GameObject("Band", typeof(RectTransform), typeof(Image));
			band.transform.SetParent(parent, worldPositionStays: false);
			RectTransform rect = band.GetComponent<RectTransform>();
			rect.anchorMin = new Vector2(anchorMinX, 1f);
			rect.anchorMax = new Vector2(anchorMinX + 0.5f, 1f);
			rect.pivot = new Vector2(0f, 1f);
			rect.sizeDelta = new Vector2(0f, 8f);
			rect.anchoredPosition = Vector2.zero;
			Image image = band.GetComponent<Image>();
			image.color = color;
			image.raycastTarget = false;
		}

		private static GameObject CreateSelectedMark(Transform parent, Font font)
		{
			GameObject mark = new GameObject("SelectedMark", typeof(RectTransform), typeof(Text), typeof(Shadow));
			mark.transform.SetParent(parent, worldPositionStays: false);
			RectTransform rect = mark.GetComponent<RectTransform>();
			rect.anchorMin = new Vector2(1f, 1f);
			rect.anchorMax = new Vector2(1f, 1f);
			rect.pivot = new Vector2(1f, 1f);
			rect.sizeDelta = new Vector2(20f, 20f);
			rect.anchoredPosition = new Vector2(-2f, -2f);
			Text text = mark.GetComponent<Text>();
			text.font = font != null ? font : Bpsim.Mods.ModUiKit.CjkFont;
			text.text = "✓";
			text.fontSize = 16;
			text.fontStyle = FontStyle.Bold;
			text.alignment = TextAnchor.MiddleCenter;
			text.color = new Color(1f, 1f, 1f, 0.95f);
			text.raycastTarget = false;
			Shadow shadow = mark.GetComponent<Shadow>();
			shadow.effectColor = new Color(0f, 0f, 0f, 0.8f);
			shadow.effectDistance = new Vector2(1f, -1f);
			mark.SetActive(value: false);
			return mark;
		}

		private void RefreshSwatchSelection()
		{
			string currentId = UiTheme.Current.Id;
			for (int i = 0; i < m_swatchMarks.Count; i++)
			{
				if (m_swatchMarks[i] != null)
				{
					m_swatchMarks[i].SetActive(m_swatchIds[i] == currentId);
					Outline outline = m_swatchMarks[i].transform.parent.GetComponent<Outline>();
					if (outline != null) outline.enabled = m_swatchIds[i] == currentId;
				}
			}
		}

		// ============================================================================================
		// 自定义背景分组
		//
		// 分组结构（与 BPSS 的 INCustomBackgroundInterface 一一对应）：
		//   标题
		//   开启背景 / 背景路径 / 视频音量 / 透明度
		//   自定义缩放 / 摄像机自适应 / X、Y 轴拉伸 / X、Y 轴偏移
		//   启用绝对坐标 / 绝对坐标 X、Y / 旋转角度 / Z 轴距离
		//   播放循环 / 播放速度 / 播放、暂停 / 跳转时间 / 播放进度（+ 可拖动进度条）
		//   上传背景 / 清除背景 / 快速填充
		// 值本身全部由 DependencyProxy 双向绑定到 UserSettings.CustomBackground，
		// 所以「设置面板 → 设置对象 → ECS 系统 → 画面」这条链路不需要任何手工同步代码。
		// ============================================================================================

		private void BindCustomBackground()
		{
			CustomBackgroundSettings settings = UserSettings.Instance.CustomBackground;
			if (settings == null)
			{
				return;
			}
			m_backgroundProxy = new DependencyProxy<CustomBackgroundSettings>(settings);
			settings.PropertyChanged += OnBackgroundSettingChanged;

			m_backgroundDrawerOpen = s_backgroundDrawerOpen;
			BuildBackgroundDrawer();

			m_rowParent = m_backgroundDrawer.transform;

			AddBackgroundRow("开启背景", "Enabled");
			AddBackgroundRow("背景路径", "Path");
			AddBackgroundRow("视频音量", "Volume");
			AddBackgroundRow("透明度", "Opacity");
			AddBackgroundRow("自定义缩放", "CustomScale");
			AddBackgroundRow("摄像机自适应", "CameraAdaptive");
			AddBackgroundRow("X 轴拉伸", "ScaleX");
			AddBackgroundRow("Y 轴拉伸", "ScaleY");
			AddBackgroundRow("X 轴偏移", "OffsetX");
			AddBackgroundRow("Y 轴偏移", "OffsetY");
			AddBackgroundRow("启用绝对坐标", "UseAbsolute");
			AddBackgroundRow("绝对坐标 X", "AbsoluteX");
			AddBackgroundRow("绝对坐标 Y", "AbsoluteY");
			AddBackgroundRow("旋转角度（度）", "Rotation");
			AddBackgroundRow("Z 轴距离", "Distance");
			AddBackgroundRow("播放循环", "Loop");
			AddBackgroundRow("播放速度", "PlaybackSpeed");
			AddBackgroundRow("播放/暂停", "Playing");
			AddBackgroundRow("跳转时间（秒）", "SeekTime");
			m_backgroundProgressField = AddReadOnlyRow("播放进度", "00:00.0 / 00:00.0");
			m_backgroundProgressSlider = AddSliderRow("拖动进度");
			if (m_backgroundProgressSlider != null)
			{
				m_backgroundProgressSlider.onValueChanged.AddListener(OnBackgroundProgressDragged);
			}
			BuildBackgroundButtons();

			m_rowParent = null;
			SetBackgroundDrawerOpen(m_backgroundDrawerOpen, immediate: true);
	}

	/// <summary>抽屉默认是否展开。收起时整个自定义背景分组只占一行，不用滚半天。</summary>
	private bool m_backgroundDrawerOpen;

	/// <summary>同一个游戏会话里记住抽屉状态：关掉设置再打开，还是上次的样子。</summary>
	private static bool s_backgroundDrawerOpen;

	/// <summary>
	/// 建「自定义背景」抽屉：一行可点的标题（带 ▾ 箭头）+ 一个可折叠的容器。
	/// 容器上是 VerticalLayoutGroup（排行）和 RectMask2D（像卷轴一样裁剪），
	/// 高度由 <see cref="UpdateBackgroundDrawerAnimation"/> 每帧按缓动曲线改，
	/// 面板 Scroll View 的 Content 跟着重建，于是整个列表平滑地变长/变短。
	/// </summary>
	private void BuildBackgroundDrawer()
	{
		GameObject header = UnityEngine.Object.Instantiate(m_inputFieldTemplate);
		header.SetActive(value: true);
		header.name = "BackgroundDrawerHeader";
		header.transform.SetParent(m_content.transform, worldPositionStays: false);
		Transform headerValue = header.transform.Find("Value");
		if (headerValue != null)
		{
			headerValue.gameObject.SetActive(value: false);
		}
		Text headerName = header.transform.Find("Name").GetComponent<Text>();
		headerName.text = "自定义背景";
		m_settingItems.Add(header);

		// 整行可点：模板行自己没有 Graphic，所以铺一层透明 Image 当射线目标。
		GameObject hit = new GameObject("DrawerToggle", typeof(RectTransform), typeof(Image));
		RectTransform hitRect = (RectTransform)hit.transform;
		hitRect.SetParent(header.transform, worldPositionStays: false);
		hitRect.anchorMin = Vector2.zero;
		hitRect.anchorMax = Vector2.one;
		hitRect.offsetMin = Vector2.zero;
		hitRect.offsetMax = Vector2.zero;
		Image hitImage = hit.GetComponent<Image>();
		hitImage.color = new Color(1f, 1f, 1f, 0f);
		hitImage.raycastTarget = true;
		Button toggle = hit.AddComponent<Button>();
		toggle.targetGraphic = hitImage;
		toggle.transition = Selectable.Transition.None;
		toggle.onClick.AddListener(ToggleBackgroundDrawer);

		// 箭头：直接克隆 Name 的 Text，字体/字号/颜色都跟面板一致。
		// 只用「▾」一个字形，靠 Z 轴旋转翻向（展开 0° 朝下，收起 90° 朝右）：
		// 换字形（▾/▸）没法做动画，两个字形的字宽也不一样，换的时候会跳一下。
		GameObject arrow = UnityEngine.Object.Instantiate(headerName.gameObject);
		arrow.name = "Arrow";
		RectTransform arrowRect = (RectTransform)arrow.transform;
		arrowRect.SetParent(header.transform, worldPositionStays: false);
		arrowRect.anchorMin = new Vector2(1f, 0.5f);
		arrowRect.anchorMax = new Vector2(1f, 0.5f);
		arrowRect.pivot = new Vector2(0.5f, 0.5f);
		arrowRect.sizeDelta = new Vector2(60f, 60f);
		arrowRect.anchoredPosition = new Vector2(-50f, 0f);
		m_backgroundDrawerArrowRect = arrowRect;
		m_backgroundDrawerArrow = arrow.GetComponent<Text>();
		if (m_backgroundDrawerArrow != null)
		{
			// Name 是 MiddleLeft 对齐，直接转会绕字的外接框转；先居中，才绕字心转。
			m_backgroundDrawerArrow.alignment = TextAnchor.MiddleCenter;
			m_backgroundDrawerArrow.text = "▾";
			m_backgroundDrawerArrow.raycastTarget = false;
		}
		ApplyBackgroundDrawerArrowAngle(DrawerArrowClosedAngle);

		GameObject drawer = new GameObject("BackgroundDrawer", typeof(RectTransform));
		RectTransform drawerRect = (RectTransform)drawer.transform;
		drawerRect.SetParent(m_content.transform, worldPositionStays: false);
		drawerRect.anchorMin = new Vector2(0f, 1f);
		drawerRect.anchorMax = new Vector2(0f, 1f);
		drawerRect.pivot = new Vector2(0.5f, 1f);
		drawerRect.sizeDelta = new Vector2(900f, 0f);
		drawerRect.anchoredPosition = Vector2.zero;
		VerticalLayoutGroup layout = drawer.AddComponent<VerticalLayoutGroup>();
		layout.padding = new RectOffset(0, 0, 10, 10);
		layout.spacing = 20f;
		layout.childAlignment = TextAnchor.UpperCenter;
		layout.childControlWidth = true;
		layout.childControlHeight = false;
		layout.childForceExpandWidth = true;
		layout.childForceExpandHeight = false;
		// 高度由动画直接驱动（不再挂 ContentSizeFitter，否则每次布局重建都会把
		// 高度弹回自然高度，动画就只剩一跳）。RectMask2D 负责把超出的行裁掉，
		// 看上去就是卷轴往下展开/往上收。
		drawer.AddComponent<RectMask2D>();
		m_backgroundDrawer = drawer;
		m_backgroundDrawerRect = drawerRect;
	}

	private void ToggleBackgroundDrawer()
	{
		SetBackgroundDrawerOpen(!m_backgroundDrawerOpen);
	}

	/// <summary>
	/// 展开/收起自定义背景抽屉。收起只是把容器高度收到 0 再隐藏，行和绑定都还在，不会丢状态；
	/// 展开时先把容器激活，再从当前高度缓动长到 Content 的自然高度。
	/// </summary>
	internal void SetBackgroundDrawerOpen(bool open)
	{
		SetBackgroundDrawerOpen(open, immediate: false);
	}

	/// <summary>
	/// 同 <see cref="SetBackgroundDrawerOpen(bool)"/>，<paramref name="immediate"/> 为 true 时跳过动画：
	/// 首次建面板时按记住的状态直接摆好，QA 也用它拿到确定的起点。
	/// </summary>
	internal void SetBackgroundDrawerOpen(bool open, bool immediate)
	{
		m_backgroundDrawerOpen = open;
		s_backgroundDrawerOpen = open;
		if (m_backgroundDrawer == null || m_backgroundDrawerRect == null)
		{
			return;
		}
		if (open)
		{
			// 先激活再量高度：没激活时布局系统不会给行排位置。
			m_backgroundDrawer.SetActive(value: true);
		}
		float toHeight = open ? MeasureBackgroundDrawerHeight() : 0f;
		float toAngle = (open ? 0f : DrawerArrowClosedAngle);
		if (immediate)
		{
			FinishBackgroundDrawerAnimation(toHeight, toAngle);
			return;
		}
		m_backgroundDrawerAnimationTime = 0f;
		m_backgroundDrawerAnimationFromHeight = m_backgroundDrawerRect.sizeDelta.y;
		m_backgroundDrawerAnimationToHeight = toHeight;
		m_backgroundDrawerAnimationFromAngle = m_backgroundDrawerArrowAngle;
		m_backgroundDrawerAnimationToAngle = toAngle;
		m_backgroundDrawerAnimating = !Mathf.Approximately(m_backgroundDrawerAnimationFromHeight, toHeight)
			|| !Mathf.Approximately(m_backgroundDrawerAnimationFromAngle, toAngle);
		if (!m_backgroundDrawerAnimating)
		{
			FinishBackgroundDrawerAnimation(toHeight, toAngle);
		}
	}

	/// <summary>抽屉高度动画是否还在播（QA 用它等动画播完再断言最终状态）。</summary>
	internal bool BackgroundDrawerAnimating
	{
		get
		{
			return m_backgroundDrawerAnimating;
		}
	}

	/// <summary>每帧推进抽屉的高度/箭头动画。用 unscaledDeltaTime，暂停时也能播完。</summary>
	private void UpdateBackgroundDrawerAnimation()
	{
		if (!m_backgroundDrawerAnimating || m_backgroundDrawerRect == null)
		{
			return;
		}
		m_backgroundDrawerAnimationTime += Time.unscaledDeltaTime;
		float t = Mathf.Clamp01(m_backgroundDrawerAnimationTime / DrawerAnimationDuration);
		float eased = EaseOutCubic(t);
		ApplyBackgroundDrawerHeight(Mathf.Lerp(m_backgroundDrawerAnimationFromHeight, m_backgroundDrawerAnimationToHeight, eased));
		ApplyBackgroundDrawerArrowAngle(Mathf.Lerp(m_backgroundDrawerAnimationFromAngle, m_backgroundDrawerAnimationToAngle, eased));
		if (t >= 1f)
		{
			FinishBackgroundDrawerAnimation(m_backgroundDrawerAnimationToHeight, m_backgroundDrawerAnimationToAngle);
		}
	}

	/// <summary>把抽屉高度写进 rect，并把面板 Content 标脏，让滚动列表同帧跟着变。</summary>
	private void ApplyBackgroundDrawerHeight(float height)
	{
		Vector2 size = m_backgroundDrawerRect.sizeDelta;
		size.y = Mathf.Max(0f, height);
		m_backgroundDrawerRect.sizeDelta = size;
		MarkContentLayoutDirty();
	}

	private void ApplyBackgroundDrawerArrowAngle(float angle)
	{
		m_backgroundDrawerArrowAngle = angle;
		if (m_backgroundDrawerArrowRect != null)
		{
			m_backgroundDrawerArrowRect.localEulerAngles = new Vector3(0f, 0f, angle);
		}
	}

	/// <summary>收尾：高度/角度落到终值，收起时把容器隐藏，再强制重排一次 Content。</summary>
	private void FinishBackgroundDrawerAnimation(float height, float angle)
	{
		m_backgroundDrawerAnimating = false;
		ApplyBackgroundDrawerHeight(height);
		ApplyBackgroundDrawerArrowAngle(angle);
		if (!m_backgroundDrawerOpen)
		{
			// 先隐藏再重排：否则布局会继续给这个 0 高度子物体留一份 spacing。
			m_backgroundDrawer.SetActive(value: false);
		}
		RectTransform contentRect = (m_content != null) ? m_content.transform as RectTransform : null;
		if (contentRect != null)
		{
			LayoutRebuilder.ForceRebuildLayoutImmediate(contentRect);
		}
	}

	/// <summary>
	/// 面板 Content 是 VerticalLayoutGroup + ContentSizeFitter，按子物体 rect 高度排布；
	/// 只改子物体高度不会自动把父级标脏，所以手动标一次（帧末 Canvas 重建时生效）。
	/// </summary>
	private void MarkContentLayoutDirty()
	{
		if (m_content != null)
		{
			LayoutRebuilder.MarkLayoutForRebuild((RectTransform)m_content.transform);
		}
	}

	/// <summary>抽屉的自然高度：行高 + 间距 + 内边距，也就是展开动画的目标高度。</summary>
	private float MeasureBackgroundDrawerHeight()
	{
		LayoutRebuilder.ForceRebuildLayoutImmediate(m_backgroundDrawerRect);
		float preferred = LayoutUtility.GetPreferredHeight(m_backgroundDrawerRect);
		if (preferred <= 0f)
		{
			// 兜底：布局系统还没算出偏好高度时，按子物体实际高度累加。
			preferred = 0f;
			for (int i = 0; i < m_backgroundDrawerRect.childCount; i++)
			{
				RectTransform child = m_backgroundDrawerRect.GetChild(i) as RectTransform;
				if (child != null)
				{
					preferred += child.rect.height;
				}
			}
		}
		return preferred;
	}

	/// <summary>先快后慢：展开时「啪」地弹出来，收尾不拖沓。</summary>
	private static float EaseOutCubic(float t)
	{
		float inverse = 1f - t;
		return 1f - inverse * inverse * inverse;
	}

	/// <summary>
	/// 把抽屉里的行压成小号：行高 90 → 72，整行等比缩到 0.8。
	/// 等比缩放的好处是字号、开关、输入框边框一起变小，不用逐个改模板子物体；
	/// 行宽被 VerticalLayoutGroup 占满后再缩，视觉宽度也跟着窄一档，像嵌在标题行下面。
	/// 只对挂在抽屉下的行生效，面板其它分组的行保持原尺寸。
	/// </summary>
	private void CompactDrawerRow(GameObject row)
	{
		if (row == null || m_backgroundDrawer == null || row.transform.parent != m_backgroundDrawer.transform)
		{
			return;
		}
		RectTransform rect = row.transform as RectTransform;
		if (rect != null)
		{
			rect.sizeDelta = new Vector2(rect.sizeDelta.x, DrawerRowHeight);
		}
		row.transform.localScale = new Vector3(DrawerRowScale, DrawerRowScale, 1f);
	}

	/// <summary>抽屉容器（QA 按名字找行时用）。</summary>
	internal Transform BackgroundDrawer
	{
		get
		{
			return (m_backgroundDrawer != null) ? m_backgroundDrawer.transform : null;
		}
	}

	private void OnBackgroundSettingChanged(object sender, System.ComponentModel.PropertyChangedEventArgs args)
		{
			// 任何一项改动都落盘（UserSettings 以前只有 QA 会存，这里补上真正的保存时机）。
			// 控件与设置值的双向同步由 DependencyProxy 负责，这里只关心要不要存盘。
			m_backgroundDirty = true;
		}

		private void AddSectionHeader(string label)
		{
			GameObject row = UnityEngine.Object.Instantiate(m_inputFieldTemplate);
			row.SetActive(value: true);
			row.transform.SetParent(RowParent, worldPositionStays: false);
			CompactDrawerRow(row);
			Transform value = row.transform.Find("Value");
			if (value != null)
			{
				value.gameObject.SetActive(value: false);
			}
			Text name = row.transform.Find("Name").GetComponent<Text>();
			name.text = label;
			m_settingItems.Add(row);
		}

		private GameObject AddBackgroundRow(string label, string propertyName)
		{
			DependencyProperty property = m_backgroundProxy.GetProperty(propertyName);
			GameObject row;
			if (property is DependencyProperty<bool> boolProperty)
			{
				row = UnityEngine.Object.Instantiate(m_toggleTemplate);
				row.transform.Find("Value").GetComponent<ToggleSwitch>().Bind(boolProperty);
			}
			else
			{
				row = UnityEngine.Object.Instantiate(m_inputFieldTemplate);
				InputField field = row.transform.Find("Value").GetComponent<InputField>();
				BindInputField(field, property);
			}
			row.SetActive(value: true);
			row.transform.SetParent(RowParent, worldPositionStays: false);
			CompactDrawerRow(row);
			row.transform.Find("Name").GetComponent<Text>().text = label;
			m_settingItems.Add(row);
			return row;
		}

		private void BindInputField(InputField field, DependencyProperty property)
		{
			typeof(Binding).GetMethod("Bind", new Type[2]
			{
				typeof(InputField),
				typeof(DependencyProperty<>).MakeGenericType(Type.MakeGenericMethodParameter(0))
			}).MakeGenericMethod(property.PropertyType).Invoke(this, new object[2] { field, property });
		}

		private InputField AddReadOnlyRow(string label, string initialText)
		{
			GameObject row = UnityEngine.Object.Instantiate(m_inputFieldTemplate);
			row.SetActive(value: true);
			row.transform.SetParent(RowParent, worldPositionStays: false);
			CompactDrawerRow(row);
			row.transform.Find("Name").GetComponent<Text>().text = label;
			InputField field = row.transform.Find("Value").GetComponent<InputField>();
			field.readOnly = true;
			field.text = initialText;
			m_settingItems.Add(row);
			return field;
		}

		/// <summary>
		/// 进度条行：模板行的 Value 上已经挂了 InputField，而 uGUI 规定一个 GameObject 只能有一个
		/// Selectable，所以 Slider 必须建在**子物体**上（在同一物体上 AddComponent&lt;Slider&gt; 会失败，
		/// 之前就是这么把后面三个按钮一起搞没的：AddComponent 返回 null → 空引用 → Start 中断）。
		/// </summary>
		private Slider AddSliderRow(string label)
		{
			GameObject row = UnityEngine.Object.Instantiate(m_inputFieldTemplate);
			row.SetActive(value: true);
			row.transform.SetParent(RowParent, worldPositionStays: false);
			CompactDrawerRow(row);
			row.transform.Find("Name").GetComponent<Text>().text = label;
			m_settingItems.Add(row);
			Transform value = row.transform.Find("Value");
			// 原来的 InputField 只留下壳（文字/占位符都藏起来），真正的交互交给下面的 Slider。
			InputField field = value.GetComponent<InputField>();
			if (field != null)
			{
				field.enabled = false;
			}
			Transform text = value.Find("Text");
			if (text != null)
			{
				text.gameObject.SetActive(value: false);
			}
			Transform placeholder = value.Find("Placeholder");
			if (placeholder != null)
			{
				placeholder.gameObject.SetActive(value: false);
			}

			GameObject sliderObject = new GameObject("Slider", typeof(RectTransform), typeof(Image));
			RectTransform sliderRect = (RectTransform)sliderObject.transform;
			sliderRect.SetParent(value, worldPositionStays: false);
			sliderRect.anchorMin = Vector2.zero;
			sliderRect.anchorMax = Vector2.one;
			sliderRect.offsetMin = Vector2.zero;
			sliderRect.offsetMax = Vector2.zero;
			Image background = sliderObject.GetComponent<Image>();
			background.color = UiTheme.Current.SliderTrack;
			background.raycastTarget = true;

			GameObject fillArea = new GameObject("Fill Area", typeof(RectTransform));
			RectTransform fillAreaRect = (RectTransform)fillArea.transform;
			fillAreaRect.SetParent(sliderRect, worldPositionStays: false);
			fillAreaRect.anchorMin = Vector2.zero;
			fillAreaRect.anchorMax = Vector2.one;
			fillAreaRect.offsetMin = new Vector2(4f, 4f);
			fillAreaRect.offsetMax = new Vector2(-4f, -4f);
			GameObject fill = new GameObject("Fill", typeof(RectTransform), typeof(Image));
			RectTransform fillRect = (RectTransform)fill.transform;
			fillRect.SetParent(fillAreaRect, worldPositionStays: false);
			fillRect.anchorMin = Vector2.zero;
			fillRect.anchorMax = Vector2.one;
			fillRect.offsetMin = Vector2.zero;
			fillRect.offsetMax = Vector2.zero;
			Image fillImage = fill.GetComponent<Image>();
			fillImage.color = UiTheme.Current.SliderFill;
			fillImage.raycastTarget = false;

			Slider slider = sliderObject.AddComponent<Slider>();
			slider.fillRect = fillRect;
			slider.targetGraphic = background;
			slider.direction = Slider.Direction.LeftToRight;
			slider.transition = Selectable.Transition.None;
			slider.minValue = 0f;
			slider.maxValue = 1f;
			slider.wholeNumbers = false;
			slider.value = 0f;
			return slider;
		}

		private void BuildBackgroundButtons()
		{
			AddButton("上传背景", UploadBackground);
			AddButton("清除背景", ClearBackground);
			AddButton("快速填充", FillBackgroundShortcut);
			GameObject statusRow = UnityEngine.Object.Instantiate(m_inputFieldTemplate);
			statusRow.SetActive(value: true);
			statusRow.transform.SetParent(RowParent, worldPositionStays: false);
			CompactDrawerRow(statusRow);
			statusRow.transform.Find("Name").GetComponent<Text>().text = "背景状态";
			Transform statusValue = statusRow.transform.Find("Value");
			InputField statusField = statusValue.GetComponent<InputField>();
			if (statusField != null)
			{
				statusField.readOnly = true;
			}
			m_backgroundStatusText = statusValue.GetComponentInChildren<Text>();
			if (m_backgroundStatusText != null)
			{
				m_backgroundStatusText.text = "未加载";
			}
			m_settingItems.Add(statusRow);
		}

		/// <summary>克隆 Bottom/Reset 按钮当一个分组内的操作按钮（尺寸与列表行对齐）。</summary>
		private Button AddButton(string label, UnityEngine.Events.UnityAction action)
		{
			GameObject clone = UnityEngine.Object.Instantiate(m_resetButton.gameObject);
			clone.name = "Background" + label;
			clone.SetActive(value: true);
			clone.transform.SetParent(RowParent, worldPositionStays: false);
			RectTransform rectTransform = clone.transform as RectTransform;
			if (rectTransform != null)
			{
				rectTransform.anchorMin = new Vector2(0f, 1f);
				rectTransform.anchorMax = new Vector2(0f, 1f);
				rectTransform.pivot = new Vector2(0.5f, 0.5f);
				rectTransform.sizeDelta = new Vector2(900f, 90f);
				rectTransform.anchoredPosition = new Vector2(791.5f, -105f);
			}
			Button button = clone.GetComponent<Button>();
			button.onClick.RemoveAllListeners();
			button.onClick.AddListener(action);
			// 抽屉里的操作按钮也跟着行一起变小；面板上的「打开 Mod 管理器」保持常规尺寸。
			CompactDrawerRow(clone);
			Text caption = clone.transform.Find("Text")?.GetComponent<Text>();
			if (caption != null)
			{
				caption.text = label;
			}
			m_settingItems.Add(clone);
			return button;
		}

		/// <summary>上传：选文件 → 图片复制进持久化目录（视频只记路径）→ 写进设置，系统会自动重载媒体。</summary>
		private void UploadBackground()
		{
			CustomBackgroundSettings settings = UserSettings.Instance.CustomBackground;
			if (settings == null)
			{
				return;
			}
			string picked = CustomBackgroundMediaLoader.PickMediaFile(Application.dataPath);
			if (string.IsNullOrEmpty(picked) || !File.Exists(picked))
			{
				return;
			}
			// 只需把路径写进设置；真正解码/建 VideoPlayer 的是渲染系统（它按路径指纹重载）。
			string stored = picked;
			if (!CustomBackgroundMediaLoader.IsVideoFile(picked))
			{
				try
				{
					Directory.CreateDirectory(CustomBackgroundMediaLoader.StorageDirectory);
					File.Copy(picked, CustomBackgroundMediaLoader.UploadedImagePath, overwrite: true);
					stored = CustomBackgroundMediaLoader.UploadedImagePath;
				}
				catch (Exception ex)
				{
					Debug.LogWarning("[BpsimBackground] 复制图片失败，改为直接引用原路径: " + ex.Message);
				}
			}
			settings.Path = stored;
			settings.Enabled = true;
			settings.SeekTime = 0f;
			settings.Playing = true;
			UserSettings.Save();
		}

		/// <summary>清除：释放资源、开关关闭、所有参数回到默认值（与 BPSS 的 ClearBackground 一致）。</summary>
		private void ClearBackground()
		{
			CustomBackgroundSettings settings = UserSettings.Instance.CustomBackground;
			if (settings == null)
			{
				return;
			}
			settings.Path = string.Empty;
			settings.Enabled = false;
			settings.CustomScale = true;
			settings.CameraAdaptive = true;
			settings.ScaleX = 1f;
			settings.ScaleY = 1f;
			settings.OffsetX = 0f;
			settings.OffsetY = 0f;
			settings.UseAbsolute = false;
			settings.AbsoluteX = 0f;
			settings.AbsoluteY = 0f;
			settings.Rotation = 0f;
			settings.Distance = 4f;
			settings.Opacity = 1f;
			settings.Volume = 1f;
			settings.PlaybackSpeed = 1f;
			settings.SeekTime = 0f;
			settings.Playing = true;
			settings.Loop = true;
			m_backgroundFillApplied = false;
			UserSettings.Save();
		}

		/// <summary>
		/// 快速填充（开关式，语义照 BPSS 的 FillShortcut）：
		/// 第一次按下 → 关闭摄像机自适应 + 启用绝对坐标，并把背景「当前」的渲染尺寸/位置写进
		/// X/Y 拉伸与绝对坐标；再按一次 → 恢复摄像机自适应并还原拉伸值。
		/// </summary>
		private void FillBackgroundShortcut()
		{
			CustomBackgroundSettings settings = UserSettings.Instance.CustomBackground;
			if (settings == null)
			{
				return;
			}
			if (!CustomBackgroundSystem.TryGetSurface(out Vector3 position, out Vector2 size, out float _))
			{
				Debug.LogWarning("[BpsimBackground] 背景当前不可见，无法快速填充（先开启背景并加载一张图片/视频）。");
				return;
			}
			m_backgroundFillApplied = !m_backgroundFillApplied;
			if (m_backgroundFillApplied)
			{
				m_backgroundStashedScaleX = settings.ScaleX;
				m_backgroundStashedScaleY = settings.ScaleY;
				settings.CameraAdaptive = false;
				settings.UseAbsolute = true;
				settings.ScaleX = size.x;
				settings.ScaleY = size.y;
				settings.AbsoluteX = position.x;
				settings.AbsoluteY = position.y;
			}
			else
			{
				settings.CameraAdaptive = true;
				settings.UseAbsolute = false;
				settings.ScaleX = m_backgroundStashedScaleX;
				settings.ScaleY = m_backgroundStashedScaleY;
			}
			UserSettings.Save();
		}

		private void OnBackgroundProgressDragged(float normalized)
		{
			CustomBackgroundSettings settings = UserSettings.Instance.CustomBackground;
			if (settings == null)
			{
				return;
			}
			if (!CustomBackgroundSystem.TryGetPlayback(out float _, out float duration) || duration <= 0f)
			{
				return;
			}
			settings.SeekTime = Mathf.Clamp01(normalized) * duration;
			settings.Playing = true;
		}

		/// <summary>刷新进度显示 / 状态文字（值绑定本身由 DependencyProxy 负责，这里只刷非绑定项）。</summary>
		private void UpdateBackgroundPlayback()
		{
			string status = BuildBackgroundStatus();
			if (m_backgroundStatusText != null && m_backgroundStatusText.text != status)
			{
				m_backgroundStatusText.text = status;
			}
			bool hasPlayback = CustomBackgroundSystem.TryGetPlayback(out float time, out float duration);
			if (m_backgroundProgressField != null)
			{
				string text = hasPlayback ? (FormatBackgroundTime(time) + " / " + FormatBackgroundTime(duration)) : "00:00.0 / 00:00.0";
				if (m_backgroundProgressField.text != text)
				{
					m_backgroundProgressField.text = text;
				}
			}
			if (m_backgroundProgressSlider != null && hasPlayback && duration > 0f)
			{
				// SetValueWithoutNotify 不会触发 onValueChanged，所以拖动 → seek → 轮询回写不会成环。
				m_backgroundProgressSlider.SetValueWithoutNotify(Mathf.Clamp01(time / duration));
			}
		}

		private static string BuildBackgroundStatus()
		{
			CustomBackgroundSettings settings = UserSettings.Instance?.CustomBackground;
			if (settings == null || string.IsNullOrEmpty(settings.Path))
			{
				return "未加载";
			}
			if (!File.Exists(settings.Path))
			{
				return "文件不存在";
			}
			string kind = CustomBackgroundMediaLoader.IsVideoFile(settings.Path) ? "视频" : "图片";
			return settings.Enabled ? (kind + " · 显示中") : (kind + " · 已关闭");
		}

		private static string FormatBackgroundTime(float totalSeconds)
		{
			if (totalSeconds < 0f)
			{
				totalSeconds = 0f;
			}
			int minutes = (int)(totalSeconds / 60f);
			float seconds = totalSeconds - minutes * 60f;
			return minutes.ToString("D2", CultureInfo.InvariantCulture) + ":" + seconds.ToString("00.0", CultureInfo.InvariantCulture);
		}

		private void OnDestroy()
		{
			UiTheme.Changed -= OnThemeChanged;
			m_simulationSettingsProxy.Source.Unregister();
			m_simulationSettingsProxy.Unregister();
			if (m_buttonSettingsProxy != null)
			{
				// 只解绑设置面板自身代理，保留 PartButtonList 对 ButtonSettings 的 PropertyChanged 订阅。
				m_buttonSettingsProxy.Unregister();
			}
			if (m_interactionSettingsProxy != null)
			{
				InteractionSettings interactionSettings = m_interactionSettingsProxy.Source;
				if (interactionSettings != null)
				{
					interactionSettings.PropertyChanged -= OnInteractionSettingChanged;
					interactionSettings.Unregister();
				}
				m_interactionSettingsProxy.Unregister();
			}
			if (m_backgroundProxy != null)
			{
				CustomBackgroundSettings settings = m_backgroundProxy.Source;
				if (settings != null)
				{
					settings.PropertyChanged -= OnBackgroundSettingChanged;
				}
				m_backgroundProxy.Unregister();
			}
			if (m_debugConsoleProxy != null)
			{
				// 只解绑这一行控件与属性的双向绑定；不能 Unregister() 整个 DebugConsoleSettings，
				// 那会顺手清掉 DebugConsoleHost 的 PropertyChanged 订阅，之后开关就再也不生效了。
				m_debugConsoleProxy.Unregister();
			}
			UserSettings.Save();
		}
	}
}
