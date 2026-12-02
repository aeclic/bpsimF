using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Bpsim.UI
{
	internal static class ConfirmationModal
	{
		internal static void Open(UserInterface root, string name, string title, string message,
			string confirmLabel, UnityAction onConfirm)
		{
			Button template = root.ActionBar.TemplateButton;
			Font font = template.transform.Find("Text").GetComponent<Text>().font;
			Open(root.SubCanvas.transform, template, font, name, title, message, confirmLabel, onConfirm);
		}

		internal static GameObject Open(Transform parent, Button template, Font font,
			string name, string title, string message, string confirmLabel, UnityAction onConfirm)
		{
			Transform existing = parent.Find(name);
			if (existing != null)
			{
				return existing.gameObject;
			}
			GameObject overlay = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
			overlay.transform.SetParent(parent, false);
			overlay.transform.SetAsLastSibling();
			RectTransform overlayRect = (RectTransform)overlay.transform;
			overlayRect.anchorMin = Vector2.zero;
			overlayRect.anchorMax = Vector2.one;
			overlayRect.offsetMin = Vector2.zero;
			overlayRect.offsetMax = Vector2.zero;
			Image backdrop = overlay.GetComponent<Image>();
			backdrop.color = UiTheme.Current.Backdrop;
			backdrop.raycastTarget = true;

			GameObject panel = new GameObject("Panel", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
			panel.transform.SetParent(overlay.transform, false);
			RectTransform panelRect = (RectTransform)panel.transform;
			panelRect.anchorMin = new Vector2(0.5f, 0.5f);
			panelRect.anchorMax = new Vector2(0.5f, 0.5f);
			panelRect.sizeDelta = new Vector2(460f, 220f);
			panel.GetComponent<Image>().color = UiTheme.Current.Panel;
			CreateModalText(panel.transform, font, "Title", title, 28, new Vector2(0f, 62f), new Vector2(400f, 48f));
			CreateModalText(panel.transform, font, "Message", message, 20, new Vector2(0f, 10f), new Vector2(420f, 66f));
			Button cancel = CreateModalButton(template, panel.transform, font, "Cancel", "取消",
				new Vector2(-100f, -65f), UiTheme.Current.ButtonMuted, () => Close(overlay));
			Button confirm = CreateModalButton(template, panel.transform, font, "Confirm", confirmLabel,
				new Vector2(100f, -65f), UiTheme.Current.DangerStrong, () =>
				{
					if (!overlay.activeSelf)
					{
						return;
					}
					Close(overlay);
					onConfirm();
				});
			cancel.navigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnRight = confirm };
			confirm.navigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnLeft = cancel };
			EventSystem.current?.SetSelectedGameObject(cancel.gameObject);
			return overlay;
		}

		internal static void Close(GameObject overlay)
		{
			overlay.SetActive(false);
			Object.Destroy(overlay);
		}

		private static void CreateModalText(Transform parent, Font font, string name, string value, int fontSize, Vector2 position, Vector2 size)
		{
			GameObject textObject = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
			textObject.transform.SetParent(parent, false);
			RectTransform rect = (RectTransform)textObject.transform;
			rect.anchorMin = new Vector2(0.5f, 0.5f);
			rect.anchorMax = new Vector2(0.5f, 0.5f);
			rect.anchoredPosition = position;
			rect.sizeDelta = size;
			Text text = textObject.GetComponent<Text>();
			text.text = value;
			text.supportRichText = false;
			text.resizeTextForBestFit = true;
			text.resizeTextMinSize = 14;
			text.resizeTextMaxSize = fontSize;
			text.font = font;
			text.fontSize = fontSize;
			text.alignment = TextAnchor.MiddleCenter;
			text.color = Color.white;
			text.raycastTarget = false;
		}

		private static Button CreateModalButton(Button template, Transform parent, Font font, string name, string label, Vector2 position, Color color, UnityAction action)
		{
			Button button = Object.Instantiate(template, parent, false);
			button.name = name;
			button.onClick.RemoveAllListeners();
			button.transition = Selectable.Transition.None;
			button.transform.SetAsLastSibling();
			RectTransform rect = (RectTransform)button.transform;
			rect.anchorMin = new Vector2(0.5f, 0.5f);
			rect.anchorMax = new Vector2(0.5f, 0.5f);
			rect.pivot = new Vector2(0.5f, 0.5f);
			rect.anchoredPosition = position;
			rect.sizeDelta = new Vector2(150f, 52f);
			Image plate = button.GetComponent<Image>();
			if (plate != null)
			{
				plate.sprite = null;
				plate.type = Image.Type.Simple;
				plate.color = color;
			}
			Transform iconTransform = button.transform.Find("Icon");
			if (iconTransform != null)
			{
				iconTransform.gameObject.SetActive(false);
			}
			Transform labelTransform = button.transform.Find("Text");
			Text text = labelTransform != null ? labelTransform.GetComponent<Text>() : null;
			if (text != null)
			{
				labelTransform.gameObject.SetActive(true);
				text.text = label;
				text.font = font;
				text.fontSize = 20;
				text.color = Color.white;
				text.alignment = TextAnchor.MiddleCenter;
			}
			button.onClick.AddListener(action);
			return button;
		}
	}
}
