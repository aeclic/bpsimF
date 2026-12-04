using System;
using System.Collections.Generic;
using Bpsim.Parts;
using Bpsim.Parts.Gameplay;
using Bpsim.Rendering;
using Bpsim.UI;
using Unity.Entities;
using UnityEngine;

namespace Bpsim.Mods
{
	/// <summary>
	/// 自定义部件的高级动态按钮提供器接口（适合按钮数量/范围随运行状态动态变化的复杂部件）。
	/// 常规部件优先使用声明式的 <see cref="ModTriggerButtonSpec"/> / <see cref="ModSliderButtonSpec"/>。
	/// </summary>
	public interface IModPartButtonProvider
	{
		bool IsTriggerable(PartAspect aspect, EntityManager entityManager);
		void CollectTriggerButtons(PartAspect aspect, EntityManager entityManager, List<PartTriggerButtonInfo> output);
		void CollectSliderButtons(PartAspect aspect, EntityManager entityManager, List<PartSliderButtonInfo> output);
		bool TryGetButtonSprite(PartButtonInfo info, out Texture texture, out Rect uvRect, out Vector2 size, out Quaternion rotation);
		bool TryIsEnabled(Entity part, int buttonIndex, EntityManager entityManager, out bool enabled);
		bool TryHandleButtonEvent(PartButtonEvent evt, EntityManager entityManager);
	}

	/// <summary>声明式触发按钮配置（支持单部件/多变体共享按钮、自定义图集或独立贴图、分组策略与回调）。</summary>
	public sealed class ModTriggerButtonSpec
	{
		/// <summary>目标部件类型。</summary>
		public PartType TargetType;

		/// <summary>目标变体索引；<c>-1</c> 表示该类型的所有变体。</summary>
		public int TargetIndex = -1;

		/// <summary>同一部件上的按钮槽号（默认 0）。</summary>
		public int ButtonIndex;

		/// <summary>按钮分组用的 PartIndex；<c>-1</c> 表示按部件自身的 PartIndex 分组，<c>&gt;= 0</c> 表示按指定值合并。</summary>
		public int GroupPartIndex = 0;

		/// <summary>true 时按连通块（ConnectedComponent）分按钮（对齐 BPLE 行为）。</summary>
		public bool GroupByComponent = true;

		/// <summary>true 时按朝向（Rotation）分按钮。</summary>
		public bool GroupByRotation;

		/// <summary>一致开关语义（true 时混合状态先统一关/开，false 时逐件取反）。</summary>
		public bool Consistent;

		/// <summary>true 时一次点击触发按钮组内全部部件；false 时仅触发第一个启用部件（如气球/沙袋）。</summary>
		public bool Multiple = true;

		/// <summary>按钮图标精灵键名（通过 <see cref="ModSprites"/> 注册或原版 <c>PartButton_*</c>）。</summary>
		public string SpriteKey;

		/// <summary>直接指定独立贴图（不经过 SpriteManager 时使用）。</summary>
		public Texture2D Texture;

		/// <summary>独立贴图的 UV 区域（默认整张 0,0,1,1）。</summary>
		public Rect UVRect = new Rect(0f, 0f, 1f, 1f);

		/// <summary>独立贴图的基础像素尺寸（默认 80×80，自动按 HUD 按钮尺寸缩放）。</summary>
		public Vector2 Size = new Vector2(80f, 80f);

		/// <summary>图标旋转（默认不旋转）。</summary>
		public Quaternion SpriteRotation = Quaternion.identity;

		/// <summary>图标缩放倍率（默认 1.0）。</summary>
		public float SpriteScale = 1f;

		/// <summary>可选可见性判定（返回 false 则隐藏此按钮）。</summary>
		public Func<PartAspect, EntityManager, bool> IsVisible;

		/// <summary>可选按钮高亮状态查询（留空时自动调用 <see cref="PartBehavior.IsButtonEnabled"/>）。</summary>
		public Func<Entity, EntityManager, bool> IsEnabled;

		/// <summary>可选点击回调（留空时自动调用 <see cref="PartBehavior.OnTriggerButton"/>）。</summary>
		public Action<Entity, int> OnTrigger;

		/// <summary>所属 Mod 标识（用于卸载时批量清理）。</summary>
		public string OwnerId;
	}

	/// <summary>声明式滑块按钮配置（如可调距离的活塞/机械门、可调推力/角度的推进器）。</summary>
	public sealed class ModSliderButtonSpec
	{
		public PartType TargetType;

		/// <summary>目标变体索引；<c>-1</c> 表示该类型的所有变体。</summary>
		public int TargetIndex = -1;

		/// <summary>按钮槽号（常为 1，排在 Trigger 的 0 之后）。</summary>
		public int ButtonIndex = 1;

		/// <summary>按钮分组用的 PartIndex；<c>-1</c> 表示按部件自身 PartIndex，<c>&gt;= 0</c> 表示按固定值合并。</summary>
		public int GroupPartIndex = 0;

		public bool GroupByComponent = true;

		/// <summary>true 时按朝向（Rotation）分按钮并自动旋转 HUD 按钮图标。</summary>
		public bool GroupByRotation;

		public string SpriteKey;
		public Texture2D Texture;
		public Rect UVRect = new Rect(0f, 0f, 1f, 1f);
		public Vector2 Size = new Vector2(80f, 80f);
		public Quaternion SpriteRotation = Quaternion.identity;
		public float SpriteScale = 1f;

		public Func<PartAspect, EntityManager, bool> IsVisible;

		/// <summary>返回滑块当前值、默认值、上下界、步进与连发间隔。</summary>
		public Func<PartAspect, EntityManager, PartSliderButton.Range> GetRange;

		/// <summary>滑块值变更回调（留空时自动调用 <see cref="PartBehavior.OnSliderChanged"/>）。</summary>
		public Action<Entity, int, float> OnValueChanged;

		public string OwnerId;
	}

	/// <summary>
	/// Mod 部件 HUD 按钮系统：支持为新部件（或已有部件）注册触发按钮、滑块按钮、
	/// 自定义按钮图标（支持 Mod 图集与独立 <see cref="Texture2D"/>）以及动态事件派发。
	/// </summary>
	public static class ModPartButtons
	{
		private sealed class ButtonSpriteRegistration
		{
			public PartButtonType ButtonType;
			public int ButtonIndex;
			public PartType PartType;
			public int PartIndex; // -1 = 通配该类型全部索引
			public string SpriteKey;
			public Texture2D DirectTexture;
			public Rect DirectUVRect;
			public Vector2 DirectSize;
			public Quaternion Rotation;
			public float Scale;
			public string OwnerId;
		}

		private sealed class ProviderRegistration
		{
			public PartType PartType;
			public int PartIndex; // -1 = 通配
			public IModPartButtonProvider Provider;
			public string OwnerId;
		}

		private static readonly List<ModTriggerButtonSpec> s_triggers = new List<ModTriggerButtonSpec>();
		private static readonly List<ModSliderButtonSpec> s_sliders = new List<ModSliderButtonSpec>();
		private static readonly List<ButtonSpriteRegistration> s_sprites = new List<ButtonSpriteRegistration>();
		private static readonly List<ProviderRegistration> s_providers = new List<ProviderRegistration>();

		// ───────────────────────── 公开注册 API ─────────────────────────

		/// <summary>注册一个声明式触发按钮（同时自动登记其按钮图标）。</summary>
		public static void RegisterTriggerButton(ModTriggerButtonSpec spec)
		{
			if (spec == null) return;
			// 替换同 (Type, Index, ButtonIndex) 的旧定义，保证幂等重注册。
			for (int i = s_triggers.Count - 1; i >= 0; i--)
			{
				ModTriggerButtonSpec cur = s_triggers[i];
				if (cur.TargetType == spec.TargetType && cur.TargetIndex == spec.TargetIndex && cur.ButtonIndex == spec.ButtonIndex)
				{
					s_triggers.RemoveAt(i);
				}
			}
			s_triggers.Add(spec);

			int iconIndex = spec.GroupPartIndex >= 0 ? spec.GroupPartIndex : spec.TargetIndex;
			if (!string.IsNullOrEmpty(spec.SpriteKey))
			{
				RegisterButtonSprite(PartButtonType.Trigger, spec.ButtonIndex, spec.TargetType, iconIndex,
					spec.SpriteKey, spec.SpriteRotation, spec.SpriteScale, spec.OwnerId);
			}
			else if (spec.Texture != null)
			{
				RegisterButtonSprite(PartButtonType.Trigger, spec.ButtonIndex, spec.TargetType, iconIndex,
					spec.Texture, spec.UVRect, spec.Size, spec.SpriteRotation, spec.OwnerId);
			}
			RequestHudRefresh();
		}

		/// <summary>注册一个声明式滑块按钮（同时自动登记其按钮图标）。</summary>
		public static void RegisterSliderButton(ModSliderButtonSpec spec)
		{
			if (spec == null) return;
			for (int i = s_sliders.Count - 1; i >= 0; i--)
			{
				ModSliderButtonSpec cur = s_sliders[i];
				if (cur.TargetType == spec.TargetType && cur.TargetIndex == spec.TargetIndex && cur.ButtonIndex == spec.ButtonIndex)
				{
					s_sliders.RemoveAt(i);
				}
			}
			s_sliders.Add(spec);

			int iconIndex = spec.GroupPartIndex >= 0 ? spec.GroupPartIndex : spec.TargetIndex;
			if (!string.IsNullOrEmpty(spec.SpriteKey))
			{
				RegisterButtonSprite(PartButtonType.Slider, spec.ButtonIndex, spec.TargetType, iconIndex,
					spec.SpriteKey, spec.SpriteRotation, spec.SpriteScale, spec.OwnerId);
			}
			else if (spec.Texture != null)
			{
				RegisterButtonSprite(PartButtonType.Slider, spec.ButtonIndex, spec.TargetType, iconIndex,
					spec.Texture, spec.UVRect, spec.Size, spec.SpriteRotation, spec.OwnerId);
			}
			RequestHudRefresh();
		}

		/// <summary>使用 <see cref="SpriteManager"/> 精灵键登记按钮图标（支持 Mod 图集与原版图集）。</summary>
		public static void RegisterButtonSprite(PartButtonType buttonType, int buttonIndex, PartType partType, int partIndex,
			string spriteKey, Quaternion? rotation = null, float scale = 1f, string ownerId = null)
		{
			if (string.IsNullOrEmpty(spriteKey)) return;
			RemoveSpriteEntry(buttonType, buttonIndex, partType, partIndex);
			s_sprites.Add(new ButtonSpriteRegistration
			{
				ButtonType = buttonType,
				ButtonIndex = buttonIndex,
				PartType = partType,
				PartIndex = partIndex,
				SpriteKey = spriteKey,
				Rotation = rotation ?? Quaternion.identity,
				Scale = scale > 0f ? scale : 1f,
				OwnerId = ownerId
			});
			RequestHudRefresh();
		}

		/// <summary>直接使用独立 <see cref="Texture2D"/> 登记按钮图标（无需额外打包图集）。</summary>
		public static void RegisterButtonSprite(PartButtonType buttonType, int buttonIndex, PartType partType, int partIndex,
			Texture2D texture, Rect uvRect, Vector2 size, Quaternion? rotation = null, string ownerId = null)
		{
			if (texture == null) return;
			RemoveSpriteEntry(buttonType, buttonIndex, partType, partIndex);
			s_sprites.Add(new ButtonSpriteRegistration
			{
				ButtonType = buttonType,
				ButtonIndex = buttonIndex,
				PartType = partType,
				PartIndex = partIndex,
				DirectTexture = texture,
				DirectUVRect = uvRect.width > 0f && uvRect.height > 0f ? uvRect : new Rect(0f, 0f, 1f, 1f),
				DirectSize = size.x > 0f && size.y > 0f ? size : new Vector2(80f, 80f),
				Rotation = rotation ?? Quaternion.identity,
				Scale = 1f,
				OwnerId = ownerId
			});
			RequestHudRefresh();
		}

		/// <summary>注册动态按钮提供器。</summary>
		public static void RegisterProvider(PartType partType, int partIndex, IModPartButtonProvider provider, string ownerId = null)
		{
			if (provider == null) return;
			for (int i = s_providers.Count - 1; i >= 0; i--)
			{
				if (s_providers[i].PartType == partType && s_providers[i].PartIndex == partIndex && s_providers[i].Provider == provider)
				{
					s_providers.RemoveAt(i);
				}
			}
			s_providers.Add(new ProviderRegistration
			{
				PartType = partType,
				PartIndex = partIndex,
				Provider = provider,
				OwnerId = ownerId
			});
			RequestHudRefresh();
		}

		/// <summary>注销指定部件类型/索引下的自定义按钮与图标。</summary>
		public static void UnregisterPartButtons(PartType partType, int partIndex = -1)
		{
			bool changed = false;
			for (int i = s_triggers.Count - 1; i >= 0; i--)
			{
				if (s_triggers[i].TargetType == partType && (partIndex < 0 || s_triggers[i].TargetIndex == partIndex))
				{
					s_triggers.RemoveAt(i);
					changed = true;
				}
			}
			for (int i = s_sliders.Count - 1; i >= 0; i--)
			{
				if (s_sliders[i].TargetType == partType && (partIndex < 0 || s_sliders[i].TargetIndex == partIndex))
				{
					s_sliders.RemoveAt(i);
					changed = true;
				}
			}
			for (int i = s_sprites.Count - 1; i >= 0; i--)
			{
				if (s_sprites[i].PartType == partType && (partIndex < 0 || s_sprites[i].PartIndex == partIndex))
				{
					s_sprites.RemoveAt(i);
					changed = true;
				}
			}
			for (int i = s_providers.Count - 1; i >= 0; i--)
			{
				if (s_providers[i].PartType == partType && (partIndex < 0 || s_providers[i].PartIndex == partIndex))
				{
					s_providers.RemoveAt(i);
					changed = true;
				}
			}
			if (changed) RequestHudRefresh();
		}

		/// <summary>按 Mod 标识批量注销其注册的全部按钮与图标。</summary>
		public static void UnregisterOwner(string ownerId)
		{
			if (string.IsNullOrEmpty(ownerId)) return;
			bool changed = false;
			for (int i = s_triggers.Count - 1; i >= 0; i--)
			{
				if (string.Equals(s_triggers[i].OwnerId, ownerId, StringComparison.OrdinalIgnoreCase))
				{
					s_triggers.RemoveAt(i);
					changed = true;
				}
			}
			for (int i = s_sliders.Count - 1; i >= 0; i--)
			{
				if (string.Equals(s_sliders[i].OwnerId, ownerId, StringComparison.OrdinalIgnoreCase))
				{
					s_sliders.RemoveAt(i);
					changed = true;
				}
			}
			for (int i = s_sprites.Count - 1; i >= 0; i--)
			{
				if (string.Equals(s_sprites[i].OwnerId, ownerId, StringComparison.OrdinalIgnoreCase))
				{
					s_sprites.RemoveAt(i);
					changed = true;
				}
			}
			for (int i = s_providers.Count - 1; i >= 0; i--)
			{
				if (string.Equals(s_providers[i].OwnerId, ownerId, StringComparison.OrdinalIgnoreCase))
				{
					s_providers.RemoveAt(i);
					changed = true;
				}
			}
			if (changed) RequestHudRefresh();
		}

		// ───────────────────────── 宿主内部派发接口 ─────────────────────────

		internal static bool HasButtonsFor(PartTypeInfo info)
		{
			for (int i = 0; i < s_providers.Count; i++)
			{
				if (Matches(s_providers[i].PartType, s_providers[i].PartIndex, info)) return true;
			}
			for (int i = 0; i < s_triggers.Count; i++)
			{
				if (Matches(s_triggers[i].TargetType, s_triggers[i].TargetIndex, info)) return true;
			}
			for (int i = 0; i < s_sliders.Count; i++)
			{
				if (Matches(s_sliders[i].TargetType, s_sliders[i].TargetIndex, info)) return true;
			}
			return false;
		}

		internal static bool TryIsTriggerable(PartAspect aspect, EntityManager em, out bool result)
		{
			PartTypeInfo info = aspect.TypeInfo;
			for (int i = 0; i < s_providers.Count; i++)
			{
				if (Matches(s_providers[i].PartType, s_providers[i].PartIndex, info))
				{
					result = s_providers[i].Provider.IsTriggerable(aspect, em);
					return true;
				}
			}
			bool matched = false;
			for (int i = 0; i < s_triggers.Count; i++)
			{
				ModTriggerButtonSpec spec = s_triggers[i];
				if (!Matches(spec.TargetType, spec.TargetIndex, info)) continue;
				matched = true;
				if (spec.IsVisible == null || spec.IsVisible(aspect, em))
				{
					PartBehavior beh = PartGameplayManager.Instance?.Find(aspect.Entity);
					result = beh == null || beh.CanTrigger();
					return true;
				}
			}
			for (int i = 0; i < s_sliders.Count; i++)
			{
				ModSliderButtonSpec spec = s_sliders[i];
				if (!Matches(spec.TargetType, spec.TargetIndex, info)) continue;
				matched = true;
				if (spec.IsVisible == null || spec.IsVisible(aspect, em))
				{
					result = true;
					return true;
				}
			}
			result = false;
			return matched;
		}

		internal static bool TryCollectTriggerButtons(PartAspect aspect, EntityManager em, List<PartTriggerButtonInfo> output)
		{
			PartTypeInfo info = aspect.TypeInfo;
			bool handled = false;
			for (int i = 0; i < s_providers.Count; i++)
			{
				if (Matches(s_providers[i].PartType, s_providers[i].PartIndex, info))
				{
					s_providers[i].Provider.CollectTriggerButtons(aspect, em, output);
					handled = true;
				}
			}
			for (int i = 0; i < s_triggers.Count; i++)
			{
				ModTriggerButtonSpec spec = s_triggers[i];
				if (!Matches(spec.TargetType, spec.TargetIndex, info)) continue;
				handled = true;
				if (spec.IsVisible != null && !spec.IsVisible(aspect, em)) continue;
				int groupIndex = spec.GroupPartIndex >= 0 ? spec.GroupPartIndex : aspect.PartIndex;
				int component = spec.GroupByComponent ? aspect.ConnectedComponent : 0;
				PartButtonInfo btn = new PartButtonInfo(PartButtonType.Trigger, spec.ButtonIndex, aspect.PartType, groupIndex, component);
				if (spec.GroupByRotation)
				{
					btn.DirectionRotation = (aspect.Rotation + (aspect.Flipped ? 2 : 0)) & 3;
				}
				output.Add(new PartTriggerButtonInfo(btn, spec.Consistent, spec.Multiple));
			}
			return handled;
		}

		internal static bool TryCollectSliderButtons(PartAspect aspect, EntityManager em, List<PartSliderButtonInfo> output)
		{
			PartTypeInfo info = aspect.TypeInfo;
			bool handled = false;
			for (int i = 0; i < s_providers.Count; i++)
			{
				if (Matches(s_providers[i].PartType, s_providers[i].PartIndex, info))
				{
					s_providers[i].Provider.CollectSliderButtons(aspect, em, output);
					handled = true;
				}
			}
			for (int i = 0; i < s_sliders.Count; i++)
			{
				ModSliderButtonSpec spec = s_sliders[i];
				if (!Matches(spec.TargetType, spec.TargetIndex, info)) continue;
				handled = true;
				if (spec.IsVisible != null && !spec.IsVisible(aspect, em)) continue;
				int groupIndex = spec.GroupPartIndex >= 0 ? spec.GroupPartIndex : aspect.PartIndex;
				int component = spec.GroupByComponent ? aspect.ConnectedComponent : 0;
				PartSliderButton.Range range = spec.GetRange != null
					? spec.GetRange(aspect, em)
					: new PartSliderButton.Range(1f, 1f, 0f, 1f, 0.1f, 0.02f);
				PartButtonInfo btn = new PartButtonInfo(PartButtonType.Slider, spec.ButtonIndex, aspect.PartType, groupIndex, component);
				if (spec.GroupByRotation)
				{
					btn.DirectionRotation = (aspect.Rotation + (aspect.Flipped ? 2 : 0)) & 3;
				}
				output.Add(new PartSliderButtonInfo(btn, range));
			}
			return handled;
		}

		internal static bool TryIsEnabled(Entity part, int buttonIndex, EntityManager em, out bool enabled)
		{
			enabled = false;
			if (!em.Exists(part) || !em.HasComponent<PartTypeValue>(part)) return false;
			PartTypeInfo info = em.GetComponentData<PartTypeValue>(part).Value;

			for (int i = 0; i < s_providers.Count; i++)
			{
				if (Matches(s_providers[i].PartType, s_providers[i].PartIndex, info)
					&& s_providers[i].Provider.TryIsEnabled(part, buttonIndex, em, out enabled))
				{
					return true;
				}
			}
			for (int i = 0; i < s_triggers.Count; i++)
			{
				ModTriggerButtonSpec spec = s_triggers[i];
				if (Matches(spec.TargetType, spec.TargetIndex, info) && spec.ButtonIndex == buttonIndex)
				{
					if (spec.IsEnabled != null)
					{
						enabled = spec.IsEnabled(part, em);
						return true;
					}
					PartBehavior beh = PartGameplayManager.Instance?.Find(part);
					if (beh != null)
					{
						enabled = beh.IsButtonEnabled(buttonIndex);
						return true;
					}
				}
			}
			return false;
		}

		internal static bool TryHandleButtonEvent(PartButtonEvent evt, EntityManager em)
		{
			if (!em.Exists(evt.Part) || !em.HasComponent<PartTypeValue>(evt.Part)) return false;
			PartTypeInfo info = em.GetComponentData<PartTypeValue>(evt.Part).Value;

			for (int i = 0; i < s_providers.Count; i++)
			{
				if (Matches(s_providers[i].PartType, s_providers[i].PartIndex, info)
					&& s_providers[i].Provider.TryHandleButtonEvent(evt, em))
				{
					return true;
				}
			}

			if (evt.PartButtonType == PartButtonType.Trigger)
			{
				for (int i = 0; i < s_triggers.Count; i++)
				{
					ModTriggerButtonSpec spec = s_triggers[i];
					if (!Matches(spec.TargetType, spec.TargetIndex, info) || spec.ButtonIndex != evt.ButtonIndex) continue;
					if (spec.OnTrigger != null)
					{
						spec.OnTrigger(evt.Part, evt.ButtonIndex);
						return true;
					}
					PartBehavior beh = PartGameplayManager.Instance?.Find(evt.Part);
					if (beh != null)
					{
						beh.OnTriggerButton(evt.ButtonIndex);
						return true;
					}
				}
			}
			else if (evt.PartButtonType == PartButtonType.Slider)
			{
				for (int i = 0; i < s_sliders.Count; i++)
				{
					ModSliderButtonSpec spec = s_sliders[i];
					if (!Matches(spec.TargetType, spec.TargetIndex, info) || spec.ButtonIndex != evt.ButtonIndex) continue;
					if (spec.OnValueChanged != null)
					{
						spec.OnValueChanged(evt.Part, evt.ButtonIndex, evt.SliderValue);
						return true;
					}
					PartBehavior beh = PartGameplayManager.Instance?.Find(evt.Part);
					if (beh != null)
					{
						beh.OnSliderChanged(evt.ButtonIndex, evt.SliderValue);
						return true;
					}
				}
			}
			return false;
		}

		internal static bool TryResolveSprite(PartButtonInfo buttonInfo, out PartButtonList.ButtonSpriteInfo spriteInfo)
		{
			spriteInfo = default;
			// 1. 先询问动态 Provider
			for (int i = 0; i < s_providers.Count; i++)
			{
				ProviderRegistration reg = s_providers[i];
				if (reg.PartType == buttonInfo.PartType && (reg.PartIndex < 0 || reg.PartIndex == buttonInfo.PartIndex))
				{
					if (reg.Provider.TryGetButtonSprite(buttonInfo, out Texture tex, out Rect uv, out Vector2 size, out Quaternion rot) && tex != null)
					{
						spriteInfo = new PartButtonList.ButtonSpriteInfo(tex, uv, size, rot);
						return true;
					}
				}
			}

			// 2. 精确匹配 (ButtonType, ButtonIndex, PartType, PartIndex) → 通配 PartIndex → 同 PartType 任一按钮图标
			ButtonSpriteRegistration match = FindSpriteReg(buttonInfo.ButtonType, buttonInfo.ButtonIndex, buttonInfo.PartType, buttonInfo.PartIndex)
				?? FindSpriteReg(buttonInfo.ButtonType, buttonInfo.ButtonIndex, buttonInfo.PartType, -1)
				?? FindAnyTypeSpriteReg(buttonInfo.PartType);
			if (match == null)
			{
				return false;
			}
			return ResolveRegistration(match, out spriteInfo);
		}

		// ───────────────────────── 内部辅助 ─────────────────────────

		private static bool Matches(PartType targetType, int targetIndex, PartTypeInfo info)
		{
			return info.PartType == targetType && (targetIndex < 0 || info.PartIndex == targetIndex);
		}

		private static void RemoveSpriteEntry(PartButtonType buttonType, int buttonIndex, PartType partType, int partIndex)
		{
			for (int i = s_sprites.Count - 1; i >= 0; i--)
			{
				ButtonSpriteRegistration r = s_sprites[i];
				if (r.ButtonType == buttonType && r.ButtonIndex == buttonIndex && r.PartType == partType && r.PartIndex == partIndex)
				{
					s_sprites.RemoveAt(i);
				}
			}
		}

		private static ButtonSpriteRegistration FindSpriteReg(PartButtonType buttonType, int buttonIndex, PartType partType, int partIndex)
		{
			for (int i = 0; i < s_sprites.Count; i++)
			{
				ButtonSpriteRegistration r = s_sprites[i];
				if (r.ButtonType == buttonType && r.ButtonIndex == buttonIndex && r.PartType == partType && r.PartIndex == partIndex)
				{
					return r;
				}
			}
			return null;
		}

		private static ButtonSpriteRegistration FindAnyTypeSpriteReg(PartType partType)
		{
			for (int i = 0; i < s_sprites.Count; i++)
			{
				if (s_sprites[i].PartType == partType)
				{
					return s_sprites[i];
				}
			}
			return null;
		}

		private static bool ResolveRegistration(ButtonSpriteRegistration reg, out PartButtonList.ButtonSpriteInfo spriteInfo)
		{
			spriteInfo = default;
			if (reg.DirectTexture != null)
			{
				// PartButtonList.SetButtonSprite 会执行 scale / 0.7f，这里预乘 0.7f 使最终尺寸精确等于 DirectSize。
				spriteInfo = new PartButtonList.ButtonSpriteInfo(reg.DirectTexture, reg.DirectUVRect, reg.DirectSize * 0.7f * reg.Scale, reg.Rotation);
				return true;
			}
			if (string.IsNullOrEmpty(reg.SpriteKey) || SpriteManager.Instance == null)
			{
				return false;
			}
			if (!SpriteManager.Instance.TryGetID(reg.SpriteKey, out int spriteId))
			{
				return false;
			}
			SpriteRect rect = SpriteManager.Instance.GetSprite(spriteId);
			string atlasName = SpriteManager.Instance.GetSpriteAtlas(spriteId);
			Texture texture = PartAtlasRegistry.GetTexture(atlasName);
			if (texture == null && CoreManager.Instance != null && CoreManager.Instance.Resources != null)
			{
				if (!CoreManager.Instance.Resources.TryLoadAsset<Texture2D>(atlasName, out Texture2D loaded))
				{
					CoreManager.Instance.Resources.TryLoadAsset<Texture2D>("PartButton_Texture", out loaded);
				}
				texture = loaded;
			}
			if (texture == null)
			{
				return false;
			}
			// 规范化到标准 HUD 按钮图标尺寸（~114px，与 PartButton_MechanicalGate 的 80x80 @ 0.7 缩放一致）。
			Vector2 size = new Vector2(rect.VertexW, rect.VertexH);
			float maxSide = Mathf.Max(size.x, size.y);
			if (maxSide > 1E-5f && maxSide < 20f)
			{
				// 世界比例图集（scale=0.01302083）的 VertexW ≈ 1.0，自动缩放到与 PartButton_Texture 匹配的 HUD 尺寸。
				float target = 80f * reg.Scale;
				size = size * (target / maxSide);
			}
			else
			{
				size *= reg.Scale;
			}
			spriteInfo = new PartButtonList.ButtonSpriteInfo(texture, new Rect(rect.U, rect.V, rect.W, rect.H), size, reg.Rotation);
			return true;
		}

		private static void RequestHudRefresh()
		{
			if (PartButtonList.Instance != null && PartManager.Instance != null && PartManager.Instance.IsSimulating)
			{
				PartButtonList.Instance.NeedsUpdate = true;
			}
		}
	}
}
