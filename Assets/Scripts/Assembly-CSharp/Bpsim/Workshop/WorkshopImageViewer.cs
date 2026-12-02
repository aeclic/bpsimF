using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UButton = UnityEngine.UI.Button;

namespace Bpsim.Workshop
{
	/// <summary>
	/// 工坊里的"看图"浮层：点开封面后可以自由观看 —— 拖动平移、滚轮/双指缩放、Esc 或点背景/关闭按钮退出。
	/// 挂在工坊页面之下（页面隐藏时会一起隐藏），最上层渲染（overrideSorting + 高 sortingOrder）。
	/// </summary>
	public class WorkshopImageViewer : MonoBehaviour
	{
		private const float MinScale = 0.1f;
		private const float MaxScale = 40f;

		private RectTransform m_view;
		private RectTransform m_imgRect;
		private Texture2D m_tex;
		private UnityEngine.Sprite m_sprite;
		private float m_scale = 1f;
		private Vector2 m_pos = Vector2.zero;
		private bool m_dragging;
		private float m_dragStartDistance;
		private float m_pinchStartScale = 1f;

		/// <summary>打开看图浮层。tex 为要显示的贴图（例如封面缓存里的那张）。</summary>
		public static WorkshopImageViewer Show(Texture2D tex, string title, Transform parent)
		{
			if (tex == null || parent == null) return null;
			GameObject host = new GameObject("WorkshopImageViewer", typeof(RectTransform));
			host.transform.SetParent(parent, false);
			WorkshopImageViewer v = host.AddComponent<WorkshopImageViewer>();
			v.Build(tex, title);
			return v;
		}

		private void Build(Texture2D tex, string title)
		{
			m_tex = tex;

			Canvas canvas = gameObject.AddComponent<Canvas>();
			canvas.overrideSorting = true;
			// 比工坊页（TopSortingOrder）再高一点：否则工坊页把根画布提到最高后，这个嵌套画布会被压在下面。
			canvas.sortingOrder = WorkshopInterface.TopSortingOrder + 10;
			gameObject.AddComponent<GraphicRaycaster>();
			CanvasScaler scaler = gameObject.AddComponent<CanvasScaler>();
			scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
			scaler.referenceResolution = new Vector2(1920f, 1080f);
			scaler.matchWidthOrHeight = 1f;

			RectTransform root = (RectTransform)transform;
			root.anchorMin = Vector2.zero;
			root.anchorMax = Vector2.one;
			root.offsetMin = Vector2.zero;
			root.offsetMax = Vector2.zero;

			// 背景（点它关闭）
			Image backdrop = NewImage(root, "Backdrop", new Color(0f, 0f, 0f, 0.92f));
			Full(backdrop.rectTransform);
			UButton backBtn = backdrop.gameObject.AddComponent<UButton>();
			backBtn.targetGraphic = backdrop;
			backBtn.transition = Selectable.Transition.None;
			backBtn.onClick.AddListener(Hide);

			// 图片容器（拖动平移）
			m_view = (RectTransform)new GameObject("View", typeof(RectTransform)).transform;
			m_view.SetParent(root, false);
			m_view.anchorMin = new Vector2(0.5f, 0.5f);
			m_view.anchorMax = new Vector2(0.5f, 0.5f);
			m_view.pivot = new Vector2(0.5f, 0.5f);
			m_view.anchoredPosition = Vector2.zero;

			m_sprite = UnityEngine.Sprite.Create(tex, new Rect(0f, 0f, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f);
			Image img = NewImage(m_view, "Image", Color.white);
			img.sprite = m_sprite;
			img.type = Image.Type.Simple;
			img.preserveAspect = true;
			img.raycastTarget = true;
			m_imgRect = img.rectTransform;
			m_imgRect.anchorMin = new Vector2(0.5f, 0.5f);
			m_imgRect.anchorMax = new Vector2(0.5f, 0.5f);
			m_imgRect.pivot = new Vector2(0.5f, 0.5f);
			m_imgRect.anchoredPosition = Vector2.zero;
			// 关键：把图片矩形设成贴图的原始像素尺寸 —— 否则 RectTransform 是默认的 100x100，
			// 再大的图也会被塞成一小块（这就是"预览默认大小太小"的原因）。
			m_imgRect.sizeDelta = new Vector2(Mathf.Max(1f, tex.width), Mathf.Max(1f, tex.height));

			// 拖动（在图片上按住拖）
			EventTrigger trigger = img.gameObject.AddComponent<EventTrigger>();
			AddTrigger(trigger, EventTriggerType.BeginDrag, delegate (BaseEventData d) { m_dragging = true; });
			AddTrigger(trigger, EventTriggerType.Drag, delegate (BaseEventData d)
			{
				PointerEventData pe = d as PointerEventData;
				if (pe == null) return;
				float s = Scaler();
				m_pos += new Vector2(pe.delta.x, pe.delta.y) / Mathf.Max(0.01f, s);
			});
			AddTrigger(trigger, EventTriggerType.EndDrag, delegate (BaseEventData d) { m_dragging = false; });

			// 标题 + 操作提示 + 关闭
			Text titleText = NewText(root, "Title", title ?? "", 26f, TextAnchor.MiddleLeft);
			RectTransform tr = titleText.rectTransform;
			tr.anchorMin = new Vector2(0f, 1f); tr.anchorMax = new Vector2(1f, 1f); tr.pivot = new Vector2(0.5f, 1f);
			tr.offsetMin = new Vector2(28f, -78f); tr.offsetMax = new Vector2(-220f, -18f);

			Text hint = NewText(root, "Hint",
				WorkshopPlatform.Text("拖动平移 · 滚轮/双指缩放 · Esc 或点背景关闭", "drag to pan · wheel/pinch to zoom · Esc or click background to close"),
				18f, TextAnchor.MiddleLeft);
			hint.color = new Color(0.75f, 0.8f, 0.88f, 1f);
			RectTransform hr = hint.rectTransform;
			hr.anchorMin = new Vector2(0f, 0f); hr.anchorMax = new Vector2(1f, 0f); hr.pivot = new Vector2(0.5f, 0f);
			hr.offsetMin = new Vector2(28f, 18f); hr.offsetMax = new Vector2(-220f, 62f);

			GameObject closeBtn = NewButton(root, WorkshopPlatform.Text("关闭", "Close"), Hide);
			RectTransform cr = (RectTransform)closeBtn.transform;
			cr.anchorMin = new Vector2(1f, 1f); cr.anchorMax = new Vector2(1f, 1f); cr.pivot = new Vector2(1f, 1f);
			cr.anchoredPosition = new Vector2(-24f, -18f);
			cr.sizeDelta = new Vector2(170f, 54f);

			// 初始缩放：让图片尽量铺满屏幕（留一点边距）；小图会被放大到接近满屏
			float vw = 1920f * 0.96f;
			float vh = 1080f * 0.86f;
			float fit = Mathf.Min(vw / Mathf.Max(1f, tex.width), vh / Mathf.Max(1f, tex.height));
			m_scale = Mathf.Clamp(fit, MinScale, MaxScale);
		}

		private void Update()
		{
			// Esc 关闭
			if (Input.GetKeyDown(KeyCode.Escape)) { Hide(); return; }

			// 滚轮缩放（桌面）：可放大到 40×（相对原始像素），够看清细节
			float scroll = Input.mouseScrollDelta.y;
			if (Mathf.Abs(scroll) > 0.001f) Zoom(1f + scroll * 0.15f);

			// 双指缩放（触屏）
			if (Input.touchCount == 2)
			{
				Touch a = Input.GetTouch(0);
				Touch b = Input.GetTouch(1);
				float d = Vector2.Distance(a.position, b.position);
				if (a.phase == TouchPhase.Began || b.phase == TouchPhase.Began)
				{
					m_dragStartDistance = d;
					m_pinchStartScale = m_scale;
				}
				else if (m_dragStartDistance > 1f)
				{
					Zoom((d / m_dragStartDistance) * m_pinchStartScale / Mathf.Max(0.0001f, m_scale));
				}
			}

			// 应用缩放与位移
			m_view.localScale = new Vector3(m_scale, m_scale, 1f);
			m_view.anchoredPosition = m_pos;
		}

		private void Zoom(float factor)
		{
			m_scale = Mathf.Clamp(m_scale * factor, MinScale, MaxScale);
		}

		private float Scaler()
		{
			Canvas c = GetComponent<Canvas>();
			return (c != null && c.scaleFactor > 0f) ? c.scaleFactor : 1f;
		}

		private void Hide()
		{
			Destroy(gameObject);
		}

		private void OnDestroy()
		{
			if (m_sprite != null) { Destroy(m_sprite); m_sprite = null; }
			// 贴图由工坊的封面缓存持有，这里不销毁，避免下次打开时变成"已销毁"对象
			m_tex = null;
		}

		// ===== 小工具 =====

		private static Image NewImage(Transform parent, string name, Color color)
		{
			GameObject go = new GameObject(name, typeof(RectTransform));
			go.transform.SetParent(parent, false);
			Image img = go.AddComponent<Image>();
			img.color = color;
			return img;
		}

		private static Text NewText(Transform parent, string name, string value, float size, TextAnchor anchor)
		{
			GameObject go = new GameObject(name, typeof(RectTransform));
			go.transform.SetParent(parent, false);
			Text t = go.AddComponent<Text>();
			t.font = WorkshopUi.Font();
			t.fontSize = Mathf.RoundToInt(size);
			t.text = value;
			t.alignment = anchor;
			t.color = Color.white;
			t.raycastTarget = false;
			t.horizontalOverflow = HorizontalWrapMode.Wrap;
			t.verticalOverflow = VerticalWrapMode.Truncate;
			return t;
		}

		private static GameObject NewButton(Transform parent, string label, UnityEngine.Events.UnityAction onClick)
		{
			GameObject go = WorkshopUi.Button(parent, "ViewerBtn", label, WorkshopUi.Neutral, onClick);
			return go;
		}

		private static void Full(RectTransform rt)
		{
			rt.anchorMin = Vector2.zero;
			rt.anchorMax = Vector2.one;
			rt.pivot = new Vector2(0.5f, 0.5f);
			rt.offsetMin = Vector2.zero;
			rt.offsetMax = Vector2.zero;
		}

		private static void AddTrigger(EventTrigger trigger, EventTriggerType type, UnityEngine.Events.UnityAction<BaseEventData> action)
		{
			if (trigger == null) return;
			EventTrigger.Entry e = new EventTrigger.Entry();
			e.eventID = type;
			e.callback.AddListener(action);
			trigger.triggers.Add(e);
		}
	}
}
