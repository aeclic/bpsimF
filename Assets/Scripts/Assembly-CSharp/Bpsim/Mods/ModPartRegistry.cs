using System;
using System.Collections.Generic;
using Bpsim.Parts;
using Bpsim.Parts.Gameplay;
using Bpsim.Rendering;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace Bpsim.Mods
{
	/// <summary>
	/// 供外置 Mod DLL 给预制体子实体打标记用的宿主内置 ECS 组件。
	/// Unity DOTS 的 <c>TypeManager</c> 只在宿主编译期注册 <see cref="IComponentData"/>，
	/// 外置 Mod 运行时加载的 DLL 不能自带新组件类型；使用本组件即可零障碍识别子实体。
	/// </summary>
	public struct ModPartChildTag : IComponentData
	{
		public int Tag;
	}

	/// <summary>供外置 Mod DLL 挂在部件实体上存放自定义非托管运行态数据的通用 ECS 组件。</summary>
	public struct ModPartCustomData : IComponentData
	{
		public int Int0;
		public int Int1;
		public float4 Float0;
		public float4 Float1;
	}
	/// <summary>
	/// 自定义顶级部件类型（<see cref="PartType"/>）的声明规范。
	/// 注册后会在建造列表 <c>PartSelector</c> 中拥有独立行，并可挂载任意数量变体（索引 0, 1, 2...）。
	/// </summary>
	public sealed class ModPartTypeSpec
	{
		/// <summary>全局唯一字符串标识（如 <c>"besiege-piston.piston"</c>）。</summary>
		public string Id;

		/// <summary>
		/// 期望使用的稳定数值 <see cref="PartType"/>（必须 &gt;= <see cref="ModPartRegistry.CustomTypeBase"/>）。
		/// 填 0 则按 <see cref="Id"/> 自动派生确定性编号，保证存档往返一致。
		/// </summary>
		public int PreferredTypeId;

		/// <summary>建造列表主行显示名。</summary>
		public string DisplayName;

		/// <summary>主行图标精灵键名（留空时自动使用 <c>Part_&lt;Type&gt;_0_Rendered</c>）。</summary>
		public string IconSpriteKey;

		/// <summary>放置时的自动对齐策略。</summary>
		public PartAutoAlignMode AutoAlignMode = PartAutoAlignMode.Rotate;

		/// <summary>true 时，含此部件的载具在模拟时停用巨构单刚体合并以保留独立刚体/活动关节。</summary>
		public bool RequiresIndependentBody;

		/// <summary>true 时以运动学刚体生成。</summary>
		public bool IsKinematic;

		/// <summary>true 时视为可装入内件的容器框。</summary>
		public bool IsContainer;

		/// <summary>所属 Mod 标识（用于 <see cref="ModPartRegistry.UnregisterOwner"/> 一键清理）。</summary>
		public string OwnerId;
	}

	/// <summary>
	/// 单个自定义部件（新类型下的变体或已有类型的自定义变体）的完整注册描述。
	/// </summary>
	public sealed class ModPartSpec
	{
		/// <summary>部件的 <c>(PartType, PartIndex)</c> 身份。</summary>
		public PartTypeInfo TypeInfo;

		/// <summary>变体显示名（同时作为模板 GameObject 名）。</summary>
		public string DisplayName;

		/// <summary>
		/// 可选模板来源：非空时克隆指定基部件；为 null 时创建干净的 1×1 标准部件模板
		/// （带 <c>ManagedPart</c>、<c>BoxCollider</c>、<c>MeshFilter</c>、<c>MeshRenderer</c>、<c>MaterialSprite</c>）。
		/// </summary>
		public PartTypeInfo? BaseTemplate;

		/// <summary>物理与连接扩展参数（质量/动力/连接方向/强度）；为 null 时继承模板或默认 1kg 参数。</summary>
		public PartExtensionData? ExtensionData;

		/// <summary>根节点主精灵键名（已通过 <see cref="ModSprites"/> 注册或原版精灵键）。</summary>
		public string MainSpriteKey;

		/// <summary>多段子物体皮肤映射（子物体名或原精灵名 → 新精灵键名）。</summary>
		public IDictionary<string, string> ChildSkins;

		/// <summary>建造列表/变体弹窗图标精灵键名（自动登记为 <c>Part_&lt;Type&gt;_&lt;Index&gt;_Rendered</c>）。</summary>
		public string IconSpriteKey;

		/// <summary>建 ECS 预制体前对托管模板 <see cref="ManagedPart"/> 执行自定义配置（加子物体/改碰撞体等）。</summary>
		public Action<ManagedPart> ConfigureTemplate;

		/// <summary>建好 ECS 预制体实体后执行自定义配置（给根/子实体挂自定义组件等）。</summary>
		public Action<EntityManager, Entity> ConfigureEntityPrefab;

		/// <summary>模拟期运行行为工厂（每个模拟实体实例化一份 <see cref="PartBehavior"/>）。</summary>
		public Func<PartBehavior> BehaviorFactory;

		/// <summary>单个部件粒度的独立刚体标记（覆盖类型默认值）。</summary>
		public bool RequiresIndependentBody;

		/// <summary>单个部件粒度的运动学标记。</summary>
		public bool IsKinematic;

		/// <summary>所属 Mod 标识（用于卸载时批量清理）。</summary>
		public string OwnerId;
	}

	/// <summary>
	/// Mod 自定义部件注册中枢：管理自定义顶级 <see cref="PartType"/>、部件模板、ECS 预制体回调、
	/// 物理扩展属性、行为工厂与卸载清理。
	/// </summary>
	public static class ModPartRegistry
	{
		/// <summary>Mod 自定义顶级 <see cref="PartType"/> 的最小编号（避开原版 0..49 及未来内置扩展）。</summary>
		public const int CustomTypeBase = 100;

		private static readonly Dictionary<PartType, ModPartTypeSpec> s_types = new Dictionary<PartType, ModPartTypeSpec>();
		private static readonly Dictionary<string, PartType> s_typeById = new Dictionary<string, PartType>(StringComparer.OrdinalIgnoreCase);
		private static readonly Dictionary<PartTypeInfo, ModPartSpec> s_parts = new Dictionary<PartTypeInfo, ModPartSpec>();
		private static readonly Dictionary<PartTypeInfo, ManagedPart> s_ownedTemplates = new Dictionary<PartTypeInfo, ManagedPart>();

		/// <summary>自定义部件类型或部件列表发生变化时触发（建造面板 <c>PartSelector</c> 订阅刷新）。</summary>
		public static event Action Changed;

		public static IEnumerable<KeyValuePair<PartType, ModPartTypeSpec>> CustomTypes => s_types;
		public static IEnumerable<KeyValuePair<PartTypeInfo, ModPartSpec>> CustomParts => s_parts;

		public static bool IsCustomType(PartType partType) => (int)partType >= CustomTypeBase;

		/// <summary>注册一个新的顶级 <see cref="PartType"/>。</summary>
		public static bool TryRegisterPartType(ModPartTypeSpec spec, out PartType partType, out string error)
		{
			partType = PartType.Unknown;
			error = null;
			if (spec == null)
			{
				error = "ModPartTypeSpec 为空";
				return false;
			}
			if (string.IsNullOrEmpty(spec.Id))
			{
				error = "ModPartTypeSpec.Id 不能为空";
				return false;
			}
			if (s_typeById.TryGetValue(spec.Id, out PartType existing))
			{
				partType = existing;
				s_types[existing] = spec;
				RaiseChanged();
				return true;
			}

			int id;
			if (spec.PreferredTypeId > 0)
			{
				if (spec.PreferredTypeId < CustomTypeBase)
				{
					error = "PreferredTypeId 必须 >= " + CustomTypeBase;
					return false;
				}
				id = spec.PreferredTypeId;
				if (s_types.ContainsKey((PartType)id))
				{
					error = "PartType 编号 " + id + " 已被其他 Mod 占用";
					return false;
				}
			}
			else
			{
				id = DeriveStableTypeId(spec.Id);
				while (s_types.ContainsKey((PartType)id))
				{
					id++;
				}
			}

			partType = (PartType)id;
			s_types[partType] = spec;
			s_typeById[spec.Id] = partType;
			RaiseChanged();
			Debug.Log("[Mods] 已注册新部件类型 " + spec.DisplayName + " (" + spec.Id + ") → PartType#" + id);
			return true;
		}

		/// <summary>
		/// 注册一个自定义部件（可属于新注册的自定义 <see cref="PartType"/>，也可作为原版类型的扩展变体）。
		/// 完整处理：模板创建/克隆 → 扩展参数写入 → 贴图与图标注册 → <c>PartCollection</c> 登记 →
		/// <c>PartEntitySpawner</c> 预制体烘焙 → ECS 预制体回调 → 行为工厂登记。
		/// </summary>
		public static bool TryRegisterPart(ModPartSpec spec, out string error)
		{
			error = null;
			if (spec == null)
			{
				error = "ModPartSpec 为空";
				return false;
			}
			PartTypeInfo info = spec.TypeInfo;
			bool isCustomType = IsCustomType(info.PartType);
			if (isCustomType)
			{
				if (!s_types.ContainsKey(info.PartType))
				{
					error = "自定义 PartType#" + (int)info.PartType + " 尚未调用 TryRegisterPartType 注册";
					return false;
				}
				if (info.PartIndex < 0)
				{
					error = "PartIndex 不能为负";
					return false;
				}
			}
			else
			{
				if (info.PartIndex < ModParts.CustomIndexBase)
				{
					error = "原版类型的自定义变体索引必须 >= " + ModParts.CustomIndexBase;
					return false;
				}
			}

			PartManager manager = PartManager.Instance;
			PartFactory factory = manager != null ? manager.Factory : null;
			PartCollection<ManagedPart> collection = factory != null ? factory.PartCollection : null;
			if (factory == null || collection == null)
			{
				error = "PartFactory / PartCollection 尚未初始化";
				return false;
			}

			if (collection.TryFindPart(info, out ManagedPart _))
			{
				error = "部件 " + info.PartType + "#" + info.PartIndex + " 已被注册";
				return false;
			}

			string displayName = string.IsNullOrEmpty(spec.DisplayName)
				? (TryGetTypeDisplayName(info.PartType, out string typeName) ? typeName + " #" + info.PartIndex : info.PartType + "#" + info.PartIndex)
				: spec.DisplayName;

			ManagedPart template = null;
			bool addedToCollection = false;
			bool registeredVariant = false;
			bool wroteExtension = false;
			PartExtensionData previousExtension = default;
			bool hadPreviousExtension = false;

			try
			{
				if (spec.BaseTemplate.HasValue)
				{
					PartTypeInfo baseInfo = spec.BaseTemplate.Value;
					if (!collection.TryFindPart(baseInfo, out ManagedPart basePart) || basePart == null)
					{
						error = "找不到基部件模板 " + baseInfo.PartType + "#" + baseInfo.PartIndex;
						return false;
					}
					template = UnityEngine.Object.Instantiate(basePart);
					if (basePart.transform.parent != null)
					{
						template.transform.SetParent(basePart.transform.parent, false);
					}
				}
				else
				{
					template = CreateBlankPartTemplate(info, displayName, factory.RuntimePartListRoot);
				}

				template.PartType = info.PartType;
				template.PartIndex = info.PartIndex;
				template.gameObject.name = displayName;
				template.name = displayName;

				// 写入物理与连接扩展参数（在 AddPrefab 之前，保证 PartEntityFactory 读到最新值）。
				if (factory.PartExtensionMap != null)
				{
					hadPreviousExtension = factory.PartExtensionMap.TryGetValue(info, out previousExtension);
					if (spec.ExtensionData.HasValue)
					{
						factory.PartExtensionMap[info] = spec.ExtensionData.Value;
						wroteExtension = true;
					}
					else if (spec.BaseTemplate.HasValue && factory.PartExtensionMap.TryGetValue(spec.BaseTemplate.Value, out PartExtensionData baseExt))
					{
						factory.PartExtensionMap[info] = baseExt;
						wroteExtension = true;
					}
					else if (!hadPreviousExtension)
					{
						factory.PartExtensionMap[info] = PartFactory.DefaultExtension;
						wroteExtension = true;
					}
				}

				// 登记精灵换皮与模板自定义回调（必须在 AddPrefab 之前）。
				if (spec.ChildSkins != null && spec.ChildSkins.Count > 0)
				{
					ModSprites.SetSkins(template.gameObject, spec.ChildSkins);
				}
				if (!string.IsNullOrEmpty(spec.MainSpriteKey))
				{
					SpriteBase rootSprite = template.GetComponent<SpriteBase>();
					if (rootSprite != null)
					{
						rootSprite.SpriteName = spec.MainSpriteKey;
						rootSprite.Apply();
					}
					else
					{
						ModSprites.SetVariantSkin(template.gameObject, spec.MainSpriteKey);
					}
				}
				spec.ConfigureTemplate?.Invoke(template);

				// 写入集合与登记表。
				collection.AddPart(info, template);
				addedToCollection = true;
				s_parts[info] = spec;
				s_ownedTemplates[info] = template;

				if (!isCustomType && spec.BaseTemplate.HasValue)
				{
					PartVariants.Register(info, spec.BaseTemplate.Value, displayName);
					registeredVariant = true;
				}

				// 注册建造面板图标（如果提供了 IconSpriteKey）。
				if (!string.IsNullOrEmpty(spec.IconSpriteKey))
				{
					ModParts.RegisterVariantIcon(info, spec.IconSpriteKey);
				}

				// 增量烘焙 ECS 预制体。
				PartEntitySpawner spawner = manager.EntitySpawner;
				if (spawner != null)
				{
					spawner.AddPrefab(template);
				}
				else
				{
					Debug.LogWarning("[Mods] 自定义部件 " + displayName + " 暂未建 ECS 预制体（PartEntitySpawner 尚未初始化）");
				}

				RaiseChanged();
				Debug.Log("[Mods] 已注册自定义部件 " + displayName + " → " + info.PartType + "#" + info.PartIndex);
				return true;
			}
			catch (Exception ex)
			{
				s_parts.Remove(info);
				s_ownedTemplates.Remove(info);
				if (registeredVariant) PartVariants.Unregister(info);
				if (addedToCollection) collection.RemovePart(info);
				if (wroteExtension && factory.PartExtensionMap != null)
				{
					if (hadPreviousExtension) factory.PartExtensionMap[info] = previousExtension;
					else factory.PartExtensionMap.Remove(info);
				}
				if (template != null) UnityEngine.Object.Destroy(template.gameObject);
				error = "注册自定义部件失败：" + ex.Message;
				return false;
			}
		}

		/// <summary>创建干净的 1×1 空白部件模板（不依赖克隆任何原版 prefab）。</summary>
		public static ManagedPart CreateBlankPartTemplate(PartTypeInfo info, string displayName, Transform parent = null)
		{
			GameObject go = new GameObject(string.IsNullOrEmpty(displayName) ? ("ModPart_" + (int)info.PartType + "_" + info.PartIndex) : displayName);
			go.layer = 6; // Part layer（与 PartGroup_*.prefab 一致）
			if (parent != null)
			{
				go.transform.SetParent(parent, worldPositionStays: false);
			}
			go.transform.localPosition = Vector3.zero;
			go.transform.localRotation = Quaternion.identity;
			go.transform.localScale = Vector3.one;

			BoxCollider box = go.AddComponent<BoxCollider>();
			box.center = Vector3.zero;
			box.size = Vector3.one;

			MeshFilter mf = go.AddComponent<MeshFilter>();
			mf.sharedMesh = Resources.GetBuiltinResource<Mesh>("Quad.fbx");

			MeshRenderer mr = go.AddComponent<MeshRenderer>();
			if (CoreManager.Instance != null && CoreManager.Instance.Resources != null
				&& CoreManager.Instance.Resources.TryLoadAsset<Material>("Part_Texture_0", out Material baseMat))
			{
				mr.sharedMaterial = baseMat;
			}

			go.AddComponent<MaterialSprite>();

			ManagedPart managed = go.AddComponent<ManagedPart>();
			managed.PartType = info.PartType;
			managed.PartIndex = info.PartIndex;
			return managed;
		}

		/// <summary>注销单个自定义部件。</summary>
		public static bool UnregisterPart(PartTypeInfo info)
		{
			bool existed = s_parts.Remove(info);
			PartManager manager = PartManager.Instance;
			PartFactory factory = manager != null ? manager.Factory : null;
			PartCollection<ManagedPart> collection = factory != null ? factory.PartCollection : null;

			if (manager != null && manager.EntitySpawner != null)
			{
				manager.EntitySpawner.RemovePrefab(info);
			}
			if (collection != null)
			{
				collection.RemovePart(info);
			}
			if (factory != null && factory.PartExtensionMap != null)
			{
				factory.PartExtensionMap.Remove(info);
			}
			PartVariants.Unregister(info);
			ModPartButtons.UnregisterPartButtons(info.PartType, info.PartIndex);

			if (s_ownedTemplates.TryGetValue(info, out ManagedPart owned))
			{
				s_ownedTemplates.Remove(info);
				if (owned != null)
				{
					UnityEngine.Object.Destroy(owned.gameObject);
				}
			}

			if (existed)
			{
				RaiseChanged();
			}
			return existed;
		}

		/// <summary>注销整个自定义顶级 <see cref="PartType"/> 及其下全部变体与按钮。</summary>
		public static bool UnregisterPartType(PartType partType)
		{
			List<PartTypeInfo> partsToRemove = null;
			foreach (PartTypeInfo key in s_parts.Keys)
			{
				if (key.PartType == partType)
				{
					partsToRemove ??= new List<PartTypeInfo>();
					partsToRemove.Add(key);
				}
			}
			if (partsToRemove != null)
			{
				for (int i = 0; i < partsToRemove.Count; i++)
				{
					UnregisterPart(partsToRemove[i]);
				}
			}
			ModPartButtons.UnregisterPartButtons(partType, -1);

			if (s_types.TryGetValue(partType, out ModPartTypeSpec spec))
			{
				s_types.Remove(partType);
				if (!string.IsNullOrEmpty(spec.Id))
				{
					s_typeById.Remove(spec.Id);
				}
				RaiseChanged();
				return true;
			}
			return partsToRemove != null && partsToRemove.Count > 0;
		}

		/// <summary>按 Mod 标识一键注销该 Mod 注册的全部部件、部件类型、按钮与音频资源。</summary>
		public static int UnregisterOwner(string ownerId)
		{
			if (string.IsNullOrEmpty(ownerId)) return 0;
			int removed = 0;

			List<PartTypeInfo> partsToRemove = null;
			foreach (KeyValuePair<PartTypeInfo, ModPartSpec> kv in s_parts)
			{
				if (string.Equals(kv.Value.OwnerId, ownerId, StringComparison.OrdinalIgnoreCase))
				{
					partsToRemove ??= new List<PartTypeInfo>();
					partsToRemove.Add(kv.Key);
				}
			}
			if (partsToRemove != null)
			{
				for (int i = 0; i < partsToRemove.Count; i++)
				{
					if (UnregisterPart(partsToRemove[i])) removed++;
				}
			}

			List<PartType> typesToRemove = null;
			foreach (KeyValuePair<PartType, ModPartTypeSpec> kv in s_types)
			{
				if (string.Equals(kv.Value.OwnerId, ownerId, StringComparison.OrdinalIgnoreCase))
				{
					typesToRemove ??= new List<PartType>();
					typesToRemove.Add(kv.Key);
				}
			}
			if (typesToRemove != null)
			{
				for (int i = 0; i < typesToRemove.Count; i++)
				{
					if (UnregisterPartType(typesToRemove[i])) removed++;
				}
			}

			ModPartButtons.UnregisterOwner(ownerId);
			ModAudio.UnloadOwner(ownerId);
			return removed;
		}

		// ───────────────────────── 宿主查询接口 ─────────────────────────

		public static bool TryGetTypeSpec(PartType partType, out ModPartTypeSpec spec)
		{
			return s_types.TryGetValue(partType, out spec);
		}

		public static bool TryGetPartSpec(PartTypeInfo info, out ModPartSpec spec)
		{
			return s_parts.TryGetValue(info, out spec);
		}

		public static bool TryGetTypeDisplayName(PartType partType, out string displayName)
		{
			if (s_types.TryGetValue(partType, out ModPartTypeSpec spec) && !string.IsNullOrEmpty(spec.DisplayName))
			{
				displayName = spec.DisplayName;
				return true;
			}
			displayName = null;
			return false;
		}

		public static bool TryGetPartDisplayName(PartTypeInfo info, out string displayName)
		{
			if (s_parts.TryGetValue(info, out ModPartSpec spec) && !string.IsNullOrEmpty(spec.DisplayName))
			{
				displayName = spec.DisplayName;
				return true;
			}
			displayName = null;
			return false;
		}

		public static bool TryGetAutoAlignMode(PartTypeInfo info, out PartAutoAlignMode mode)
		{
			if (s_types.TryGetValue(info.PartType, out ModPartTypeSpec spec))
			{
				mode = spec.AutoAlignMode;
				return true;
			}
			mode = PartAutoAlignMode.None;
			return false;
		}

		public static bool RequiresIndependentBody(PartTypeInfo info)
		{
			if (s_parts.TryGetValue(info, out ModPartSpec partSpec) && partSpec.RequiresIndependentBody)
			{
				return true;
			}
			if (s_types.TryGetValue(info.PartType, out ModPartTypeSpec typeSpec) && typeSpec.RequiresIndependentBody)
			{
				return true;
			}
			return false;
		}

		public static bool IsKinematic(PartTypeInfo info)
		{
			if (s_parts.TryGetValue(info, out ModPartSpec partSpec) && partSpec.IsKinematic)
			{
				return true;
			}
			if (s_types.TryGetValue(info.PartType, out ModPartTypeSpec typeSpec) && typeSpec.IsKinematic)
			{
				return true;
			}
			return false;
		}

		public static bool IsContainer(PartType partType)
		{
			return s_types.TryGetValue(partType, out ModPartTypeSpec typeSpec) && typeSpec.IsContainer;
		}

		internal static PartBehavior CreateBehavior(PartTypeInfo info)
		{
			if (s_parts.TryGetValue(info, out ModPartSpec spec) && spec.BehaviorFactory != null)
			{
				PartBehavior behavior = spec.BehaviorFactory();
				if (behavior != null)
				{
					behavior.Kind = PartGameplayKind.ModCustom;
					return behavior;
				}
			}
			return null;
		}

		internal static void InvokeConfigureEntityPrefab(PartTypeInfo info, EntityManager em, Entity prefabEntity)
		{
			if (s_parts.TryGetValue(info, out ModPartSpec spec) && spec.ConfigureEntityPrefab != null)
			{
				spec.ConfigureEntityPrefab(em, prefabEntity);
			}
		}

		internal static void ClearRuntimeTemplates()
		{
			s_ownedTemplates.Clear();
		}

		private static int DeriveStableTypeId(string id)
		{
			unchecked
			{
				uint hash = 2166136261u;
				for (int i = 0; i < id.Length; i++)
				{
					hash ^= char.ToLowerInvariant(id[i]);
					hash *= 16777619u;
				}
				return CustomTypeBase + (int)(hash % 8000u);
			}
		}

		private static void RaiseChanged()
		{
			Changed?.Invoke();
		}
	}
}
