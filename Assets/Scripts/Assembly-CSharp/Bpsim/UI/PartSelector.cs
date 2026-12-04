using System;
using System.Collections.Generic;
using Bpsim.Parts;
using Bpsim.Rendering;
using Unity.Entities;
using UnityEngine;
using UnityEngine.UI;

namespace Bpsim.UI
{
	internal class PartSelector : MonoBehaviour
	{
		[SerializeField]
		private GameObject m_itemTemplate;

		[SerializeField]
		private CustomPartSelector m_customPartSelectorTemplate;

		[SerializeField]
		private GameObject m_content;

		[SerializeField]
		private ToggleGroup m_toggleGroup;

		private PartType m_partType;

		private Dictionary<PartType, int> m_indexMap;

		private Dictionary<PartType, int> m_rotationMap;

		private Dictionary<PartType, bool> m_flippedMap;

		private readonly Dictionary<PartType, float> m_draggedRotations = new Dictionary<PartType, float>();

		private Dictionary<PartType, GameObject> m_itemMap;

		public PartType PartType => m_partType;

		public int PartIndex => m_indexMap != null && m_indexMap.TryGetValue(m_partType, out int idx) ? idx : 0;

		public int Rotation => m_rotationMap != null && m_rotationMap.TryGetValue(m_partType, out int rot) ? rot : 0;

		public bool Flipped => m_flippedMap != null && m_flippedMap.TryGetValue(m_partType, out bool flip) && flip;

		private void Start()
		{
			m_indexMap = new Dictionary<PartType, int>();
			m_rotationMap = new Dictionary<PartType, int>();
			m_flippedMap = new Dictionary<PartType, bool>();
			m_itemMap = new Dictionary<PartType, GameObject>();
			SyncPartRows();
			PartVariants.Changed += RefreshLabels;
			Bpsim.Mods.ModPartRegistry.Changed += SyncPartRows;
			RefreshLabels();
			ScrollRect scroll = m_content.GetComponentInParent<ScrollRect>();
			if (scroll != null)
			{
				scroll.scrollSensitivity = 35f;
				scroll.decelerationRate = 0.35f;
			}
		}

		private void OnDestroy()
		{
			PartVariants.Changed -= RefreshLabels;
			Bpsim.Mods.ModPartRegistry.Changed -= SyncPartRows;
		}

		/// <summary>同步建造列表行：既铺原版部件，也在 Mod 动态注册/卸载自定义顶级类型时增量增删行。</summary>
		private void SyncPartRows()
		{
			if (m_itemMap == null || PartManager.Instance == null || PartManager.Instance.Factory == null)
			{
				return;
			}
			PartCollection<ManagedPart> partCollection = PartManager.Instance.Factory.PartCollection;
			if (partCollection == null)
			{
				return;
			}
			HashSet<PartType> liveTypes = new HashSet<PartType>();
			foreach (PartType partType in partCollection.PartTypes)
			{
				liveTypes.Add(partType);
				if (!m_itemMap.TryGetValue(partType, out GameObject existing) || existing == null)
				{
					if (!m_indexMap.ContainsKey(partType)) m_indexMap[partType] = 0;
					if (!m_rotationMap.ContainsKey(partType)) m_rotationMap[partType] = 0;
					if (!m_flippedMap.ContainsKey(partType)) m_flippedMap[partType] = false;
					m_itemMap[partType] = CreateItem(partType);
				}
				else
				{
					// 刷新图标（例如自定义类型先注册类型再注册 0 号变体与图标时补刷新）。
					RectTransform icon = (RectTransform)existing.transform.Find("PartIcon");
					int curIdx = m_indexMap.TryGetValue(partType, out int idx) ? idx : 0;
					SetRenderedIcon(icon, new PartTypeInfo(partType, curIdx), partType == PartType.SkinPart);
				}
			}

			List<PartType> stale = null;
			foreach (KeyValuePair<PartType, GameObject> kv in m_itemMap)
			{
				if (!liveTypes.Contains(kv.Key))
				{
					stale ??= new List<PartType>();
					stale.Add(kv.Key);
				}
			}
			if (stale != null)
			{
				for (int i = 0; i < stale.Count; i++)
				{
					PartType removed = stale[i];
					if (m_itemMap.TryGetValue(removed, out GameObject go) && go != null)
					{
						UnityEngine.Object.Destroy(go);
					}
					m_itemMap.Remove(removed);
					m_indexMap.Remove(removed);
					m_rotationMap.Remove(removed);
					m_flippedMap.Remove(removed);
				}
			}
			RefreshLabels();
		}

		private void RefreshLabels()
		{
			if (m_itemMap == null)
			{
				// Changed 可能在 Start 之前就触发（PartFactory 重建部件目录时会 Clear）。
				return;
			}
			foreach (KeyValuePair<PartType, GameObject> kv in m_itemMap)
			{
				GameObject item = kv.Value;
				if (item == null)
				{
					continue;
				}
				Transform name = item.transform.Find("Name");
				if (name == null)
				{
					continue;
				}
				Text text = name.GetComponent<Text>();
				if (text != null)
				{
					text.text = Label(kv.Key);
				}
			}
		}

		private GameObject CreateItem(PartType partType)
		{
			GameObject obj = UnityEngine.Object.Instantiate(m_itemTemplate);
			obj.name = $"Item_{(int)partType}";
			obj.transform.SetParent(m_content.transform, worldPositionStays: false);
			obj.SetActive(value: true);
			obj.transform.Find("Name").GetComponent<Text>().text = Label(partType);
			Toggle component = obj.GetComponent<Toggle>();
			component.group = m_toggleGroup;
			component.onValueChanged.AddListener(delegate(bool value)
			{
				if (value)
				{
					m_partType = partType;
				}
			});
			obj.GetComponent<DoubleClickableButton>().onDoubleClick.AddListener(delegate
			{
				CreateCustomPartSelector(partType);
			});
			RectTransform rectTransform = (RectTransform)obj.transform.Find("PartIcon");
			if (Bpsim.Mods.ModPartRegistry.TryGetTypeSpec(partType, out var typeSpec) && !string.IsNullOrEmpty(typeSpec.IconSpriteKey))
			{
				SetRenderedIcon(rectTransform, typeSpec.IconSpriteKey, skinFallback: false);
			}
			else
			{
				SetRenderedIcon(rectTransform, new PartTypeInfo(partType, 0), partType == PartType.SkinPart);
			}
			PartPaletteDragSource dragSource = obj.AddComponent<PartPaletteDragSource>();
			dragSource.Initialize(this, partType);
			UiThemeToggleCard.Attach(component);
			UiThemeApplicator.ApplyTo(obj);
			return obj;
		}

		private static string Label(PartType partType)
		{
			string name = partType.GetAliasName();
			int variants = PartVariants.CountVariants(partType);
			return variants > 0 ? name + "（+" + variants + "）" : name;
		}

		internal PartTypeInfo GetDragPart(PartType partType, out int rotation, out bool flipped)
		{
			int index = m_indexMap.TryGetValue(partType, out int idx) ? idx : 0;
			rotation = m_rotationMap.TryGetValue(partType, out int rot) ? rot : 0;
			flipped = m_flippedMap.TryGetValue(partType, out bool fl) && fl;
			return new PartTypeInfo(partType, index);
		}

		internal void SelectForPlacement(PartType partType)
		{
			if (m_itemMap != null && m_itemMap.TryGetValue(partType, out GameObject item) && item != null)
			{
				item.GetComponent<Toggle>().isOn = true;
			}
			m_partType = partType;
			UserInterface ui = UserInterface.Instance;
			if (ui != null && QuickBuildDrag.CanStart(this))
			{
				ui.BuildTool.SetTool(BuildTool.None);
				ui.PartOperator.SetMode(PartOperationMode.Place);
			}
		}

		internal void SelectForPlacement(PartTypeInfo partInfo, int rotation, bool flipped)
		{
			PartType pt = partInfo.PartType;
			m_rotationMap[pt] = rotation;
			m_flippedMap[pt] = flipped;
			int oldIndex = m_indexMap.TryGetValue(pt, out int prev) ? prev : 0;
			if (oldIndex != partInfo.PartIndex || !m_indexMap.ContainsKey(pt))
			{
				m_indexMap[pt] = partInfo.PartIndex;
				if (m_itemMap != null && m_itemMap.TryGetValue(pt, out GameObject item) && item != null)
				{
					RectTransform icon = (RectTransform)item.transform.Find("PartIcon");
					SetRenderedIcon(icon, partInfo, pt == PartType.SkinPart);
				}
			}
			SelectForPlacement(pt);
		}

		internal bool TryGetDraggedRotation(PartType partType, out float degrees)
		{
			return m_draggedRotations.TryGetValue(partType, out degrees);
		}

		internal void SelectDraggedPart(PartScene scene, Entity part)
		{
			EntityManager manager = scene.Unmanaged.EntityManager;
			PartTypeInfo info = manager.GetComponentData<PartTypeValue>(part).Value;
			PartTransform pose = manager.GetComponentData<PartTransform>(part);
			m_draggedRotations[info.PartType] = scene.Unmanaged.GetPartFreeTransform(part).RotationDegrees;
			SelectForPlacement(info, pose.Rotation, pose.Flipped);
			if (m_itemMap != null && m_itemMap.TryGetValue(info.PartType, out GameObject item) && item != null)
			{
				RevealItem(item);
			}
		}

		private void RevealItem(GameObject item)
		{
			ScrollRect scroll = m_content.GetComponentInParent<ScrollRect>();
			if (scroll == null || !scroll.vertical || scroll.content == null)
			{
				return;
			}
			RectTransform viewport = scroll.viewport != null ? scroll.viewport : (RectTransform)scroll.transform;
			Bounds row = RectTransformUtility.CalculateRelativeRectTransformBounds(viewport, item.transform);
			Rect rect = viewport.rect;
			float scrollableHeight = RectTransformUtility.CalculateRelativeRectTransformBounds(viewport, scroll.content).size.y - rect.height;
			if (scrollableHeight > 0f && (row.min.y < rect.yMin || row.max.y > rect.yMax))
			{
				float shift = row.min.y < rect.yMin ? rect.yMin - row.min.y : rect.yMax - row.max.y;
				scroll.StopMovement();
				scroll.verticalNormalizedPosition = Mathf.Clamp01(scroll.verticalNormalizedPosition - shift / scrollableHeight);
			}
		}

		private void UpdateItem(PartType partType, int partIndex, int rotation, bool flipped)
		{
			m_draggedRotations.Remove(partType);
			SelectForPlacement(new PartTypeInfo(partType, partIndex), rotation, flipped);
		}

		private void CreateCustomPartSelector(PartType partType)
		{
			CustomPartSelector customPartSelector = UnityEngine.Object.Instantiate(m_customPartSelectorTemplate);
			customPartSelector.transform.SetParent(UserInterface.Instance.SubCanvas.transform, worldPositionStays: false);
			int index = m_indexMap.TryGetValue(partType, out int idx) ? idx : 0;
			int rot = m_rotationMap.TryGetValue(partType, out int r) ? r : 0;
			bool flip = m_flippedMap.TryGetValue(partType, out bool f) && f;
			customPartSelector.Initialize(partType, index, rot, flip);
			customPartSelector.Completed += UpdateItem;
		}

		public static void NormalizeScale(RectTransform transform)
		{
			Vector2 sizeDelta = transform.sizeDelta;
			float num = Math.Max(sizeDelta.x, sizeDelta.y);
			transform.sizeDelta = Math.Min(75f / num, 0.625f) * sizeDelta;
		}

		/// <summary><c>Part_&lt;Type&gt;_&lt;Index&gt;_Rendered</c> 图集条目名。</summary>
		public static string RenderedName(PartTypeInfo info)
		{
			return "Part_" + info.PartType + "_" + info.PartIndex + "_Rendered";
		}

		/// <summary>
		/// 同一个图标条目的「数字版」名字：<c>Part_&lt;Type 的整数值&gt;_&lt;Index&gt;_Rendered</c>。
		/// </summary>
		/// <remarks>
		/// 原版图集用的是枚举名（<c>Part_WoodenFrame_0_Rendered</c>），而 Mod 作者手写图集时
		/// 很容易按 <c>(int)PartType</c> 写成 <c>Part_5_9000_Rendered</c> —— bpreboot 的
		/// 18 个图标全踩了这个坑：图集登记成功了，查表却永远查不到，建造列表上于是只剩
		/// 程序生成的占位图。查表时两种写法都试一次即可，不必强迫 Mod 改表。
		/// </remarks>
		public static string RenderedNumericName(PartTypeInfo info)
		{
			return "Part_" + (int)info.PartType + "_" + info.PartIndex + "_Rendered";
		}

		/// <summary>
		/// 给选择器按钮设置 "渲染图" 图标，找不到图集条目时安静跳过。
		/// </summary>
		/// <remarks>
		/// <c>Part_&lt;Type&gt;_&lt;Index&gt;_Rendered</c> 是原版预烘焙的渲染图标，
		/// 只有原版就存在的部件才有。后来迁移进来的部件（FuelBox / FuelTube）没有这批图，
		/// 直接赋给 <c>SpriteBase.SpriteName</c> 会在 <c>Apply()</c> 里走
		/// <c>SpriteManager.GetID</c> 抛 <c>KeyNotFoundException</c>，把整个选择器构建打断。
		/// </remarks>
		public static void SetRenderedIcon(RectTransform icon, string spriteName)
		{
			SetRenderedIcon(icon, spriteName, skinFallback: false);
		}

		/// <summary>
		/// 按 <c>(类型, 索引)</c> 设置图标，变体找不到自己的预制图时回退到基部件的图标。
		/// </summary>
		/// <remarks>
		/// <para>
		/// Mod 变体（索引 ≥ <c>ModParts.CustomIndexBase</c>）是运行时克隆出来的，图集里
		/// 不可能有 <c>Part_MetalFrame_9001_Rendered</c> 这一格。以前这里直接 return，
		/// 而模板 <c>PartIcon</c> 的 <c>UISprite.m_name</c> 是空串、<c>Apply()</c> 遇到空名字
		/// 立刻返回，<c>uvRect</c> 于是停在 (0,0,1,1) —— 变体按钮上会铺开<b>整张图集</b>。
		/// </para>
		/// <para>
		/// 现在的回退顺序：自己的那格 → 基部件那格（<see cref="PartVariants.TryGetBase"/>）
		/// → 程序生成的占位图。任何一步都不会把 <c>uvRect</c> 留在整张图集上。
		/// </para>
		/// </remarks>
		public static void SetRenderedIcon(RectTransform icon, PartTypeInfo info, bool skinFallback)
		{
			if (icon == null)
			{
				return;
			}
			ApplyFrameTint(icon, info);
			SpriteBase sprite = icon.GetComponent<SpriteBase>();
			if (sprite == null)
			{
				return;
			}
			string exact = RenderedName(info);
			if (TryApplyRendered(icon, sprite, info))
			{
				return;
			}

			// 变体没有自己的预制图：用基部件那一格，玩家一看就知道是「哪种框」。
			if (PartVariants.TryGetBase(info, out PartTypeInfo baseInfo) && TryApplyRendered(icon, sprite, baseInfo))
			{
				return;
			}

			if (skinFallback)
			{
				ApplySkinIcon(icon);
				return;
			}
			ApplyFallbackIcon(icon, exact);
		}

		/// <summary>
		/// 按条目名找图标并按下去；枚举名与数字名两种写法都试。
		/// </summary>
		private static bool TryApplyRendered(RectTransform icon, SpriteBase sprite, PartTypeInfo info)
		{
			SpriteManager manager = SpriteManager.Instance;
			if (manager == null)
			{
				return false;
			}
			string name = RenderedName(info);
			if (manager.HasID(name))
			{
				ApplySprite(icon, sprite, name);
				return true;
			}
			name = RenderedNumericName(info);
			if (manager.HasID(name))
			{
				ApplySprite(icon, sprite, name);
				return true;
			}
			return false;
		}

		/// <param name="skinFallback">
		/// 图集里找不到条目时改用程序生成的蒙皮图标。模板 <c>PartIcon</c> 的 RawImage 贴的是
		/// 整张 <c>Part_Rendered_Texture_0</c>，而模板上的 <c>UISprite.m_name</c> 是空的，
		/// <c>Apply()</c> 直接 return、<c>uvRect</c> 停在 (0,0,1,1) —— 名字留空的部件
		/// （后加的蒙皮）于是把<b>整张图集</b>铺在按钮上。
		/// </param>
		public static void SetRenderedIcon(RectTransform icon, string spriteName, bool skinFallback)
		{
			if (icon == null)
			{
				return;
			}
			SpriteBase sprite = icon.GetComponent<SpriteBase>();
			if (sprite == null)
			{
				return;
			}
			SpriteManager manager = SpriteManager.Instance;
			if (manager == null)
			{
				return;
			}
			if (!manager.HasID(spriteName))
			{
				if (skinFallback)
				{
					ApplySkinIcon(icon);
				}
				else
				{
					ApplyFallbackIcon(icon, spriteName);
				}
				return;
			}
			ApplySprite(icon, sprite, spriteName);
		}

		private static void ApplySprite(RectTransform icon, SpriteBase sprite, string spriteName)
		{
			sprite.SpriteName = spriteName;
			if (sprite.IsDirty)
			{
				sprite.Apply();
				NormalizeScale(icon);
			}
		}

		private static void ApplyFrameTint(RectTransform icon, PartTypeInfo info)
		{
			RawImage rawImage = icon.GetComponent<RawImage>();
			if (rawImage == null)
			{
				return;
			}
			Color color = Color.white;
			if (BasePart.BelongsTo(info, BasePart.ColoredFrames))
			{
				var frameColor = ColoredFrame.GetColor(info);
				color = new Color(frameColor.x, frameColor.y, frameColor.z, 1f);
			}
			color.a = rawImage.color.a;
			rawImage.color = color;
		}

		/// <summary>把模板里那格 RawImage 换成程序生成的蒙皮图标。</summary>
		private static void ApplySkinIcon(RectTransform icon)
		{
			RawImage rawImage = icon.GetComponent<RawImage>();
			if (rawImage == null)
			{
				return;
			}
			rawImage.enabled = true;
			rawImage.texture = SkinPartIcon.Texture;
			rawImage.uvRect = new Rect(0f, 0f, 1f, 1f);
			rawImage.rectTransform.sizeDelta = new Vector2(75f, 75f);
		}

		/// <summary>
		/// 图标彻底找不到时铺一张程序生成的占位图。
		/// </summary>
		/// <remarks>
		/// 关键是必须显式写 <c>uvRect</c>：模板 RawImage 贴的是整张图集，
		/// 只要 <c>uvRect</c> 停在 (0,0,1,1)，按钮上就是 4096×2048 的全图。
		/// 占位图是独立的小贴图，写 (0,0,1,1) 才是「整张占位图」。
		/// 警告按名字去重，否则每建一个按钮就刷一条。
		/// </remarks>
		private static void ApplyFallbackIcon(RectTransform icon, string spriteName)
		{
			RawImage rawImage = icon.GetComponent<RawImage>();
			if (rawImage == null)
			{
				return;
			}
			rawImage.enabled = true;
			rawImage.texture = PartFallbackIcon.Texture;
			rawImage.uvRect = new Rect(0f, 0f, 1f, 1f);
			rawImage.rectTransform.sizeDelta = new Vector2(75f, 75f);
			if (s_missingIcons.Add(spriteName))
			{
				Debug.Log("[PartSelector] no rendered icon '" + spriteName + "'，改用程序生成的占位图");
			}
		}

		/// <summary>已经报过的缺图名字，避免每次重建按钮都刷一条警告。</summary>
		private static readonly HashSet<string> s_missingIcons = new HashSet<string>();
	}
}
