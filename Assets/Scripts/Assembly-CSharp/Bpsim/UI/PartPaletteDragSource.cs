using System;
using Bpsim.Parts;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Bpsim.UI
{
	/// <summary>
	/// Drag source for a row in the build part palette.  The normal click still
	/// selects the row; only a completed drag performs a placement.
	/// </summary>
	internal sealed class PartPaletteDragSource : MonoBehaviour, IPointerClickHandler, IBeginDragHandler, IDragHandler, IEndDragHandler
	{
		private PartSelector m_selector;
		private PartType m_partType;
		private int? m_pointerId;
		private PartScene m_scene;
		private int m_layer;
		private PartTypeInfo m_typeInfo;
		private int m_rotation;
		private bool m_flipped;
		private RectTransform m_preview;
		private CanvasGroup m_previewCanvasGroup;

		internal void Initialize(PartSelector selector, PartType partType)
		{
			m_selector = selector;
			m_partType = partType;
		}

		public void OnPointerClick(PointerEventData eventData)
		{
			if (eventData.button == PointerEventData.InputButton.Left && !eventData.dragging
				&& !UserInterface.Instance.SceneScreen.IsInterruptedTouch(eventData, allowOutside: true))
			{
				m_selector.SelectForPlacement(m_partType);
			}
		}

		public void OnBeginDrag(PointerEventData eventData)
		{
			if (m_pointerId.HasValue || eventData.button != PointerEventData.InputButton.Left || !QuickBuildDrag.CanStart(m_selector)) return;
			UserInterface ui = UserInterface.Instance;
			if (ui.SceneScreen.IsInterruptedTouch(eventData, allowOutside: true)) return;
			eventData.eligibleForClick = false;
			m_selector.SelectForPlacement(m_partType);
			m_pointerId = eventData.pointerId;
			m_scene = PartManager.Instance.ActiveScene;
			m_layer = m_scene.Unmanaged.ActiveLayer;
			m_typeInfo = m_selector.GetDragPart(m_partType, out m_rotation, out m_flipped);

			var preview = new GameObject("PaletteDragPreview", typeof(RectTransform), typeof(CanvasGroup));
			preview.transform.SetParent(ui.Canvas.transform, false);
			m_previewCanvasGroup = preview.GetComponent<CanvasGroup>();
			m_previewCanvasGroup.blocksRaycasts = false;
			m_preview = (RectTransform)preview.transform;
			m_preview.anchorMin = m_preview.anchorMax = m_preview.pivot = new Vector2(0.5f, 0.5f);
			RectTransform sourceIcon = (RectTransform)transform.Find("PartIcon");
			var icon = (RectTransform)Instantiate(sourceIcon, m_preview, false);
			icon.name = "PartIcon";
			icon.anchorMin = icon.anchorMax = icon.pivot = new Vector2(0.5f, 0.5f);
			icon.anchoredPosition = Vector2.zero;
			icon.sizeDelta = sourceIcon.rect.size;
			icon.localScale = sourceIcon.localScale;
			icon.localRotation = sourceIcon.localRotation;
			m_preview.sizeDelta = sourceIcon.rect.size;
			OnDrag(eventData);
		}

		public void OnDrag(PointerEventData eventData)
		{
			if (m_pointerId != eventData.pointerId) return;
			if (!CanContinue(eventData))
			{
				ClearPreview();
				return;
			}
			var canvas = UserInterface.Instance.Canvas;
			var parent = (RectTransform)canvas.transform;
			if (RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, eventData.position, canvas.worldCamera, out Vector2 local))
			{
				m_preview.anchoredPosition = local;
			}
			bool valid = QuickBuildDrag.IsScenePoint(eventData.position) && QuickBuildDrag.CanPlaceFromPalette(m_typeInfo, eventData.position);
			m_previewCanvasGroup.alpha = valid ? 1f : 0.55f;
		}

		public void OnEndDrag(PointerEventData eventData)
		{
			if (m_pointerId != eventData.pointerId) return;
			if (CanContinue(eventData) && QuickBuildDrag.IsScenePoint(eventData.position))
			{
				QuickBuildDrag.PlaceFromPalette(m_typeInfo, m_rotation, m_flipped, eventData.position);
			}
			ClearPreview();
		}

		private bool CanContinue(PointerEventData eventData)
		{
			return QuickBuildDrag.CanStart(m_selector) && PartManager.Instance.ActiveScene == m_scene && m_scene.Unmanaged.ActiveLayer == m_layer
				&& UserInterface.Instance.BuildTool.CurrentTool == BuildTool.None && !UserInterface.Instance.SceneScreen.IsInterruptedTouch(eventData, allowOutside: true);
		}

		private void OnDisable() => ClearPreview();

		private void ClearPreview()
		{
			if (m_preview != null) Destroy(m_preview.gameObject);
			m_preview = null;
			m_previewCanvasGroup = null;
			m_pointerId = null;
			m_scene = null;
		}
	}

	/// <summary>Shared build drag input and placement.</summary>
	internal static class QuickBuildDrag
	{
		internal static Vector2Int GetSceneDropCell(Vector2Int source, Vector2 press, Vector2 pointer, bool gridless)
		{
			return gridless ? source + Vector2Int.RoundToInt(pointer - press) : Vector2Int.RoundToInt(pointer);
		}

		internal static void CommitSceneDrop(PartScene scene, Entity part, Vector2Int cell, in PartFreeTransform freeTransform, Action recordUndo)
		{
			ref PartSceneUnmanaged grid = ref scene.Unmanaged;
			EntityManager manager = grid.EntityManager;
			if (!grid.CanEdit || !manager.Exists(part) || grid.GetPartLayer(part) != grid.ActiveLayer)
			{
				return;
			}
			PartTransform pose = manager.GetComponentData<PartTransform>(part);
			bool changesCell = pose.X != cell.x || pose.Y != cell.y;
			if (changesCell && !grid.TryMovePart(part, cell.x, cell.y, recordUndo))
			{
				return;
			}
			if (!math.all(grid.GetPartFreeTransform(part).Offset == freeTransform.Offset))
			{
				if (!changesCell) recordUndo?.Invoke();
				grid.TrySetPartFree(part, freeTransform);
			}
			grid.Update();
			UserInterface.Instance.PartSelector.SelectDraggedPart(scene, part);
		}

		internal static bool IsScenePoint(Vector2 screenPoint)
		{
			if (IsMagnifierPreviewing())
			{
				return false;
			}
			SceneScreen screen = UserInterface.Instance != null ? UserInterface.Instance.SceneScreen : null;
			if (screen == null || !RectTransformUtility.RectangleContainsScreenPoint((RectTransform)screen.transform, screenPoint, null))
			{
				return false;
			}
			if (EventSystem.current == null)
			{
				return true;
			}
			return EventSystem.current.IsPointerOverUIObject(screenPoint, out RaycastResult hit)
				&& hit.gameObject == screen.gameObject;
		}

		internal static bool IsPalettePoint(Vector2 screenPoint)
		{
			if (IsMagnifierPreviewing())
			{
				return false;
			}
			PartSelector selector = UserInterface.Instance != null ? UserInterface.Instance.PartSelector : null;
			if (selector == null || !RectTransformUtility.RectangleContainsScreenPoint((RectTransform)selector.transform, screenPoint, null))
			{
				return false;
			}
			if (EventSystem.current == null)
			{
				return true;
			}
			return EventSystem.current.IsPointerOverUIObject(screenPoint, out RaycastResult hit)
				&& (hit.gameObject == selector.gameObject || hit.gameObject.transform.IsChildOf(selector.transform));
		}

		internal static bool CanStart(PartSelector selector)
		{
			PartManager manager = PartManager.Instance;
			return !IsMagnifierPreviewing() && selector != null && manager != null && manager.HasActiveScene() && !manager.IsSimulating
				&& manager.ActiveScene.Unmanaged.CanEdit;
		}

		internal static bool CanStartScene()
		{
			PartManager manager = PartManager.Instance;
			return !IsMagnifierPreviewing() && manager != null && manager.HasActiveScene() && !manager.IsSimulating
				&& manager.ActiveScene.Unmanaged.CanEdit;
		}

		internal static bool IsMagnifierPreviewing()
		{
			UserInterface userInterface = UserInterface.Instance;
			return userInterface != null && userInterface.IsMagnifierPreviewing;
		}

		internal static bool PlaceFromPalette(PartTypeInfo typeInfo, int rotation, bool flipped, Vector2 screenPoint)
		{
			if (IsMagnifierPreviewing())
			{
				return false;
			}
			PartManager manager = PartManager.Instance;
			if (manager == null || manager.IsSimulating || !manager.HasActiveScene())
			{
				return false;
			}
			PartScene scene = manager.ActiveScene;
			if (!scene.Unmanaged.CanEdit)
			{
				return false;
			}
			Entity prefab = manager.EntitySpawner.FindPrefab(typeInfo);
			if (prefab == Entity.Null)
			{
				return false;
			}
			Vector3 world = SceneCamera.Instance.Camera.ScreenToWorldPoint(screenPoint);
			int x = Mathf.RoundToInt(world.x);
			int y = Mathf.RoundToInt(world.y);
			if (!scene.Unmanaged.CanPlaceBuildPartAt(x, y, typeInfo, overlay: true)) return false;
			Vector2 raw = new Vector2(world.x, world.y);
			Vector2Int cell = new Vector2Int(x, y);
			Vector2 offset = scene.GridlessEnabled
				? new Vector2(Mathf.Clamp(raw.x - cell.x, -0.49f, 0.49f), Mathf.Clamp(raw.y - cell.y, -0.49f, 0.49f))
				: Vector2.zero;
			bool autoAlign = !UserInterface.Instance.PartSelector.TryGetDraggedRotation(typeInfo.PartType, out float freeRotation);
			PartCreationRequest request = new PartCreationRequest(prefab, scene.SceneID, typeInfo, x, y, rotation, flipped)
				.WithFreeTransform(new PartFreeTransform
				{
					Offset = new float2(offset.x, offset.y),
					RotationDegrees = freeRotation,
					Scale = new float2(1f, 1f)
				})
				.WithLayer(scene.Unmanaged.ActiveLayer)
				.WithAutoAlign(autoAlign);
			scene.Unmanaged.EntityManager.CompleteAllTrackedJobs();
			// Overlay is intentional here: quickbuild palette drops replace an
			// existing part inside a frame, matching BPLE's construction UI.
			UserInterface.Instance?.BuildTool?.Record("拖放部件");
			bool placed = scene.Unmanaged.PlacePartAt(request, overlay: true);
			scene.Unmanaged.Update();
			if (placed && scene.Unmanaged.FindPartGridAt(x, y, out PartGridInfo grid))
			{
				Entity part = BasePart.IsContainer(typeInfo) ? grid.PartContainer : grid.Part;
				UserInterface.Instance.PartSelector.SelectDraggedPart(scene, part);
			}
			return placed;
		}

		internal static bool CanPlaceFromPalette(PartTypeInfo typeInfo, Vector2 screenPoint)
		{
			PartManager manager = PartManager.Instance;
			if (manager.EntitySpawner.FindPrefab(typeInfo) == Entity.Null) return false;
			Vector3 world = SceneCamera.Instance.Camera.ScreenToWorldPoint(screenPoint);
			return manager.ActiveScene.Unmanaged.CanPlaceBuildPartAt(Mathf.RoundToInt(world.x), Mathf.RoundToInt(world.y), typeInfo, overlay: true);
		}

		internal static bool RemoveScenePart(PartScene scene, Entity part)
		{
			if (IsMagnifierPreviewing())
			{
				return false;
			}
			if (scene == null || part == Entity.Null || !scene.Unmanaged.EntityManager.Exists(part)
				|| scene.Unmanaged.GetPartLayer(part) != scene.Unmanaged.ActiveLayer)
			{
				return false;
			}
			EntityManager entityManager = scene.Unmanaged.EntityManager;
			PartTransform transform = entityManager.GetComponentData<PartTransform>(part);
			PartTypeInfo typeInfo = entityManager.GetComponentData<PartTypeValue>(part).Value;
			UserInterface.Instance?.BuildTool?.Record("删除部件");
			bool removed = scene.Unmanaged.RemovePartAt(transform.X, transform.Y, typeInfo.PartType, typeInfo.PartIndex);
			if (removed)
			{
				scene.Unmanaged.Update();
			}
			return removed;
		}
	}
}
