using System;
using System.Collections;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Bpsim.UI
{
	public class ToggleSwitch : Selectable, IPointerClickHandler, IEventSystemHandler, ISubmitHandler, ICanvasElement
	{
		[Serializable]
		public class ToggleEvent : UnityEvent<bool>
		{
		}

		[SerializeField]
		private bool m_isOn;

		[SerializeField]
		private Image m_border;

		[SerializeField]
		private Image m_background;

		[SerializeField]
		private Image m_ellipse;

		[SerializeField]
		private Color m_enabledColor;

		[SerializeField]
		private Color m_disabledColor;

		private ToggleEvent m_onValueChanged = new ToggleEvent();
		private Coroutine m_animation;
		private float m_visualProgress;

		private bool m_birthCaptured;
		private Color m_birthEnabled, m_birthDisabled, m_birthBorder, m_birthBackground, m_birthEllipse;

		public bool IsOn
		{
			get
			{
				return m_isOn;
			}
			set
			{
				Set(value);
			}
		}

		public ToggleEvent OnValueChanged => m_onValueChanged;

		Transform ICanvasElement.transform => base.transform;

		protected ToggleSwitch()
		{
		}

		protected override void Start()
		{
			ResolveVisualReferences();
			PlayEffect(instant: true);
		}

		protected override void OnEnable()
		{
			base.OnEnable();
			ResolveVisualReferences();
			PlayEffect(instant: true);
		}

		protected override void OnDisable()
		{
			StopAnimation();
			base.OnDisable();
		}

		public void SetIsOnWithoutNotify(bool value)
		{
			Set(value, sendCallback: false);
		}

		/// <summary>按当前界面配色重刷开关的边框/背景/圆点颜色（由 UiThemeApplicator 调用）。</summary>
		internal void ApplyPalette(UiPalette palette)
		{
			if (palette == null)
			{
				return;
			}
			ResolveVisualReferences();
			if (!m_birthCaptured)
			{
				m_birthCaptured = true;
				m_birthEnabled = m_enabledColor;
				m_birthDisabled = m_disabledColor;
				m_birthBorder = m_border != null ? m_border.color : Color.white;
				m_birthBackground = m_background != null ? m_background.color : Color.white;
				m_birthEllipse = m_ellipse != null ? m_ellipse.color : Color.white;
			}
			if (palette.Id == UiTheme.DefaultId)
			{
				m_enabledColor = m_birthEnabled;
				m_disabledColor = m_birthDisabled;
				if (m_border != null) m_border.color = m_birthBorder;
				if (m_background != null) m_background.color = m_birthBackground;
				if (m_ellipse != null) m_ellipse.color = m_birthEllipse;
				PlayEffect(instant: true);
				return;
			}
			m_enabledColor = palette.Accent;
			Color disabled = palette.Mix(palette.Accent, 0.25f);
			disabled.a = 1f;
			m_disabledColor = disabled;
			if (m_border != null)
			{
				m_border.color = palette.Accent;
			}
			if (m_background != null)
			{
				m_background.color = palette.Shade(1.35f);
			}
			if (m_ellipse != null)
			{
				m_ellipse.color = Color.white;
			}
			PlayEffect(instant: true);
		}

		private void Set(bool value, bool sendCallback = true)
		{
			if (this == null)
			{
				return;
			}
			if (m_isOn != value)
			{
				m_isOn = value;
				PlayEffect(instant: false);
				if (sendCallback)
				{
					m_onValueChanged.Invoke(m_isOn);
				}
			}
		}

		private void PlayEffect(bool instant)
		{
			if (this == null)
			{
				return;
			}
			StopAnimation();
			if (!isActiveAndEnabled) return;
			float target = m_isOn ? 1f : 0f;
			if (instant || Mathf.Approximately(m_visualProgress, target))
			{
				PlayAnimation(target);
				return;
			}
			m_animation = StartCoroutine(AnimateTo(target));
		}

		private void StopAnimation()
		{
			if (m_animation == null) return;
			if (this != null)
			{
				StopCoroutine(m_animation);
			}
			m_animation = null;
		}

		private IEnumerator AnimateTo(float target)
		{
			const float duration = 0.2f;
			float start = m_visualProgress;
			float startTime = Time.unscaledTime;
			while (Time.unscaledTime - startTime < duration)
			{
				PlayAnimation(Mathf.Lerp(start, target, (Time.unscaledTime - startTime) / duration));
				yield return null;
			}
			PlayAnimation(target);
			m_animation = null;
		}

		private void ResolveVisualReferences()
		{
			if (m_background == null)
			{
				m_background = base.transform.Find("Background")?.GetComponent<Image>();
			}
			if (m_ellipse == null)
			{
				m_ellipse = base.transform.Find("Ellipse")?.GetComponent<Image>();
			}
		}

		private void PlayAnimation(float t)
		{
			m_visualProgress = t;
			if (!isActiveAndEnabled || m_background == null || m_ellipse == null
				|| !m_background.isActiveAndEnabled || !m_ellipse.isActiveAndEnabled)
			{
				return;
			}
			CanvasRenderer backgroundRenderer = m_background.canvasRenderer;
			CanvasRenderer ellipseRenderer = m_ellipse.canvasRenderer;
			RectTransform ellipseTransform = m_ellipse.rectTransform;
			if (backgroundRenderer == null || ellipseRenderer == null || ellipseTransform == null)
			{
				return;
			}
			backgroundRenderer.SetAlpha(t);
			ellipseRenderer.SetColor(Color.Lerp(m_disabledColor, m_enabledColor, t));
			ellipseTransform.anchoredPosition = ellipseTransform.anchoredPosition.WithX(-50f + 100f * t);
		}

		private void InternalToggle()
		{
			if (IsActive() && IsInteractable())
			{
				Set(!m_isOn);
			}
		}

		public virtual void OnPointerClick(PointerEventData eventData)
		{
			if (eventData.button == PointerEventData.InputButton.Left)
			{
				InternalToggle();
			}
		}

		public virtual void OnSubmit(BaseEventData eventData)
		{
			InternalToggle();
		}

		public void Rebuild(CanvasUpdate executing)
		{
		}

		public void LayoutComplete()
		{
		}

		public void GraphicUpdateComplete()
		{
		}
	}
}
