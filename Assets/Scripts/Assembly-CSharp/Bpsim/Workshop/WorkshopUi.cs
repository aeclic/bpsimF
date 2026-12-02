using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UButton = UnityEngine.UI.Button;

namespace Bpsim.Workshop
{
	/// <summary>
	/// 工坊界面的 UI 小工具：圆角贴图（运行时生成 + 缓存）、大号按钮、面板、文本/输入框。
	/// 本项目有全局自定义 `Sprite` 类，所以凡是用 Unity 原生 Sprite 的地方都写 `UnityEngine.Sprite`。
	/// </summary>
	public static class WorkshopUi
	{
		// 配色
		public static Color Panel => Bpsim.UI.UiTheme.Current.Panel;
		public static Color PanelSoft => Bpsim.UI.UiTheme.Current.Shade(1.15f);
		public static Color RowA => Bpsim.UI.UiTheme.Current.Entry;
		public static Color RowB => Bpsim.UI.UiTheme.Current.Entry;
		public static Color Primary => Bpsim.UI.UiTheme.Current.Selection;
		public static Color Success => Bpsim.UI.UiTheme.Current.Success;
		public static Color Danger => Bpsim.UI.UiTheme.Current.DangerStrong;
		public static Color Neutral => Bpsim.UI.UiTheme.Current.BarButton;
		public static Color Text => Bpsim.UI.UiTheme.Current.Text;
		public static Color TextDim => Bpsim.UI.UiTheme.Current.TextMuted;

		// 尺寸（相对 1920x1080 画布）
		public const float ButtonHeight = 56f;
		public const float FontButton = 22f;
		public const float FontTitle = 30f;
		public const float FontBody = 20f;
		public const float FontSmall = 18f;

		private static readonly Dictionary<int, UnityEngine.Sprite> s_rounded = new Dictionary<int, UnityEngine.Sprite>();

		/// <summary>生成/取用圆角矩形精灵（9 宫格，可任意拉伸）。</summary>
		public static UnityEngine.Sprite Rounded(int radius)
		{
			UnityEngine.Sprite cached;
			if (s_rounded.TryGetValue(radius, out cached) && cached != null) return cached;

			int size = Mathf.Max(radius * 2 + 4, 16);
			Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
			tex.wrapMode = TextureWrapMode.Clamp;
			tex.filterMode = FilterMode.Bilinear;
			Color32 white = new Color32(255, 255, 255, 255);
			Color32 clear = new Color32(255, 255, 255, 0);
			Color32[] px = new Color32[size * size];
			float r = radius;
			for (int y = 0; y < size; y++)
			{
				for (int x = 0; x < size; x++)
				{
					float dx = 0f;
					float dy = 0f;
					if (x < r) dx = r - (x + 0.5f);
					else if (x > size - r - 1) dx = (x + 0.5f) - (size - r - 1);
					if (y < r) dy = r - (y + 0.5f);
					else if (y > size - r - 1) dy = (y + 0.5f) - (size - r - 1);
					float d = Mathf.Sqrt(dx * dx + dy * dy);
					px[y * size + x] = (d <= r - 0.5f) ? white : clear;
				}
			}
			tex.SetPixels32(px);
			tex.Apply(false, false);

			UnityEngine.Sprite sprite = UnityEngine.Sprite.Create(
				tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect,
				new Vector4(radius, radius, radius, radius));
			sprite.name = "WorkshopRounded" + radius;
			s_rounded[radius] = sprite;
			return sprite;
		}

		public static GameObject Node(Transform parent, string name)
		{
			GameObject go = new GameObject(name, typeof(RectTransform));
			go.GetComponent<RectTransform>().SetParent(parent, false);
			return go;
		}

		public static RectTransform Rect(Transform parent, string name)
		{
			return (RectTransform)Node(parent, name).transform;
		}

		public static Image PanelImage(Transform parent, string name, Color color, int radius)
		{
			Image img = Node(parent, name).AddComponent<Image>();
			img.sprite = radius > 0 ? Rounded(Mathf.Min(radius, 5)) : null;
			img.type = Image.Type.Sliced;
			img.color = color;
			return img;
		}

		public static Text Label(Transform parent, string name, string value, float size, TextAnchor anchor, Color color)
		{
			Text text = Node(parent, name).AddComponent<Text>();
			text.font = Font();
			text.fontSize = Mathf.RoundToInt(size);
			text.text = value;
			text.alignment = anchor;
			text.color = color;
			text.raycastTarget = false;
			// 默认"换行 + 截断"。以前是 Overflow：长名字/长简介不会换行、直接溢出面板压到别的控件上。
			text.horizontalOverflow = HorizontalWrapMode.Wrap;
			text.verticalOverflow = VerticalWrapMode.Truncate;
			return text;
		}

		/// <summary>
		/// 文字自适应：内容超出方框时自动缩小字号（配合 Label 的换行/截断，做到"不溢出、不硬切"）。
		/// 方框够大时字号停在 maxSize，所以短文本不受影响。
		/// </summary>
		public static Text Fit(Text text, int minSize, int maxSize)
		{
			if (text == null) return text;
			text.horizontalOverflow = HorizontalWrapMode.Wrap;
			text.verticalOverflow = VerticalWrapMode.Truncate;
			text.resizeTextForBestFit = true;
			text.resizeTextMinSize = Mathf.Max(6, minSize);
			text.resizeTextMaxSize = Mathf.Max(minSize, maxSize);
			return text;
		}

		public static InputField Input(Transform parent, string name, string placeholder, bool multiline)
		{
			GameObject go = Node(parent, name);
			Image bg = go.AddComponent<Image>();
			bg.sprite = Rounded(12);
			bg.type = Image.Type.Sliced;
			bg.color = new Color(1f, 1f, 1f, 0.10f);

			InputField input = go.AddComponent<InputField>();
			input.targetGraphic = bg;
			input.lineType = multiline ? InputField.LineType.MultiLineNewline : InputField.LineType.SingleLine;
			input.contentType = InputField.ContentType.Standard;
			// 默认光标只有 1px（高分辨率下几乎看不见）：加粗 + 亮色，并让选中高亮更明显。
			input.caretWidth = 3;
			input.customCaretColor = true;
			input.caretColor = new Color(0.45f, 0.78f, 1f, 1f);
			input.selectionColor = new Color(0.30f, 0.55f, 0.95f, 0.55f);

			// 输入即转半角：中文输入法"全角"模式下键盘会打出 ａｓ２４４（U+FF41…），
			// 与半角 as244 字节完全不同 —— 密码/开发者 ID 会变成另一个值。
			// 这里在**输入时**就统一成半角（日常最常用，也做到"键盘输入什么就显示什么"），
			// 于是屏幕上看到的内容 == 最终会被保存/哈希的内容，不再有"看着一样、结果不同"。
			// 折叠是 1 字符 → 1 字符，长度不变，所以光标位置可以原样恢复（在中间插入也不受影响）。
			input.onValueChanged.AddListener(delegate (string value)
			{
				if (string.IsNullOrEmpty(value)) return;
				string folded = WorkshopDeleteAuth.FoldWidth(value);
				if (string.Equals(folded, value, StringComparison.Ordinal)) return;
				int caret = input.caretPosition;
				input.text = folded;
				input.caretPosition = Mathf.Clamp(caret, 0, folded.Length);
			});

			Text t = Label(go.transform, "Text", "", FontBody, multiline ? TextAnchor.UpperLeft : TextAnchor.MiddleLeft, WorkshopUi.Text);
			RectTransform trt = t.rectTransform;
			input.textComponent = t;
			// 单行输入框保持不换行（否则长路径会换行、光标位置也会乱）；多行才换行。
			t.horizontalOverflow = multiline ? HorizontalWrapMode.Wrap : HorizontalWrapMode.Overflow;
			if (multiline)
			{
				trt.anchorMin = Vector2.zero;
				trt.anchorMax = Vector2.one;
				trt.offsetMin = new Vector2(14f, 6f);
				trt.offsetMax = new Vector2(-14f, -6f);
				t.verticalOverflow = VerticalWrapMode.Truncate;
			}
			else
			{
				// 单行：显式的"一行高 + 上下居中"框。原来是整框 stretch 后再上下各内缩 6px，
				// 换字体后（不同字体的 ascent/descent 不同）文字会被挤到偏上，看起来就是"默认字体上移"。
				CenterSingleLineText(trt);
				t.verticalOverflow = VerticalWrapMode.Overflow;
			}

			if (!string.IsNullOrEmpty(placeholder))
			{
				Text ph = Label(go.transform, "Placeholder", placeholder, FontBody, t.alignment, new Color(1f, 1f, 1f, 0.32f));
				RectTransform prt = ph.rectTransform;
				if (multiline)
				{
					prt.anchorMin = Vector2.zero;
					prt.anchorMax = Vector2.one;
					prt.offsetMin = new Vector2(14f, 6f);
					prt.offsetMax = new Vector2(-14f, -6f);
					ph.verticalOverflow = VerticalWrapMode.Truncate;
				}
				else
				{
					// 占位符与正文同一套居中规则（否则占位符会比正文偏上/偏下）。
					CenterSingleLineText(prt);
					ph.verticalOverflow = VerticalWrapMode.Overflow;
				}
				input.placeholder = ph;
				ph.horizontalOverflow = multiline ? HorizontalWrapMode.Wrap : HorizontalWrapMode.Overflow;
			}
			return input;
		}

		/// <summary>
		/// 单行文字框：横向铺满（左右各内缩 14px），纵向固定"一行高"并以父级中线为对称轴。
		/// 不依赖字体 ascent/descent，换字体也不会偏上/偏下。
		/// </summary>
		private static void CenterSingleLineText(RectTransform rt)
		{
			if (rt == null) return;
			float lineHeight = Mathf.Ceil(FontBody * 1.45f);
			rt.anchorMin = new Vector2(0f, 0.5f);
			rt.anchorMax = new Vector2(1f, 0.5f);
			rt.pivot = new Vector2(0.5f, 0.5f);
			rt.offsetMin = new Vector2(14f, -lineHeight * 0.5f);
			rt.offsetMax = new Vector2(-14f, lineHeight * 0.5f);
		}

		/// <summary>大号圆角按钮（带 hover/pressed 变色）。返回 GameObject，便于外部定位。</summary>
		public static GameObject Button(Transform parent, string name, string label, Color color, UnityEngine.Events.UnityAction onClick, int radius = 14)
		{
			UButton button = Bpsim.Mods.ModUiKit.NativeButton(parent, label, null);
			GameObject go = button.gameObject;
			go.name = name;
			button.targetGraphic.color = color;
			if (onClick != null) button.onClick.AddListener(onClick);
			var text = go.GetComponentInChildren<Text>();
			if (text != null)
			{
				text.color = Text;
				Fit(text, 13, Mathf.RoundToInt(FontButton));
			}
			return go;
		}

		/// <summary>改按钮自身那个 "Text" 子物体的文案（不要另建 Label，否则位置会错）。</summary>
		public static void SetButtonText(GameObject button, string text)
		{
			if (button == null) return;
			Transform t = button.transform.Find("Text");
			Text label = t != null ? t.GetComponent<Text>() : null;
			if (label != null) label.text = text;
		}

		/// <summary>把 RectTransform 放到父级顶部一行（x0~x1 归一化，top 为距顶像素，height 固定高）。</summary>
		public static void AnchorTop(RectTransform rt, float x0, float x1, float top, float height)
		{
			rt.anchorMin = new Vector2(x0, 1f);
			rt.anchorMax = new Vector2(x1, 1f);
			rt.pivot = new Vector2(0.5f, 1f);
			rt.offsetMin = new Vector2(0f, -(top + height));
			rt.offsetMax = new Vector2(0f, -top);
		}

		/// <summary>把 RectTransform 放到父级顶部一行（像素内缩：left/right = 距父级左/右边缘的像素）。</summary>
		public static void AnchorTopInset(RectTransform rt, float left, float right, float top, float height)
		{
			rt.anchorMin = new Vector2(0f, 1f);
			rt.anchorMax = new Vector2(1f, 1f);
			rt.pivot = new Vector2(0.5f, 1f);
			rt.offsetMin = new Vector2(left, -(top + height));
			rt.offsetMax = new Vector2(-right, -top);
		}

		public static void Stretch(RectTransform rt, float left, float bottom, float right, float top)
		{
			rt.anchorMin = Vector2.zero;
			rt.anchorMax = Vector2.one;
			rt.pivot = new Vector2(0.5f, 0.5f);
			rt.offsetMin = new Vector2(left, bottom);
			rt.offsetMax = new Vector2(-right, -top);
		}

		/// <summary>
		/// 可滚动文本块（用长简介这种"固定方框装不下"的地方）。
		/// 返回**容器** RectTransform（调用方用它来定位/定尺寸），文本在容器里随滚动上下移动。
		/// 滚轮 / 拖动都能滚（用工程既有的 WorkshopScrollArea），内容没超出时不动。
		/// widthForWrap 需要传"文本可用的像素宽度"（用来估算换行后的高度，避免等高到下一帧）。
		/// </summary>
		public static RectTransform ScrollText(Transform parent, string name, string value, float size, Color color,
			float widthForWrap, float pixelsPerStep)
		{
			RectTransform box = Rect(parent, name);
			// 透明但可命中：拖动滚动要用到它（Image 的 raycast 不看 alpha）
			Image hit = box.gameObject.AddComponent<Image>();
			hit.color = new Color(1f, 1f, 1f, 0f);
			hit.raycastTarget = true;
			box.gameObject.AddComponent<RectMask2D>();   // 超出部分裁掉

			Text text = Label(box, name + "Text", value ?? "", size, TextAnchor.UpperLeft, color);
			text.horizontalOverflow = HorizontalWrapMode.Wrap;
			text.verticalOverflow = VerticalWrapMode.Overflow;   // 允许超出自身框（由外层 RectMask2D 裁剪）

			RectTransform tr = text.rectTransform;
			tr.anchorMin = new Vector2(0f, 1f);
			tr.anchorMax = new Vector2(1f, 1f);
			tr.pivot = new Vector2(0.5f, 1f);

			float contentH = HeightOf(text, value, Mathf.Max(32f, widthForWrap - 12f));
			tr.offsetMin = new Vector2(6f, -contentH);
			tr.offsetMax = new Vector2(-6f, 0f);

			WorkshopScrollArea scroll = box.gameObject.AddComponent<WorkshopScrollArea>();
			scroll.PixelsPerStep = pixelsPerStep;
			scroll.WheelStepsPerNotch = 3;

			float offset = 0f;
			float viewH = 0f;
			scroll.OnStep = delegate (int steps)
			{
				if (viewH <= 0f) viewH = box.rect.height;      // 第一次滚动时视口已经布局好了
				float max = Mathf.Max(0f, contentH - viewH);
				offset = Mathf.Clamp(offset + steps * pixelsPerStep, 0f, max);
				tr.anchoredPosition = new Vector2(0f, offset);
			};
			return box;
		}

		/// <summary>估算换行后的文本高度（给 ScrollText 定高用）。</summary>
		public static float HeightOf(Text text, string value, float width)
		{
			if (text == null) return 0f;
			try
			{
				TextGenerationSettings settings = text.GetGenerationSettings(new Vector2(Mathf.Max(32f, width), 0f));
				float h = text.cachedTextGeneratorForLayout.GetPreferredHeight(value ?? "", settings);
				float scale = 1f;
				Canvas c = text.canvas;
				if (c != null && c.scaleFactor > 0f) scale = c.scaleFactor;
				return h / scale;
			}
			catch { return 0f; }
		}

		private static Font s_font;

		public static Font Font()
		{
			if (s_font != null) return s_font;
			s_font = Bpsim.Mods.ModUiKit.CjkFont;
			return s_font;
		}
	}
}
