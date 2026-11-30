using Bpsim.Parts;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Bpsim.UI
{
	/// <summary>建造和运行共用的模拟速度滑条。</summary>
	internal class HudSlider : MonoBehaviour, IPointerDownHandler, IDragHandler
	{
		private const float KnobInset = 12f;

		private RectTransform m_track;
		private Image m_trackImage;
		private RectTransform m_knob;
		private Text m_label;

		internal float Value => (PartManager.Instance?.SimulationSpeed ?? 1f) / PartManager.MaxSimulationSpeed;
		internal string LabelText => m_label.text;

		internal void Initialize(RectTransform track, RectTransform knob, Text label)
		{
			m_track = track;
			m_trackImage = track.GetComponent<Image>();
			m_knob = knob;
			m_label = label;
			RefreshVisual();
		}

		internal void ApplyPalette(UiPalette palette)
		{
			Color track = palette.Shade(1.7f);
			track.a = 0.95f;
			m_trackImage.color = track;
			m_label.color = palette.AccentBright;
		}

		internal void SetValue(float value)
		{
			PartManager manager = PartManager.Instance;
			if (manager == null)
			{
				return;
			}
			manager.SimulationSpeed = Mathf.Clamp01(value) * PartManager.MaxSimulationSpeed;
			RefreshVisual();
		}

		public void OnPointerDown(PointerEventData eventData)
		{
			DragTo(eventData);
		}

		public void OnDrag(PointerEventData eventData)
		{
			DragTo(eventData);
		}

		private float Travel => Mathf.Max(1f, m_track.rect.width - KnobInset * 2f);

		private void DragTo(PointerEventData eventData)
		{
			if (RectTransformUtility.ScreenPointToLocalPointInRectangle(m_track, eventData.position, eventData.pressEventCamera, out Vector2 local))
			{
				float fromLeft = local.x - m_track.rect.xMin;
				SetValue((fromLeft - KnobInset) / Travel);
			}
		}

		private void RefreshVisual()
		{
			float value = Value;
			m_knob.anchoredPosition = new Vector2(KnobInset + Travel * value, 0f);
			m_label.text = Mathf.RoundToInt(value * PartManager.MaxSimulationSpeed * 100f) + "%";
		}
	}
}
