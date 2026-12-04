using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Networking;
using UButton = UnityEngine.UI.Button;

namespace Bpsim.Workshop
{
	/// <summary>
	/// 应用界面侧栏「创意工坊」：我是谁 / 我的上传 / 我的下载 / 浏览 / 安装 / 投稿 / 删除。
	/// UI 运行时构建（圆角按钮 + 大字号），页面 prefab 只需根物体 + RectTransform + 本脚本。
	/// </summary>
	public class WorkshopInterface : MonoBehaviour
	{
		public const string PageName = "WorkshopInterface";
		public const string LocaleId = "AppInterface_Workshop";

		/// <summary>
		/// 简介的字数上限。索引（index.json）是所有人都要下载的，简介过长会把它撑大
		/// （曾有人传了 1600+ 字的简介，索引因此从 4.8KB 涨到 9.2KB）；这里在输入框上直接限长。
		/// </summary>
		public const int MaxSummaryChars = 5000;

		/// <summary>
		/// 工坊页要在最上层所需的 Canvas 排序值。
		/// 工程里运行时自建的叠加层用的排序：建造工具栏 25000 / 建造编辑器 24000 / 连接预览 24500 /
		/// 部件调整面板 29500 / 部件参数面板与 BPEditor 外壳 30000 / 修改标记·强制连接连线·BPEditor 画布 31000 /
		/// 自制说明书与图片查看器 32000 —— 没有比这更高的，所以取 32700。
		/// 见 <see cref="RaiseHostCanvas"/>。
		/// </summary>
		public const int TopSortingOrder = 32700;

		/// <summary>工坊页当前是否正在显示（其它叠加层据此让位：uGUI 被画布层级压住，IMGUI 要自己跳过绘制）。</summary>
		public static bool IsShowing { get; private set; }
		internal bool SimCatalog { get; set; }

		private Canvas m_hostCanvas;      // 应用界面的根 Canvas（prefab 里 SortingOrder = 0）
		private int m_hostCanvasOrder;    // 它原来的排序值（页面隐藏时还原）

		private const float RowHeight = 158f;
		private const float RowGap = 10f;
		private const float ThumbW = 200f;
		private const float ThumbH = 112f;
		private const float AuthorRowTop = 112f;   // 作者行(头像+作者名)距行顶的像素

		private const float HeaderTop = 16f;
		private const float MeAvatarSize = 74f;
		private const float HeaderButtonTop = HeaderTop + (MeAvatarSize - WorkshopUi.ButtonHeight) * 0.5f;
		private const float HeaderSearchTop = HeaderTop + MeAvatarSize + 12f;
		private const float ListTop = HeaderSearchTop + WorkshopUi.ButtonHeight + 10f;
		private const float FilterWidth = 232f;
		private const float ListLeft = 18f + FilterWidth + 16f;

		// 列表行的文字列内缩（像素）：左让开缩略图、右让开操作按钮。
		// 以前用的是归一化百分比，窄屏/宽屏下左侧会压到缩略图上；改成像素后任何宽度都不会重叠。
		private const float RowTextLeft = 200f;
		private const float RowTextRight = 192f;
		private const float RowAvatarSize = 34f;
		private const float RowAuthorRight = RowTextRight + RowAvatarSize + 8f;   // 作者名右边界（让开右侧头像）
		private const float RowAuthorWidth = 300f;
		private const float RowNameRight = RowAuthorRight + RowAuthorWidth + 8f;  // 名字右边界（让开头像+作者名）

		private static readonly Color Dim = new Color(0f, 0f, 0f, 0.62f);
		/// <summary>「我自己的投稿」用的绿色（名字与作者名同色，替代之前的「（我的）」后缀）。</summary>
		private static readonly Color MineTextColor = new Color(0.6f, 0.9f, 0.72f, 1f);

		private enum Tab { All = 0, Mine = 1, Downloaded = 2 }

		private Text m_status;
		private InputField m_search;
		// 搜索范围（点按钮循环）：键是 WorkshopCatalog.MatchesQuery 认的字段前缀，空 = 全字段
		private static readonly string[] kSearchScopeKeys = { "", "名称", "作者", "简介", "开发者", "码" };
		private static readonly string[] kSearchScopeZh = { "全部", "名称", "作者", "简介", "作者ID", "组件码" };
		private static readonly string[] kSearchScopeEn = { "All", "Name", "Author", "Summary", "DevID", "Code" };
		private int m_searchScopeIndex;
		private GameObject m_searchScopeBtn;
		private RectTransform m_content;
		private RectTransform m_listRect;      // 列表视口（算"能看见几行"，用于滚到底限位）
		private int m_totalRows;               // 当前列表一共几行（按列数折算）
		private Image m_meAvatar;
		private Text m_meName;
		private Action m_closeFilterDrawer;
		private readonly List<GameObject> m_rows = new List<GameObject>();
		private readonly List<GameObject> m_modalStack = new List<GameObject>();

		private Tab m_tab = Tab.All;
		private WorkshopCatalog.TypeFilter m_typeFilter = WorkshopCatalog.TypeFilter.All;
		private string m_bpFilter = string.Empty;
		private int m_scrollRow;
		private float m_scrollCurrent;   // 平滑滚动用的当前值（行）
		private bool m_busy;
		private string m_pendingConfirm;
		// 状态栏"粘住"的消息（操作结果/错误先留住，别被索引信息立刻覆盖，见 SetStatus）
		private string m_statusSticky;
		private float m_statusStickyUntil;

		private int m_columns = 1;

		private readonly Dictionary<string, Texture2D> m_texCache = new Dictionary<string, Texture2D>();

		private void Awake()
		{
			WorkshopProfile.Load();
			BuildUI();
			WorkshopService.Ensure().IndexChanged += OnIndexChanged;
		}


		/// <summary>搜索范围按钮的文案（当前选中的那一种）。</summary>
		private string SearchScopeLabel()
		{
			int i = Mathf.Clamp(m_searchScopeIndex, 0, kSearchScopeKeys.Length - 1);
			return WorkshopPlatform.Text(kSearchScopeZh[i], kSearchScopeEn[i]);
		}

		/// <summary>
		/// 把"搜索框里的字 + 选定的搜索范围"拼成匹配用的查询串：
		/// 选了范围就拼成 `名称:xxx`（WorkshopCatalog.MatchesQuery 认这种前缀），全部则原样。
		/// </summary>
		private string BuildSearchQuery()
		{
			string raw = m_search != null ? (m_search.text ?? "") : "";
			if (m_searchScopeIndex <= 0 || m_searchScopeIndex >= kSearchScopeKeys.Length) return raw;
			string term = raw.Trim();
			if (term.Length == 0) return raw;
			return kSearchScopeKeys[m_searchScopeIndex] + ":" + term;
		}

		/// <summary>「当前列数」按钮的文案。</summary>
		private string LayoutLabel()
		{
			return m_columns == 2 ? WorkshopPlatform.Text("两列", "2 cols") : WorkshopPlatform.Text("一列", "1 col");
		}

		internal void RefreshIndex()
		{
			WorkshopService.Ensure().LoadIndex(forceRemote: true);
			UpdateStatus();
		}

		private void OnDestroy()
		{
			if (WorkshopService.Instance != null) WorkshopService.Instance.IndexChanged -= OnIndexChanged;
			foreach (KeyValuePair<string, Texture2D> kv in m_texCache)
			{
				if (kv.Value != null) UnityEngine.Object.Destroy(kv.Value);
			}
			m_texCache.Clear();
		}

		private void OnEnable()
		{
			// 工坊页要压在所有东西上面（见 RaiseHostCanvas）。
			IsShowing = true;
			RaiseHostCanvas();
			WorkshopProfile.Load();
			RefreshMe();
			Rebuild();
			RefreshIndex();
		}

		private void OnDisable()
		{
			IsShowing = false;
			RestoreHostCanvas();
			m_closeFilterDrawer?.Invoke();
			CloseAllModals();

		}

		/// <summary>
		/// 把工坊页所在的**根 Canvas**（应用界面画布，prefab 里 SortingOrder = 0）临时提到
		/// <see cref="TopSortingOrder"/>：否则工程里运行时自建的那些叠加层（建造工具栏 25000、
		/// 连接预览 24500、修改标记/强制连接连线 31000、自制说明书 32000 …）都会画在工坊页上面。
		/// 页面隐藏时由 <see cref="RestoreHostCanvas"/> 还原。
		/// </summary>
		private void RaiseHostCanvas()
		{
			try
			{
				Canvas top = null;
				Transform t = transform;
				while (t != null)
				{
					Canvas c = t.GetComponent<Canvas>();
					if (c != null) top = c;
					t = t.parent;
				}
				if (top == null) return;   // 还没挂到画布下（Instantiate 的那一帧），下次 OnEnable 再试
				m_hostCanvas = top;
				m_hostCanvasOrder = top.sortingOrder;
				top.sortingOrder = TopSortingOrder;
			}
			catch (System.Exception e)
			{
				Debug.LogWarning("[Workshop] 提升画布层级失败: " + e.Message);
			}
		}

		private void RestoreHostCanvas()
		{
			try
			{
				if (m_hostCanvas != null) m_hostCanvas.sortingOrder = m_hostCanvasOrder;
			}
			catch { }
			m_hostCanvas = null;
		}

		private void Update()
		{
			UpdateScrollAnimation();
		}

		/// <summary>列表滚动动画：OnListStep 只改目标行，这里平滑追过去（不瞬移）。</summary>
		private void UpdateScrollAnimation()
		{
			if (m_content == null) return;
			float target = m_scrollRow * (RowHeight + RowGap);
			if (Mathf.Abs(m_scrollCurrent - target) < 0.5f)
			{
				m_scrollCurrent = target;
			}
			else
			{
				float k = 1f - Mathf.Exp(-14f * Time.unscaledDeltaTime);
				m_scrollCurrent = Mathf.Lerp(m_scrollCurrent, target, k);
			}
			m_content.anchoredPosition = new Vector2(0f, m_scrollCurrent);
		}

		private void OnIndexChanged()
		{
			// 页面没打开就先不建行：此时 StartCoroutine 会失败（"gameObject is inactive"），
			// 缩略图/头像也加载不了；等 OnEnable（真正打开时）再统一重建。
			if (!gameObject.activeInHierarchy) return;
			Rebuild();
		}

		// ================= 骨架 =================

		private void BuildUI()
		{
			if (m_search != null) return;

			Image bg = WorkshopUi.PanelImage(transform, "Bg", WorkshopUi.Panel, 0);
			WorkshopUi.Stretch(bg.rectTransform, 0f, 0f, 0f, 0f);

			// ---- 我是谁：放大后的方形头像(120) + 名字/开发者ID + 右侧按钮，全在同一行 ----
			m_meAvatar = WorkshopUi.PanelImage(transform, "MeAvatar", new Color(1f, 1f, 1f, 0.10f), 20);
			AddImagePlaceholder(m_meAvatar, "无头像", 18);
			RectTransform av = m_meAvatar.rectTransform;
			av.anchorMin = new Vector2(0f, 1f); av.anchorMax = new Vector2(0f, 1f); av.pivot = new Vector2(0f, 1f);
			av.anchoredPosition = new Vector2(20f, -HeaderTop); av.sizeDelta = new Vector2(MeAvatarSize, MeAvatarSize);

			m_meName = WorkshopUi.Label(transform, "MeName", "", 34f, TextAnchor.LowerLeft, WorkshopUi.Text);
			WorkshopUi.AnchorTop(m_meName.rectTransform, 0.070f, 0.59f, HeaderTop, 38f);
			WorkshopUi.Fit(m_meName, 18, 34);

			Text meHint = WorkshopUi.Label(transform, "MeHint", "", 20f, TextAnchor.UpperLeft, WorkshopUi.TextDim);
			WorkshopUi.AnchorTop(meHint.rectTransform, 0.070f, 0.59f, HeaderTop + 42f, 28f);
			WorkshopUi.Fit(meHint, 13, 20);
			m_meHint = meHint;

			// 按钮与头像/名字同一行（头像右侧、垂直居中；不占用额外高度）
			// 注：没有单独的「快捷密码」按钮 —— 它和「编辑我的资料」是同一个面板，已合并。
			GameObject edit = WorkshopUi.Button(transform, "BtnMe", WorkshopPlatform.Text("编辑我的资料", "Edit profile"), WorkshopUi.Neutral, ShowProfile);
			WorkshopUi.AnchorTop((RectTransform)edit.transform, 0.600f, 0.735f, HeaderButtonTop, WorkshopUi.ButtonHeight);

			GameObject up = WorkshopUi.Button(transform, "BtnUpload", "＋ 投稿", WorkshopUi.Primary, ShowUpload);
			WorkshopUi.AnchorTop((RectTransform)up.transform, 0.743f, 0.890f, HeaderButtonTop, WorkshopUi.ButtonHeight);

			BuildFilterDrawers();

			// ---- 搜索 + 搜索范围 + 状态 ----
			m_search = WorkshopUi.Input(transform, "Search", WorkshopPlatform.Text("搜索名称 / 作者 / 简介…", "Search name / author / summary…"), false);
			WorkshopUi.AnchorTop((RectTransform)m_search.transform, 0.17f, 0.45f, HeaderSearchTop, WorkshopUi.ButtonHeight);
			m_search.onValueChanged.AddListener(delegate { Rebuild(); });

			// 搜索范围：全部 / 名称 / 作者 / 简介 / 作者ID / 组件码（点一下循环到下一种）
			m_searchScopeBtn = WorkshopUi.Button(transform, "BtnScope", SearchScopeLabel(), WorkshopUi.Neutral, null);
			WorkshopUi.AnchorTop((RectTransform)m_searchScopeBtn.transform, 0.46f, 0.57f, HeaderSearchTop, WorkshopUi.ButtonHeight);
			Bind(m_searchScopeBtn, delegate
			{
				m_searchScopeIndex = (m_searchScopeIndex + 1) % kSearchScopeKeys.Length;
				WorkshopUi.SetButtonText(m_searchScopeBtn, SearchScopeLabel());
				SetButtonColor(m_searchScopeBtn, m_searchScopeIndex == 0 ? WorkshopUi.Neutral : WorkshopUi.Primary);
				Rebuild();
			});

			m_status = WorkshopUi.Label(transform, "Status", "", WorkshopUi.FontBody, TextAnchor.MiddleLeft, WorkshopUi.TextDim);
			WorkshopUi.AnchorTop(m_status.rectTransform, 0.585f, 0.875f, HeaderSearchTop, WorkshopUi.ButtonHeight);
			WorkshopUi.Fit(m_status, 13, 20);   // 长错误信息自动缩小，避免溢出/被切

			// 布局切换：两列（默认，空间利用率高）↔ 一列
			GameObject layoutBtn = WorkshopUi.Button(transform, "BtnLayout", LayoutLabel(), m_columns == 2 ? WorkshopUi.Primary : WorkshopUi.Neutral, null);
			WorkshopUi.AnchorTop((RectTransform)layoutBtn.transform, 0.882f, 0.984f, HeaderSearchTop, WorkshopUi.ButtonHeight);
			Bind(layoutBtn, delegate
			{
				m_columns = (m_columns == 2) ? 1 : 2;
				WorkshopUi.SetButtonText(layoutBtn, LayoutLabel());
				SetButtonColor(layoutBtn, m_columns == 2 ? WorkshopUi.Primary : WorkshopUi.Neutral);
				RebuildFromTop();
			});

			// ---- 列表 ----
			Image listBg = WorkshopUi.PanelImage(transform, "ListBg", new Color(0f, 0f, 0f, 0.25f), 18);
			RectTransform lrt = listBg.rectTransform;
			lrt.anchorMin = Vector2.zero;
			lrt.anchorMax = Vector2.one;
			lrt.offsetMin = new Vector2(ListLeft, 16f);
			lrt.offsetMax = new Vector2(-18f, -ListTop);
			listBg.gameObject.AddComponent<RectMask2D>();
			m_listRect = lrt;   // 记下来：滚动到底的限位要用它算"能看见几行"
			WorkshopScrollArea scroll = listBg.gameObject.AddComponent<WorkshopScrollArea>();
			scroll.PixelsPerStep = RowHeight + RowGap;
			scroll.OnStep = OnListStep;

			m_content = WorkshopUi.Rect(listBg.transform, "Content");
			m_content.anchorMin = new Vector2(0f, 1f);
			m_content.anchorMax = new Vector2(1f, 1f);
			m_content.pivot = new Vector2(0.5f, 1f);
			m_content.offsetMin = Vector2.zero;
			m_content.offsetMax = Vector2.zero;

			RefreshMe();
			Rebuild();
		}

		private Text m_meHint;

		private void BuildFilterDrawers()
		{
			RectTransform column = WorkshopUi.Rect(transform, "FilterDrawers");
			column.anchorMin = new Vector2(0f, 0f);
			column.anchorMax = new Vector2(0f, 1f);
			column.offsetMin = new Vector2(18f, 16f);
			column.offsetMax = new Vector2(18f + FilterWidth, -HeaderSearchTop);
			var layout = column.gameObject.AddComponent<VerticalLayoutGroup>();
			layout.childControlHeight = true;
			layout.childControlWidth = true;
			layout.childForceExpandHeight = false;
			layout.spacing = 8f;

			string[] versions = WorkshopBpVersion.All;
			var versionLabels = new string[versions.Length + 1];
			versionLabels[0] = "全部版本";
			for (int i = 0; i < versions.Length; i++) versionLabels[i + 1] = WorkshopBpVersion.Label(versions[i]);

			AddFilterDrawer(column, "VersionFilter", "版本", versionLabels, Array.IndexOf(versions, m_bpFilter) + 1,
				index => m_bpFilter = index == 0 ? string.Empty : versions[index - 1]);
			AddFilterDrawer(column, "CategoryFilter", "分类", new[] { "全部", "存档", "插件包", "其他" },
				(int)m_typeFilter, index => m_typeFilter = (WorkshopCatalog.TypeFilter)index);
			AddFilterDrawer(column, "MyFilter", "我的", new[] { "全部", "我的上传", "我的下载" },
				(int)m_tab, index => m_tab = (Tab)index);
		}

		private void AddFilterDrawer(RectTransform column, string name, string label, string[] options, int selected, Action<int> select)
		{
			GameObject header = WorkshopUi.Button(column, name, string.Empty, WorkshopUi.Neutral, null);
			header.AddComponent<LayoutElement>().preferredHeight = WorkshopUi.ButtonHeight;

			RectTransform drawer = WorkshopUi.Rect(column, name + "Options");
			var layout = drawer.gameObject.AddComponent<VerticalLayoutGroup>();
			layout.padding = new RectOffset(12, 0, 0, 0);
			layout.spacing = 4f;
			layout.childControlHeight = true;
			layout.childControlWidth = true;
			layout.childForceExpandHeight = false;
			var buttons = new GameObject[options.Length];

			void SetExpanded(bool expanded)
			{
				drawer.gameObject.SetActive(expanded);
				WorkshopUi.SetButtonText(header, label + " · " + options[selected] + (expanded ? "  ▴" : "  ▾"));
			}

			void Close()
			{
				SetExpanded(false);
				m_closeFilterDrawer = null;
			}

			for (int i = 0; i < options.Length; i++)
			{
				int index = i;
				buttons[i] = WorkshopUi.Button(drawer, name + "Option" + i, options[i],
					i == selected ? WorkshopUi.Primary : WorkshopUi.Neutral, () =>
					{
						SetButtonColor(buttons[selected], WorkshopUi.Neutral);
						selected = index;
						SetButtonColor(buttons[selected], WorkshopUi.Primary);
						Close();
						select(index);
						RebuildFromTop();
					});
				buttons[i].AddComponent<LayoutElement>().preferredHeight = 44f;
			}
			SetExpanded(false);
			Bind(header, () =>
			{
				bool expand = !drawer.gameObject.activeSelf;
				m_closeFilterDrawer?.Invoke();
				if (!expand) return;
				SetExpanded(true);
				m_closeFilterDrawer = Close;
			});
		}

		private void RebuildFromTop()
		{
			m_scrollRow = 0;
			m_scrollCurrent = 0f;
			m_content.anchoredPosition = Vector2.zero;
			Rebuild();
		}

		private void RefreshMe()
		{
			string name = WorkshopProfile.Name;
			if (m_meName != null) m_meName.text = string.IsNullOrEmpty(name) ? WorkshopPlatform.Text("（未设置名字）", "(no name)") : name;

			if (m_meHint != null)
			{
				string devId = WorkshopProfile.DevId;
				string idText = string.IsNullOrEmpty(devId)
					? WorkshopPlatform.Text("未设开发者 ID", "no developer ID")
					: (WorkshopPlatform.Text("开发者 ID ", "dev ID ") + devId);
				string key = WorkshopProfile.ShortcutPassword;
				string keyText = string.IsNullOrEmpty(key)
					? WorkshopPlatform.Text("未设快捷密码", "no saved key")
					: WorkshopPlatform.Text("快捷密码已保存", "saved key set");
				m_meHint.text = idText + "  ·  " + keyText;
			}

			if (m_meAvatar != null)
			{
				Texture2D tex = WorkshopProfile.GetAvatarTexture();
				if (tex != null) Apply(m_meAvatar, tex);
				else if (m_meAvatar.type == Image.Type.Simple) ShowPreview(m_meAvatar, null);
			}
		}

		private void OnListStep(int steps)
		{
			// 只改"目标行"，实际位置由 UpdateScrollAnimation 平滑追过去（带缓动，不瞬移）。
			// 上下都要限位：到顶就停、**到底也停**（以前只有 Max(0, …)，划到底还能一直往下滑）。
			m_scrollRow = Mathf.Clamp(m_scrollRow + steps, 0, MaxScrollRow());
		}

		/// <summary>列表能滚到的最大"第一行行号"（划到底就停）。</summary>
		private int MaxScrollRow()
		{
			float viewH = (m_listRect != null) ? m_listRect.rect.height : 0f;
			int visible = Mathf.Max(1, Mathf.FloorToInt(viewH / (RowHeight + RowGap)));
			return Mathf.Max(0, m_totalRows - visible);
		}


		// ================= 列表 =================

		private void Rebuild()
		{
			if (m_content == null) return;
			// 页面不激活时 StartCoroutine 会失败（缩略图/头像起不来），直接跳过，交给 OnEnable 重建。
			if (!gameObject.activeInHierarchy) return;
			for (int i = 0; i < m_rows.Count; i++)
			{
				if (m_rows[i] != null) UnityEngine.Object.Destroy(m_rows[i]);
			}
			m_rows.Clear();

			WorkshopService svc = WorkshopService.Ensure();
			string rebuildQuery = BuildSearchQuery();
			WorkshopIndex catalog = svc.GetCatalog(SimCatalog, out _, out _);
			List<WorkshopPack> packs = WorkshopCatalog.Filter(catalog, rebuildQuery, m_typeFilter);

			List<WorkshopPack> shown = new List<WorkshopPack>();
			for (int i = 0; i < packs.Count; i++)
			{
				WorkshopPack p = packs[i];
				if (p.FromBpssCatalog == SimCatalog) continue;
				if (m_tab == Tab.Mine && !IsMinePack(p)) continue;
				if (m_tab == Tab.Downloaded && !WorkshopLocalStore.IsInstalled(p.id)) continue;
				shown.Add(p);
			}

			// 「我的上传」：本机记录里"还没进索引"的也要列出来，否则刚上传的看不到
			if (m_tab == Tab.Mine && SimCatalog)
			{
				List<WorkshopRecordEntry> mine = WorkshopLocalStore.ListMine();
				for (int i = 0; i < mine.Count; i++)
				{
					WorkshopRecordEntry e = mine[i];
					if (e == null || string.IsNullOrEmpty(e.id)) continue;
					bool inIndex = false;
					for (int k = 0; k < shown.Count; k++)
					{
						if (shown[k] != null && shown[k].id == e.id) { inIndex = true; break; }
					}
					if (inIndex) continue;

					WorkshopPack stub = new WorkshopPack();
					stub.id = e.id;
					stub.name = e.id;
					stub.version = e.version;
					stub.notIndexed = true;
					stub.summary = WorkshopPlatform.Text("（尚未进入索引：等 PR 合并 / 索引重建）", "(not in index yet: waiting for PR merge / index rebuild)");
					if (!WorkshopCatalog.MatchesQuery(stub, rebuildQuery)) continue;
					if (!WorkshopCatalog.MatchesType(stub, m_typeFilter)) continue;
					// 本机刚上传、还没进索引的：按"现在"算最新，排在列表最前
					WorkshopSeenStore.Set(stub.id, stub.version, System.DateTime.UtcNow.Ticks);
					shown.Add(stub);
				}
			}

			// 排序：从新到旧。索引里没有上传时间，用"本机第一次见到这个包"的时间；
			// 新出现的包（别人刚上传/我刚投稿进索引）会立刻排到最前。
			StampSeenTimes(catalog);
			SortNewestFirst(shown);

			// 索引里缺 contentType / save 的包（仓库侧索引服务不输出这两个字段）：
			// ①先用本地缓存的 pack.json 补齐；②再用"扫描包体"的结论补齐（别的版本 / 早期客户端
			//   上传的包连 pack.json 都没写类型，只能看 zip 里有没有 save/ 或 package.json）；
			// ③仍缺的记下来去取 pack.json（几百字节/个），取到再重画。
			List<WorkshopPack> needMeta = new List<WorkshopPack>();
			for (int i = 0; i < shown.Count; i++)
			{
				WorkshopPack p = shown[i];
				if (p == null || p.notIndexed) continue;
				// 需要补的情况：类型没写；或写了"存档"但缺存档信息（安装要用到关卡/版本）
				bool needType = string.IsNullOrEmpty(p.contentType);
				bool needSave = p.IsSave && p.save == null;
				if (!needType && !needSave) continue;

				if (WorkshopPackMetaStore.Has(p.id, p.version)) ApplyPackMeta(p);
				if (TypeUnknown(p) && WorkshopScanStore.Has(p.id, p.version)) ApplyScannedType(p);

				needType = string.IsNullOrEmpty(p.contentType);
				needSave = p.IsSave && p.save == null;
				if (!needType && !needSave) continue;
				if (!WorkshopPackMetaStore.Has(p.id, p.version)) needMeta.Add(p);
			}

			// 版本筛选（BP 变体）：必须放在"补齐 pack.json"之后 —— 索引里没有这个字段。
			// 多选：包的适配版本集合里包含所选版本即算命中。
			if (!string.IsNullOrEmpty(m_bpFilter))
			{
				for (int i = shown.Count - 1; i >= 0; i--)
				{
					WorkshopPack p = shown[i];
					if (p == null || !WorkshopBpVersion.Contains(p.bpVersion, m_bpFilter)) shown.RemoveAt(i);
				}
			}

			// 网格布局：默认两列（空间利用率高），可切回一列（见右上「两列/一列」按钮）。
			// 两列只改变行的宽度与排列，行内元素大小与一列完全一致。
			float y = 0f;
			int col = 0;
			for (int i = 0; i < shown.Count; i++)
			{
				m_rows.Add(CreateRow(shown[i], i, y, col));
				col++;
				if (col >= m_columns)
				{
					col = 0;
					y += RowHeight + RowGap;
				}
			}
			if (col != 0) y += RowHeight + RowGap;

			if (needMeta.Count > 0) StartCoroutine(FetchPackMetaRoutine(needMeta));

			if (shown.Count == 0)
			{
				Text empty = WorkshopUi.Label(m_content, "Empty",
					m_tab == Tab.Mine ? WorkshopPlatform.Text("还没有上传过内容（点右上「＋上传」投稿）", "No uploads yet (use + Upload)")
					: m_tab == Tab.Downloaded ? WorkshopPlatform.Text("还没有下载过内容", "Nothing downloaded yet")
					: WorkshopPlatform.Text("没有内容", "No content"),
					22f, TextAnchor.MiddleCenter, WorkshopUi.TextDim);
				RectTransform er = empty.rectTransform;
				er.anchorMin = new Vector2(0f, 1f); er.anchorMax = new Vector2(1f, 1f); er.pivot = new Vector2(0.5f, 1f);
				er.offsetMin = new Vector2(0f, -120f); er.offsetMax = new Vector2(0f, 0f);
				m_rows.Add(empty.gameObject);
			}

			m_content.sizeDelta = new Vector2(0f, Mathf.Max(y, 1f));
			m_totalRows = Mathf.CeilToInt(shown.Count / (float)Mathf.Max(1, m_columns));
			m_scrollRow = 0;
			m_scrollCurrent = 0f;
			m_content.anchoredPosition = Vector2.zero;
			UpdateStatus();
		}

		private GameObject CreateRow(WorkshopPack p, int index, float y, int column)
		{
			Image bg = WorkshopUi.PanelImage(m_content, "Row", (index % 2 == 0) ? WorkshopUi.RowA : WorkshopUi.RowB, 16);
			RectTransform rt = bg.rectTransform;
			rt.anchorMin = new Vector2((float)column / m_columns, 1f);
			rt.anchorMax = new Vector2((float)(column + 1) / m_columns, 1f);
			rt.pivot = new Vector2(0.5f, 1f);
			float half = RowGap * 0.5f;
			rt.offsetMin = new Vector2(column == 0 ? 0f : half, -(y + RowHeight));
			rt.offsetMax = new Vector2(column == m_columns - 1 ? 0f : -half, -y);

			// 行内四行：名称 / 元信息 / 简介 / **作者行（头像+作者名）**。
			// 缩略图/头像/字号在"两列"和"一列"下**保持一致**（用户要求：两列不要变小），
			// 只是两列时文字列更窄，靠 Fit 自动缩放兜住。
			float textLeft = 230f;
			float textRight = 184f;
			float avatarSize = 40f;
			float thumbW = ThumbW;
			float thumbH = ThumbH;

			// 自己的投稿：名字用绿色（和作者名同色）区分，不再加「（我的）」后缀
			bool mine = IsMinePack(p);

			Image thumb = WorkshopUi.PanelImage(rt, "Thumb", new Color(1f, 1f, 1f, 0.08f), 14);
			AddImagePlaceholder(thumb, "无预览", 22);
			RectTransform trt = thumb.rectTransform;
			trt.anchorMin = new Vector2(0f, 0.5f);
			trt.anchorMax = new Vector2(0f, 0.5f);
			trt.pivot = new Vector2(0f, 0.5f);
			trt.anchoredPosition = new Vector2(14f, 0f);
			trt.sizeDelta = new Vector2(thumbW, thumbH);
			if (!string.IsNullOrEmpty(p.coverUrl)) StartCoroutine(LoadInto(p.coverUrl, thumb));

			string name = p.name;
			if (p.IsSave) name += WorkshopPlatform.Text("（存档）", " (save)");

			// 作者行：头像 + 作者名（单独占一行，不再和名字抢宽度）。
			// 远端没有头像就用自己的本机头像兜底。先建头像，让文字画在其上。
			Image authorAvatar = WorkshopUi.PanelImage(rt, "AuthAvatar", new Color(1f, 1f, 1f, 0.10f), 17);
			AddImagePlaceholder(authorAvatar, "无头像", 12);
			RectTransform aar = authorAvatar.rectTransform;
			aar.anchorMin = new Vector2(0f, 1f); aar.anchorMax = new Vector2(0f, 1f); aar.pivot = new Vector2(0f, 1f);
			aar.anchoredPosition = new Vector2(textLeft, -(AuthorRowTop));
			aar.sizeDelta = new Vector2(avatarSize, avatarSize);
			FillAvatar(p, authorAvatar);

			Color nameColor = mine ? MineTextColor : WorkshopUi.Text;
			Text nameText = WorkshopUi.Label(rt, "Name", name, 28f, TextAnchor.MiddleLeft, nameColor);
			WorkshopUi.AnchorTopInset(nameText.rectTransform, textLeft, textRight, 10f, 34f);
			WorkshopUi.Fit(nameText, 16, 28);   // 名字过长自动缩小，不溢出、不硬切

			// 作者名 + 开发者 ID 放同一行（ID 由作者密码派生，可用来识别作者、防冒名）
			string authorLine = string.IsNullOrEmpty(p.author) ? "" : (WorkshopPlatform.Text("作者 ", "by ") + p.author);
			if (!string.IsNullOrEmpty(p.devId))
			{
				authorLine += (authorLine.Length > 0 ? "  ·  " : "") + WorkshopPlatform.Text("ID ", "ID ") + p.devId;
			}
			Text author = WorkshopUi.Label(rt, "Author", authorLine, 22f, TextAnchor.MiddleLeft, MineTextColor);
			WorkshopUi.AnchorTopInset(author.rectTransform, textLeft + avatarSize + 8f, textRight, AuthorRowTop + 3f, 32f);
			WorkshopUi.Fit(author, 15, 22);

			string metaText = p.notIndexed
				? (WorkshopPlatform.Text("待入索引", "pending index") + "  ·  v" + p.version)
				: ("v" + p.version + "  ·  " + WorkshopCatalog.HumanSize(p.size) + "  ·  " + Flags(p));
			if (!string.IsNullOrEmpty(p.componentCode)) metaText += WorkshopPlatform.Text("  ·  组件码 ", "  ·  code ") + p.componentCode;
			Text meta = WorkshopUi.Label(rt, "Meta", metaText, 17f, TextAnchor.MiddleLeft, WorkshopUi.TextDim);
			WorkshopUi.AnchorTopInset(meta.rectTransform, textLeft, textRight, 46f, 22f);
			WorkshopUi.Fit(meta, 11, 17);

			Text summary = WorkshopUi.Label(rt, "Summary", string.IsNullOrEmpty(p.summary) ? "" : p.summary, 17f, TextAnchor.UpperLeft, new Color(0.6f, 0.66f, 0.74f, 1f));
			WorkshopUi.AnchorTopInset(summary.rectTransform, textLeft, textRight, 70f, 38f);   // 最多两行，超出截断

			bool installed = WorkshopLocalStore.IsInstalled(p.id);
			WorkshopRecordEntry rec = WorkshopLocalStore.GetInstalled(p.id);
			bool update = installed && rec != null && WorkshopCatalog.CompareVersion(p.version, rec.version) > 0;

			string label;
			Color color;
			bool stub = p.notIndexed || string.IsNullOrEmpty(p.sha256);
			if (stub) { label = WorkshopPlatform.Text("未进索引", "pending"); color = WorkshopUi.Neutral; }
			else if (p.IsSave) { SaveActionLabel(p, out label, out color); }
			else if (p.IsOther) { OtherActionLabel(p, out label, out color); }
			else if (m_pendingConfirm == p.id) { label = WorkshopPlatform.Text("确认安装", "Confirm"); color = WorkshopUi.Danger; }
			else if (update) { label = WorkshopPlatform.Text("更新", "Update"); color = WorkshopUi.Primary; }
			else if (installed) { label = WorkshopPlatform.Text("卸载", "Remove"); color = WorkshopUi.Danger; }
			else { label = WorkshopPlatform.Text("安装", "Install"); color = WorkshopUi.Success; }

			WorkshopPack captured = p;
			bool capturedInstalled = installed;
			bool capturedStub = stub;
			GameObject btn = WorkshopUi.Button(rt, "Action", label, color, delegate
			{
				if (capturedStub)
				{
					SetStatus(WorkshopPlatform.Text("该内容还没进索引（等 PR 合并 / 索引重建），暂时不能安装", "not in the index yet — cannot install until merged / rebuilt"));
					return;
				}
				OnActionClicked(captured, capturedInstalled);
			});
			RectTransform brt = (RectTransform)btn.transform;
			brt.anchorMin = new Vector2(1f, 0.5f);
			brt.anchorMax = new Vector2(1f, 0.5f);
			brt.pivot = new Vector2(1f, 0.5f);
			brt.anchoredPosition = new Vector2(-16f, 0f);
			brt.sizeDelta = new Vector2(160f, WorkshopUi.ButtonHeight);

			UButton rowBtn = bg.gameObject.AddComponent<UButton>();
			rowBtn.targetGraphic = bg;
			rowBtn.transition = Selectable.Transition.None;
			WorkshopPack detail = p;
			rowBtn.onClick.AddListener(delegate { ShowDetail(detail); });

			return bg.gameObject;
		}

		/// <summary>是不是"我"的投稿：本机记录里有，**或者**它的开发者 ID 与我自己的一致（换机/换会话也认得）。</summary>
		private static bool IsMinePack(WorkshopPack p)
		{
			if (p == null) return false;
			if (WorkshopLocalStore.IsMine(p.id)) return true;
			string myDevId = WorkshopProfile.DevId;
			return !string.IsNullOrEmpty(myDevId) && !string.IsNullOrEmpty(p.devId) && p.devId == myDevId;
		}

		/// <summary>给索引里还没记录过的包补上"第一次见到"的时间（新出现的包会拿到"现在"）。</summary>
		private static void StampSeenTimes(WorkshopIndex idx)
		{
			if (idx == null || idx.packs == null) return;
			long baseTicks = System.DateTime.UtcNow.Ticks;
			bool changed = false;
			for (int i = 0; i < idx.packs.Count; i++)
			{
				WorkshopPack q = idx.packs[i];
				if (q == null || string.IsNullOrEmpty(q.id)) continue;
				if (WorkshopSeenStore.Has(q.id, q.version)) continue;
				// 同一批新见到的用索引里的先后做次序（索引服务通常把新包追加在后面 → 越靠后算越新）
				WorkshopSeenStore.Set(q.id, q.version, baseTicks + i);
				changed = true;
			}
			if (changed) WorkshopSeenStore.Save();
		}

		/// <summary>
		/// 「从新到旧」排序。仓库索引里**没有上传时间**，所以用"本机第一次见到这个包"的时间：
		/// 新出现的包（别人刚上传 / 我刚投稿进索引）立刻排到最前，其余保持原有相对次序。
		/// </summary>
		private static void SortNewestFirst(List<WorkshopPack> packs)
		{
			if (packs == null) return;
			packs.Sort(delegate (WorkshopPack a, WorkshopPack b)
			{
				long ra = (a != null) ? WorkshopSeenStore.Get(a.id, a.version) : 0L;
				long rb = (b != null) ? WorkshopSeenStore.Get(b.id, b.version) : 0L;
				if (ra != rb) return rb.CompareTo(ra);   // 新的在前
				return WorkshopCatalog.CompareVersion(b != null ? b.version : null, a != null ? a.version : null);
			});
		}

		/// <summary>简介按钮上的预览文字（空 / 超长都好看）。</summary>
		private static string SummaryPreview(string text)
		{
			if (string.IsNullOrEmpty(text)) return WorkshopPlatform.Text("（未填写）点此编辑…", "(empty) tap to edit…");
			string one = text.Replace("\r", " ").Replace("\n", " ");
			if (one.Length > 56) one = one.Substring(0, 56) + "…";
			return one + "   " + text.Length + "/" + MaxSummaryChars;
		}

		/// <summary>
		/// 简介的**全屏编辑器**：一块大输入区 + 字数计数 + 确定/取消。
		/// 是"嵌套弹窗"（叠在上传/编辑弹窗之上），所以这里**不能** CloseAllModals —— 否则会把父弹窗一起关掉。
		/// </summary>
		private void ShowSummaryEditor(string initial, Action<string> onDone)
		{
			RectTransform panel = OpenModal(1700f, 1000f, WorkshopPlatform.Text("编辑简介", "Edit summary"));

			InputField box = WorkshopUi.Input(panel, "SumBox", WorkshopPlatform.Text("写一段介绍（最多 ", "Write a description (max ") + MaxSummaryChars + WorkshopPlatform.Text(" 字）", " chars)"), true);
			box.characterLimit = MaxSummaryChars;
			box.text = initial ?? "";
			RectTransform brt = (RectTransform)box.transform;
			brt.anchorMin = new Vector2(0f, 0f);
			brt.anchorMax = new Vector2(1f, 1f);
			brt.pivot = new Vector2(0.5f, 1f);
			brt.offsetMin = new Vector2(24f, 92f);    // 底部留出按钮
			brt.offsetMax = new Vector2(-24f, -86f);  // 顶部留出标题

			// 字数计数（到上限变红）
			Text counter = WorkshopUi.Label(panel, "SumCount", "", 18f, TextAnchor.MiddleRight, WorkshopUi.TextDim);
			RectTransform crt = counter.rectTransform;
			crt.anchorMin = new Vector2(1f, 0f); crt.anchorMax = new Vector2(1f, 0f); crt.pivot = new Vector2(1f, 0f);
			crt.anchoredPosition = new Vector2(-24f, 34f); crt.sizeDelta = new Vector2(260f, 40f);

			Action refresh = delegate
			{
				int n = box.text != null ? box.text.Length : 0;
				counter.text = n + " / " + MaxSummaryChars;
				counter.color = (n >= MaxSummaryChars) ? WorkshopUi.Danger : WorkshopUi.TextDim;
			};
			box.onValueChanged.AddListener(delegate (string v) { refresh(); });
			refresh();

			GameObject ok = WorkshopUi.Button(panel, "SumOk", WorkshopPlatform.Text("确定", "OK"), WorkshopUi.Primary, null);
			PlaceBottom(ok, 24f, 220f, 22f);
			Bind(ok, delegate
			{
				string txt = box != null ? (box.text ?? "") : "";
				CloseModal();   // 只关这一层（父弹窗留着）
				if (onDone != null) onDone(txt);
			});

			GameObject cancel = WorkshopUi.Button(panel, "SumCancel", WorkshopPlatform.Text("取消", "Cancel"), WorkshopUi.Neutral, null);
			PlaceBottom(cancel, 256f, 220f, 22f);
			Bind(cancel, CloseModal);
		}

		/// <summary>通用确认弹窗（危险操作前问一次）。</summary>
		private void ConfirmDialog(string title, string message, string okText, Color okColor, Action onOk)
		{
			CloseAllModals();
			RectTransform panel = OpenModal(780f, 400f, title);

			Text msg = WorkshopUi.Label(panel, "CMsg", message, 20f, TextAnchor.UpperLeft, WorkshopUi.Text);
			RectTransform mr = msg.rectTransform;
			mr.anchorMin = new Vector2(0f, 1f); mr.anchorMax = new Vector2(1f, 1f); mr.pivot = new Vector2(0.5f, 1f);
			mr.offsetMin = new Vector2(24f, -240f); mr.offsetMax = new Vector2(-24f, -84f);
			msg.horizontalOverflow = HorizontalWrapMode.Wrap;

			GameObject ok = WorkshopUi.Button(panel, "COk", okText, okColor, null);
			PlaceBottom(ok, 24f, 350f, 110f);
			Bind(ok, delegate { CloseAllModals(); if (onOk != null) onOk(); });

			GameObject cancel = WorkshopUi.Button(panel, "CCancel", WorkshopPlatform.Text("取消", "Cancel"), WorkshopUi.Neutral, null);
			PlaceBottom(cancel, 406f, 350f, 110f);
			Bind(cancel, CloseAllModals);
		}

		/// <summary>「本地删除」的确认弹窗。</summary>
		private void ConfirmLocalDelete(WorkshopPack p)
		{
			if (p == null) return;
			ConfirmDialog(
				WorkshopPlatform.Text("从本机删除？", "Remove from this device?"),
				WorkshopPlatform.Text("只清理本机的内容：已安装的插件包、下载的包体、暂存的存档。", "Only local data is removed: the installed addon, the downloaded pack file and the staged save.")
				+ "\n" + WorkshopPlatform.Text("不会影响服务器端，也不需要密码；游戏里已经导入的存档不会被删。", "The server is untouched and no password is needed; saves already imported into the game are kept."),
				WorkshopPlatform.Text("删除", "Remove"), WorkshopUi.Danger,
				delegate { LocalDelete(p); });
		}

		/// <summary>
		/// 本地删除：只清本机的东西 —— 插件包从插件系统卸载、删掉下载的 zip、删掉暂存的存档文件，
		/// 并清掉本机记录（于是它从「我的下载」里消失）。**不动服务器端、不需要密码**。
		/// 注意：游戏自己的存档（contraptions 目录里那份）不会被删。
		/// </summary>
		private void LocalDelete(WorkshopPack p)
		{
			if (m_busy || p == null) return;
			try
			{
				// 插件包：从插件系统卸载（这是"本地安装"的逆操作）。
				// 只有确实按插件包装过的才调 —— 存档件在插件系统里没有条目，硬调会抛 KeyNotFound。
				string installedType = null;
				WorkshopRecordEntry recLocal = WorkshopLocalStore.GetInstalled(p.id);
				if (recLocal != null) installedType = recLocal.contentType;
				bool installedAsAddon = p.IsAddon || string.Equals(installedType, "addon", System.StringComparison.OrdinalIgnoreCase);
				if (installedAsAddon)
				{
					try
					{
						WorkshopInstaller.UninstallAddon(p.id);
					}
					catch (System.Exception e) { Debug.LogWarning("[Workshop] 卸载插件包失败: " + e.Message); }
				}

				// 暂存的存档文件
				WorkshopStagedEntry st = WorkshopLocalStore.GetStaged(p.id);
				if (st != null && !string.IsNullOrEmpty(st.path))
				{
					try { if (System.IO.File.Exists(st.path)) System.IO.File.Delete(st.path); } catch { }
				}
				WorkshopLocalStore.RemoveStaged(p.id);

				// 下载下来的包体
				try
				{
					string zip = WorkshopDownloader.FinalPath(p);
					if (System.IO.File.Exists(zip)) System.IO.File.Delete(zip);
				}
				catch { }

				// 本机记录（于是它从「我的下载」里消失）
				WorkshopLocalStore.RemoveInstalled(p.id);

				SetStatus(WorkshopPlatform.Text("已从本机删除（服务器端未改动）：", "removed from this device (server untouched): ") + p.name);
				Rebuild();
			}
			catch (System.Exception e)
			{
				SetStatus(WorkshopPlatform.Text("本地删除失败: ", "local delete failed: ") + e.Message);
			}
		}

		private static string Flags(WorkshopPack p)
		{
			List<string> parts = new List<string>();
			if (p.IsSave)
			{
				string ver = (p.save != null && !string.IsNullOrEmpty(p.save.version)) ? p.save.version : WorkshopPlatform.Text("原版", "Original");
				string lvl = (p.save != null) ? p.save.level : "";
				parts.Add(WorkshopPlatform.Text("存档→", "save→") + ver + (string.IsNullOrEmpty(lvl) ? "" : (" / " + lvl)));
			}
			else
			{
				parts.Add(WorkshopPlatform.Text("插件包", "addon"));
			}
			if (p.requiresScript) parts.Add(WorkshopPlatform.Text("含脚本", "script"));
			parts.Add(p.affectsSimulation ? WorkshopPlatform.Text("影响模拟", "sim") : WorkshopPlatform.Text("不影响模拟", "no-sim"));
			return string.Join("  ·  ", parts.ToArray());
		}

		// ================= 安装 / 卸载 =================

		/// <summary>
		/// 存档包的动作按钮：未暂存 = 「下载」（下载后只暂存，不立刻应用）；已暂存 = 「导入」（可以随时重新导入）。
		/// </summary>
		private static void SaveActionLabel(WorkshopPack p, out string label, out Color color)
		{
			bool staged = WorkshopLocalStore.IsStaged(p.id);
			label = staged ? WorkshopPlatform.Text("导入", "Import") : WorkshopPlatform.Text("下载", "Download");
			color = WorkshopUi.Success;
		}

		/// <summary>
		/// 「其他 / 未识别类型」的动作按钮：没下载过 = 「下载」；已下载 = 「导入」
		/// （点了会弹出「作为插件包 / 作为存档」的选择 —— 别的版本上传的包没有类型标注）。
		/// </summary>
		private static void OtherActionLabel(WorkshopPack p, out string label, out Color color)
		{
			bool have = HasPackFile(p);
			label = have ? WorkshopPlatform.Text("导入", "Import") : WorkshopPlatform.Text("下载", "Download");
			color = have ? WorkshopUi.Primary : WorkshopUi.Success;
		}

		/// <summary>包体是否已在本地（Downloads/&lt;id&gt;-&lt;version&gt;.zip）。</summary>
		private static bool HasPackFile(WorkshopPack p)
		{
			try
			{
				return p != null && System.IO.File.Exists(WorkshopDownloader.FinalPath(p));
			}
			catch
			{
				return false;
			}
		}

		private static string TypeLabel(string contentType)
		{
			if (string.Equals(contentType, "save", System.StringComparison.OrdinalIgnoreCase)) return WorkshopPlatform.Text("存档", "save");
			if (string.Equals(contentType, "addon", System.StringComparison.OrdinalIgnoreCase)) return WorkshopPlatform.Text("插件包", "addon");
			return WorkshopPlatform.Text("其他", "other");
		}

		/// <summary>类型仍然未知：既没写 contentType，也没有存档信息。</summary>
		private static bool TypeUnknown(WorkshopPack p)
		{
			if (p == null) return false;
			if (!string.IsNullOrEmpty(p.contentType)) return false;
			return p.save == null || string.IsNullOrEmpty(p.save.level);
		}

		/// <summary>
		/// 用"扫描包体"的结论补齐类型 —— 别的版本 / 早期客户端上传的包连 pack.json 都没写 contentType，
		/// 只能靠看 zip 里有没有 save/ 或 package.json 来归类。
		/// </summary>
		private static void ApplyScannedType(WorkshopPack p)
		{
			if (p == null) return;
			WorkshopScanEntry e = WorkshopScanStore.Get(p.id, p.version);
			if (e == null || string.IsNullOrEmpty(e.contentType)) return;
			if (string.IsNullOrEmpty(p.contentType)) p.contentType = e.contentType;
			if (string.Equals(e.contentType, "save", System.StringComparison.OrdinalIgnoreCase)
				&& (p.save == null || string.IsNullOrEmpty(p.save.level)))
			{
				if (p.save == null) p.save = new WorkshopSaveInfo();
				p.save.level = e.level;
				if (string.IsNullOrEmpty(p.save.format)) p.save.format = "csv";
			}
		}

		private void OnActionClicked(WorkshopPack p, bool installed)
		{
			if (m_busy || p == null) return;

			// 存档：未暂存 → 下载并暂存；已暂存 → 导入（不要求在关卡里，写入的就是该关卡要读的存档）
			if (p.IsSave)
			{
				if (WorkshopLocalStore.IsStaged(p.id))
				{
					m_busy = true;
					WorkshopInstaller.ImportStaged(p.id, delegate (bool ok, string msg)
					{
						m_busy = false;
						// 导入的是别人的存档：清掉"快捷继承"里可能从它学到的数值
						// （例如被缩放到 0.1 的框），否则之后放置的同类部件会全部继承它。
						
						SetStatus((ok ? "" : WorkshopPlatform.Text("失败: ", "failed: ")) + msg);
						Rebuild();   // 立即刷新列表/按钮状态
					});
					return;
				}
				m_pendingConfirm = null;
				StartInstall(p);   // 下载 → 暂存
				return;
			}

			// 其他 / 未识别类型：先下载；下载完让玩家选「作为插件包 / 作为存档」导入
			if (p.IsOther)
			{
				string zip = WorkshopDownloader.FinalPath(p);
				if (System.IO.File.Exists(zip))
				{
					OpenDownloadedPack(p, zip);
					return;
				}
				StartDownload(p, delegate (string path)
				{
					if (this == null || !gameObject.activeInHierarchy || string.IsNullOrEmpty(path)) return;
					OpenDownloadedPack(p, path);
				});
				return;
			}

			if (installed)
			{
				WorkshopInstaller.Uninstall(p, delegate (bool ok, string msg)
				{
					SetStatus((ok ? "" : WorkshopPlatform.Text("失败: ", "failed: ")) + msg);
					Rebuild();
				});
				return;
			}

			if (p.requiresScript && m_pendingConfirm != p.id)
			{
				m_pendingConfirm = p.id;
				SetStatus(WorkshopPlatform.Text("该包含脚本（无沙箱执行）——再点一次确认安装", "Script pack (no sandbox) — click again to confirm"));
				Rebuild();
				return;
			}

			m_pendingConfirm = null;
			StartInstall(p);
		}

		private void OpenDownloadedPack(WorkshopPack pack, string path)
		{
			if (SimCatalog && WorkshopTypeScan.ScanAndStore(pack.id, pack.version, path).contentType == "addon")
				DoInstallAsAddon(pack, path);
			else
				ShowImportChoice(pack, path);
		}

		private void StartInstall(WorkshopPack p)
		{
			m_busy = true;
			SetStatus(WorkshopPlatform.Text("正在下载 ", "Downloading ") + p.name + " …");
			WorkshopService.Ensure().StartCoroutine(InstallRoutine(p));
		}

		private IEnumerator InstallRoutine(WorkshopPack p)
		{
			string zipPath = null;
			string error = null;
			yield return WorkshopDownloader.Download(p, delegate (string path) { zipPath = path; }, delegate (string err) { error = err; });

			if (string.IsNullOrEmpty(zipPath))
			{
				m_busy = false;
				SetStatus(WorkshopPlatform.Text("下载失败: ", "download failed: ") + (error ?? "?"));
				yield break;
			}

			// 下载完顺手扫一遍包体：判定它是存档还是插件包（别的版本上传的包没有类型标注）
			WorkshopTypeScan.ScanAndStore(p.id, p.version, zipPath);

			bool ok = false;
			string message = null;
			WorkshopInstaller.Install(p, zipPath, delegate (bool o, string m) { ok = o; message = m; });
			m_busy = false;
			SetStatus((ok ? "" : WorkshopPlatform.Text("失败: ", "failed: ")) + message);
			if (ok && !p.IsSave && SimCatalog && gameObject.activeInHierarchy)
			{
				Bpsim.Mods.ModManagerUI.ShowInstalledFromWorkshop(message);
				yield break;
			}
			Rebuild();
		}

		/// <summary>只下载（不安装）：给「其他 / 未识别类型」的包用，下完再让玩家选导入方式。</summary>
		private void StartDownload(WorkshopPack p, System.Action<string> onDone)
		{
			m_busy = true;
			SetStatus(WorkshopPlatform.Text("正在下载 ", "Downloading ") + p.name + " …");
			WorkshopService.Ensure().StartCoroutine(DownloadRoutine(p, onDone));
		}

		private IEnumerator DownloadRoutine(WorkshopPack p, System.Action<string> onDone)
		{
			string zipPath = null;
			string error = null;
			yield return WorkshopDownloader.Download(p, delegate (string path) { zipPath = path; }, delegate (string err) { error = err; });
			m_busy = false;

			if (string.IsNullOrEmpty(zipPath))
			{
				SetStatus(WorkshopPlatform.Text("下载失败: ", "download failed: ") + (error ?? "?"));
				yield break;
			}

			// 下载完顺手扫描包体：判出它是存档还是插件包，并记到本机（列表据此自动分类）
			WorkshopTypeScan.Result sr = WorkshopTypeScan.ScanAndStore(p.id, p.version, zipPath);
			WorkshopLocalStore.SetInstalled(p.id, p.version, p.sha256, zipPath, string.IsNullOrEmpty(sr.contentType) ? "other" : sr.contentType);
			SetStatus(WorkshopPlatform.Text("已下载：", "Downloaded: ") + p.name
				+ (string.IsNullOrEmpty(sr.contentType) ? "" : ("  ·  " + TypeLabel(sr.contentType))));
			Rebuild();

			if (onDone != null) onDone(zipPath);
		}

		/// <summary>
		/// 「以什么方式导入？」—— 给没有类型标注的包用（别的版本上传的）。
		/// 自动扫描的结论会显示出来，玩家也可以强制选另一种。
		/// </summary>
		private void ShowImportChoice(WorkshopPack p, string zipPath)
		{
			if (p == null) return;
			CloseAllModals();
			RectTransform panel = OpenModal(860f, 470f, WorkshopPlatform.Text("选择导入方式", "Choose import mode"));

			WorkshopScanEntry sc = WorkshopScanStore.Get(p.id, p.version);
			string detected = (sc != null && !string.IsNullOrEmpty(sc.contentType)) ? TypeLabel(sc.contentType) : WorkshopPlatform.Text("未识别", "unrecognised");
			string reason = (sc != null && !string.IsNullOrEmpty(sc.reason)) ? ("（" + sc.reason + "）") : "";
			Text hint = WorkshopUi.Label(panel, "IHint",
				WorkshopPlatform.Text("这个包没有标注类型（可能是别的版本上传的）。", "This pack has no declared type (maybe uploaded from another version).")
				+ "\n" + WorkshopPlatform.Text("自动扫描结果：", "Auto scan: ") + detected + reason
				+ "\n" + WorkshopPlatform.Text("可以按扫描结果导入，也可以强制按另一种方式导入。", "Import by the scan result, or force the other way."),
				19f, TextAnchor.UpperLeft, WorkshopUi.TextDim);
			RectTransform hr = hint.rectTransform;
			hr.anchorMin = new Vector2(0f, 1f); hr.anchorMax = new Vector2(1f, 1f); hr.pivot = new Vector2(0.5f, 1f);
			hr.offsetMin = new Vector2(24f, -216f); hr.offsetMax = new Vector2(-24f, -84f);
			hint.horizontalOverflow = HorizontalWrapMode.Wrap;
			hint.verticalOverflow = VerticalWrapMode.Truncate;

			GameObject asAddon = WorkshopUi.Button(panel, "IAddon", WorkshopPlatform.Text("作为插件包导入", "Import as addon"), WorkshopUi.Primary, null);
			PlaceBottom(asAddon, 24f, 360f, 110f);
			Bind(asAddon, delegate { CloseAllModals(); DoInstallAsAddon(p, zipPath); });

			GameObject asSave = WorkshopUi.Button(panel, "ISave", WorkshopPlatform.Text("作为存档导入（当前关卡）", "Import as save (current level)"), WorkshopUi.Success, null);
			PlaceBottom(asSave, 404f, 360f, 110f);
			Bind(asSave, delegate { CloseAllModals(); DoInstallAsSave(p, zipPath); });

			GameObject cancel = WorkshopUi.Button(panel, "ICancel", WorkshopPlatform.Text("取消", "Cancel"), WorkshopUi.Neutral, null);
			PlaceBottom(cancel, 676f, 160f, 24f);
			Bind(cancel, CloseAllModals);
		}

		/// <summary>弹窗底部按钮：左下角为原点 + 像素位置。</summary>
		private static void PlaceBottom(GameObject go, float left, float width, float bottom)
		{
			RectTransform rt = (RectTransform)go.transform;
			rt.anchorMin = new Vector2(0f, 0f);
			rt.anchorMax = new Vector2(0f, 0f);
			rt.pivot = new Vector2(0f, 0f);
			rt.anchoredPosition = new Vector2(left, bottom);
			rt.sizeDelta = new Vector2(width, WorkshopUi.ButtonHeight);
		}

		private void DoInstallAsAddon(WorkshopPack p, string zipPath)
		{
			if (m_busy) return;
			m_busy = true;
			SetStatus(WorkshopPlatform.Text("正在作为插件包导入 ", "Importing as addon ") + p.name + " …");
			WorkshopInstaller.InstallAsAddon(p, zipPath, delegate (bool ok, string msg)
			{
				m_busy = false;
				SetStatus((ok ? "" : WorkshopPlatform.Text("失败: ", "failed: ")) + msg);
				if (ok && SimCatalog && gameObject.activeInHierarchy)
				{
					Bpsim.Mods.ModManagerUI.ShowInstalledFromWorkshop(msg);
					return;
				}
				Rebuild();
			});
		}

		private void DoInstallAsSave(WorkshopPack p, string zipPath)
		{
			if (m_busy) return;
			m_busy = true;
			SetStatus(WorkshopPlatform.Text("正在作为存档导入 ", "Importing as save ") + p.name + " …");
			WorkshopInstaller.InstallAsSave(p, zipPath, delegate (bool ok, string msg)
			{
				m_busy = false;
				
				SetStatus((ok ? "" : WorkshopPlatform.Text("失败: ", "failed: ")) + msg);
				Rebuild();
			});
		}

		// ================= 存档导入 / 导出（本机文件，不经服务器） =================
		// 入口在**应用界面顶栏**（和「新创 - 创意工坊」标题同一行、水平居中）：
		// 见 EnsureTopButtons / SyncTopButtons。

		/// <summary>
		/// 两个按钮挂到应用界面顶栏（ActionBar）：与标题同一 Y 轴、水平居中。
		/// 顶栏是 Main 的兄弟且后绘制，所以不能把按钮放在页面里（会被顶栏底色压住）。
		/// </summary>
		internal void RescanDownloadedTypes()
		{
			int n = 0;
			WorkshopIndex idx = WorkshopService.Ensure().Index;
			if (idx != null && idx.packs != null)
			{
				for (int i = 0; i < idx.packs.Count; i++)
				{
					WorkshopPack p = idx.packs[i];
					if (p == null) continue;
					string zip = WorkshopDownloader.FinalPath(p);
					if (!System.IO.File.Exists(zip)) continue;
					if (!string.IsNullOrEmpty(WorkshopTypeScan.ScanAndStore(p.id, p.version, zip).contentType)) n++;
				}
			}
			SetStatus(WorkshopPlatform.Text("已重新扫描 ", "Rescanned ") + n + WorkshopPlatform.Text(" 个已下载的包", " downloaded packs"));
			Rebuild();
		}

		// ================= 详情 =================

		private void ShowDetail(WorkshopPack p)
		{
			CloseAllModals();
			RectTransform panel = OpenModal(1160f, 740f, p.name);

			Image cover = WorkshopUi.PanelImage(panel, "Cover", new Color(1f, 1f, 1f, 0.08f), 14);
			AddImagePlaceholder(cover, "无预览", 22);
			RectTransform crt = cover.rectTransform;
			crt.anchorMin = new Vector2(0f, 1f); crt.anchorMax = new Vector2(0f, 1f); crt.pivot = new Vector2(0f, 1f);
			crt.anchoredPosition = new Vector2(24f, -88f); crt.sizeDelta = new Vector2(500f, 280f);
			if (!string.IsNullOrEmpty(p.coverUrl)) StartCoroutine(LoadInto(p.coverUrl, cover));

			// 点封面 → 全屏自由观看（拖动平移 / 滚轮·双指缩放 / Esc 关闭）
			UButton coverBtn = cover.gameObject.AddComponent<UButton>();
			coverBtn.targetGraphic = cover;
			coverBtn.transition = Selectable.Transition.None;
			string coverUrlForView = p.coverUrl;
			string coverTitleForView = p.name;
			coverBtn.onClick.AddListener(delegate
			{
				Texture2D coverTex = null;
				if (!string.IsNullOrEmpty(coverUrlForView)) m_texCache.TryGetValue(coverUrlForView, out coverTex);
				if (coverTex == null)
				{
					SetStatus(WorkshopPlatform.Text("封面还没加载好，稍等一下再点", "cover not loaded yet — try again in a moment"));
					return;
				}
				WorkshopImageViewer.Show(coverTex, coverTitleForView, transform);
			});

			// 右列：名称 / 作者 / 元信息，全部按像素内缩并自适应字号（过长自动缩小，不溢出到按钮或面板外）。
			// 右侧给头像留出 120 宽（放大后的头像）+ 间距，文字不再压到头像上。
			float tx = 552f;
			float tw = 1160f - tx - 24f - 120f - 16f;

			Text name = WorkshopUi.Label(panel, "DName", p.name, 28f, TextAnchor.UpperLeft, WorkshopUi.Text);
			RectTransform nrt = name.rectTransform;
			nrt.anchorMin = new Vector2(0f, 1f); nrt.anchorMax = new Vector2(0f, 1f); nrt.pivot = new Vector2(0f, 1f);
			nrt.anchoredPosition = new Vector2(tx, -88f); nrt.sizeDelta = new Vector2(tw, 36f);
			WorkshopUi.Fit(name, 16, 28);

			// 作者名 + 开发者 ID 同一行
			string detailAuthorLine = string.IsNullOrEmpty(p.author) ? "" : (WorkshopPlatform.Text("作者 ", "by ") + p.author);
			if (!string.IsNullOrEmpty(p.devId))
			{
				detailAuthorLine += (detailAuthorLine.Length > 0 ? "  ·  " : "") + WorkshopPlatform.Text("ID ", "ID ") + p.devId;
			}
			Text author = WorkshopUi.Label(panel, "DAuthor", detailAuthorLine, 19f, TextAnchor.UpperLeft, new Color(0.6f, 0.9f, 0.72f, 1f));
			RectTransform art = author.rectTransform;
			art.anchorMin = new Vector2(0f, 1f); art.anchorMax = new Vector2(0f, 1f); art.pivot = new Vector2(0f, 1f);
			art.anchoredPosition = new Vector2(tx, -128f); art.sizeDelta = new Vector2(tw, 26f);
			WorkshopUi.Fit(author, 12, 19);

			// 开发者头像（放大到 120）：本包没带图就按 devId 复用同作者的头像；自己的投稿再退回本机头像。
			Image avatar = WorkshopUi.PanelImage(panel, "DAvatar", new Color(1f, 1f, 1f, 0.08f), 16);
			AddImagePlaceholder(avatar, "无头像", 20);
			RectTransform avr = avatar.rectTransform;
			avr.anchorMin = new Vector2(1f, 1f); avr.anchorMax = new Vector2(1f, 1f); avr.pivot = new Vector2(1f, 1f);
			avr.anchoredPosition = new Vector2(-24f, -88f); avr.sizeDelta = new Vector2(120f, 120f);
			FillAvatar(p, avatar);

			string detailMeta = "v" + p.version + "  ·  " + WorkshopCatalog.HumanSize(p.size) + "  ·  " + Flags(p);
			if (!string.IsNullOrEmpty(p.componentCode)) detailMeta += WorkshopPlatform.Text("  ·  组件码 ", "  ·  code ") + p.componentCode;
			Text meta = WorkshopUi.Label(panel, "DMeta", detailMeta, 17f, TextAnchor.UpperLeft, WorkshopUi.TextDim);
			RectTransform mrt = meta.rectTransform;
			mrt.anchorMin = new Vector2(0f, 1f); mrt.anchorMax = new Vector2(0f, 1f); mrt.pivot = new Vector2(0f, 1f);
			mrt.anchoredPosition = new Vector2(tx, -158f); mrt.sizeDelta = new Vector2(tw, 60f);   // 最多三行
			meta.horizontalOverflow = HorizontalWrapMode.Wrap;

			// 简介：放进可滚动块（长简介以前被固定方框截断；现在滚轮/拖动可以看完整）
			RectTransform srt = WorkshopUi.ScrollText(panel, "DSum", string.IsNullOrEmpty(p.summary) ? "" : p.summary,
				19f, new Color(0.72f, 0.78f, 0.86f, 1f), 1160f - 48f, 44f);
			srt.anchorMin = new Vector2(0f, 1f); srt.anchorMax = new Vector2(1f, 1f); srt.pivot = new Vector2(0.5f, 1f);
			srt.offsetMin = new Vector2(24f, -560f); srt.offsetMax = new Vector2(-24f, -392f);

			bool installed = WorkshopLocalStore.IsInstalled(p.id);
			WorkshopRecordEntry rec = WorkshopLocalStore.GetInstalled(p.id);
			bool update = installed && rec != null && WorkshopCatalog.CompareVersion(p.version, rec.version) > 0;

			WorkshopPack captured = p;
			bool capturedInstalled = installed;
			bool detailStub = p.notIndexed || string.IsNullOrEmpty(p.sha256);
			string actionLabel;
			Color actionColor;
			if (detailStub)
			{
				actionLabel = WorkshopPlatform.Text("未进索引", "pending");
				actionColor = WorkshopUi.Neutral;
			}
			else if (p.IsSave)
			{
				// 存档：下载=暂存；已暂存=导入（须在关卡里）
				SaveActionLabel(p, out actionLabel, out actionColor);
			}
			else if (p.IsOther)
			{
				// 其他 / 未识别类型：下载 → 再选用「插件包 / 存档」导入
				OtherActionLabel(p, out actionLabel, out actionColor);
			}
			else
			{
				actionLabel = update ? WorkshopPlatform.Text("更新", "Update") : (installed ? WorkshopPlatform.Text("卸载", "Remove") : WorkshopPlatform.Text("安装", "Install"));
				actionColor = update ? WorkshopUi.Primary : (installed ? WorkshopUi.Danger : WorkshopUi.Success);
			}

			GameObject act = WorkshopUi.Button(panel, "DAct", actionLabel, actionColor, delegate
			{
				CloseModal();
				if (detailStub)
				{
					SetStatus(WorkshopPlatform.Text("该内容还没进索引（等 PR 合并 / 索引重建），暂时不能安装", "not in the index yet — cannot install until merged / rebuilt"));
					return;
				}
				OnActionClicked(captured, capturedInstalled);
			});
			RectTransform ar = (RectTransform)act.transform;
			ar.anchorMin = new Vector2(0f, 0f); ar.anchorMax = new Vector2(0f, 0f); ar.pivot = new Vector2(0f, 0f);
			ar.anchoredPosition = new Vector2(24f, 22f); ar.sizeDelta = new Vector2(200f, WorkshopUi.ButtonHeight);

			GameObject del = WorkshopUi.Button(panel, "DDel", WorkshopPlatform.Text("删除", "Delete"), WorkshopUi.Neutral, delegate { CloseModal(); ShowDelete(captured); });
			del.SetActive(!p.FromBpssCatalog && !p.FromSimGitHub);
			RectTransform dr = (RectTransform)del.transform;
			dr.anchorMin = new Vector2(0f, 0f); dr.anchorMax = new Vector2(0f, 0f); dr.pivot = new Vector2(0f, 0f);
			dr.anchoredPosition = new Vector2(240f, 22f); dr.sizeDelta = new Vector2(200f, WorkshopUi.ButtonHeight);

			// 已下载的可以「本地删除」：只清本机（插件包卸载 / 下载的 zip / 暂存的存档），不动服务器、不要密码
			bool localDelShown = installed;
			if (localDelShown)
			{
				GameObject delLocal = WorkshopUi.Button(panel, "DLocal", WorkshopPlatform.Text("本地删除", "Remove local"), WorkshopUi.Danger, delegate { CloseModal(); ConfirmLocalDelete(captured); });
				RectTransform dlr = (RectTransform)delLocal.transform;
				dlr.anchorMin = new Vector2(0f, 0f); dlr.anchorMax = new Vector2(0f, 0f); dlr.pivot = new Vector2(0f, 0f);
				dlr.anchoredPosition = new Vector2(456f, 22f); dlr.sizeDelta = new Vector2(200f, WorkshopUi.ButtonHeight);
			}

			// 只有自己的投稿才给「编辑信息」（改名/改简介/换封面）—— 只改 pack.json，包体不动
			if (!p.FromBpssCatalog && !p.FromSimGitHub && IsMinePack(p))
			{
				GameObject edit = WorkshopUi.Button(panel, "DEdit", WorkshopPlatform.Text("编辑信息", "Edit info"), WorkshopUi.Primary, delegate { CloseModal(); ShowEdit(captured); });
				RectTransform er2 = (RectTransform)edit.transform;
				er2.anchorMin = new Vector2(0f, 0f); er2.anchorMax = new Vector2(0f, 0f); er2.pivot = new Vector2(0f, 0f);
				er2.anchoredPosition = new Vector2(localDelShown ? 672f : 456f, 22f); er2.sizeDelta = new Vector2(200f, WorkshopUi.ButtonHeight);
			}

			GameObject close = WorkshopUi.Button(panel, "DClose", WorkshopPlatform.Text("关闭", "Close"), WorkshopUi.Neutral, CloseModal);
			RectTransform clr = (RectTransform)close.transform;
			clr.anchorMin = new Vector2(1f, 0f); clr.anchorMax = new Vector2(1f, 0f); clr.pivot = new Vector2(1f, 0f);
			clr.anchoredPosition = new Vector2(-24f, 22f); clr.sizeDelta = new Vector2(200f, WorkshopUi.ButtonHeight);
		}

		// ================= 编辑我的投稿 =================

		/// <summary>改名称 / 简介 / 开发者名 / 封面（只改 cache 里的 pack.json 与封面文件，包体不动）。</summary>
		private void ShowEdit(WorkshopPack p)
		{
			CloseAllModals();
			if (p == null) return;
			RectTransform panel = OpenModal(1000f, 852f, WorkshopPlatform.Text("编辑投稿信息", "Edit submission info"));

			float x = 24f;
			float top = 92f;
			float rowH = WorkshopUi.ButtonHeight;
			float gap = 16f;
			byte[] newCover = null;

			Text l1 = WorkshopUi.Label(panel, "E1", WorkshopPlatform.Text("名称", "Name"), 20f, TextAnchor.MiddleLeft, WorkshopUi.TextDim);
			PlaceLabel(l1, x, top, rowH);
			InputField nameInput = WorkshopUi.Input(panel, "EName", WorkshopPlatform.Text("名称", "Name"), false);
			nameInput.text = p.name ?? "";
			PlaceField(nameInput, x + 210f, 1f, x, top, rowH);
			top += rowH + gap;

			Text l2 = WorkshopUi.Label(panel, "E2", WorkshopPlatform.Text("简介", "Summary"), 20f, TextAnchor.MiddleLeft, WorkshopUi.TextDim);
			PlaceLabel(l2, x, top, rowH);
			// 简介 = 按钮 → 全屏编辑（上百字用一条单行输入框写不下）
			string[] editSummary = new string[] { p.summary ?? "" };
			GameObject editSummaryBtn = WorkshopUi.Button(panel, "ESummaryBtn", SummaryPreview(editSummary[0]), WorkshopUi.Neutral, null);
			PlaceField(editSummaryBtn, x + 210f, 1f, x, top, rowH);
			Bind(editSummaryBtn, delegate
			{
				ShowSummaryEditor(editSummary[0], delegate (string txt)
				{
					editSummary[0] = txt;
					WorkshopUi.SetButtonText(editSummaryBtn, SummaryPreview(txt));
				});
			});
			top += rowH + gap;

			Text l3 = WorkshopUi.Label(panel, "E3", WorkshopPlatform.Text("开发者名", "Developer"), 20f, TextAnchor.MiddleLeft, WorkshopUi.TextDim);
			PlaceLabel(l3, x, top, rowH);
			InputField authorInput = WorkshopUi.Input(panel, "EAuthor", WorkshopPlatform.Text("你的名字", "your name"), false);
			authorInput.text = p.author ?? "";
			PlaceField(authorInput, x + 210f, 0.6f, x, top, rowH);
			Text idHint = WorkshopUi.Label(panel, "EId", WorkshopPlatform.Text("ID：", "ID: ") + (p.devId ?? "-"), 18f, TextAnchor.MiddleLeft, new Color(0.7f, 0.95f, 1f, 1f));
			RectTransform ihr = idHint.rectTransform;
			ihr.anchorMin = new Vector2(0.62f, 1f); ihr.anchorMax = new Vector2(1f, 1f); ihr.pivot = new Vector2(0.5f, 1f);
			ihr.offsetMin = new Vector2(0f, -(top + rowH)); ihr.offsetMax = new Vector2(-x, -top);
			WorkshopUi.Fit(idHint, 12, 18);
			top += rowH + gap;

			Text l4 = WorkshopUi.Label(panel, "E4", WorkshopPlatform.Text("类型", "Type"), 20f, TextAnchor.MiddleLeft, WorkshopUi.TextDim);
			PlaceLabel(l4, x, top, rowH);
			string editType = p.IsSave ? "save" : (p.IsAddon ? "addon" : "other");
			GameObject typeAddonBtn = WorkshopUi.Button(panel, "ETypeAddon", WorkshopPlatform.Text("插件包", "Addon"), editType == "addon" ? WorkshopUi.Primary : WorkshopUi.Neutral, null);
			PlaceAt(typeAddonBtn, 0.195f, 0.310f, top, rowH);
			GameObject typeOtherBtn = WorkshopUi.Button(panel, "ETypeOther", WorkshopPlatform.Text("其他", "Other"), editType == "other" ? WorkshopUi.Primary : WorkshopUi.Neutral, null);
			PlaceAt(typeOtherBtn, 0.320f, 0.435f, top, rowH);
			GameObject typeSaveBtn = WorkshopUi.Button(panel, "ETypeSave", WorkshopPlatform.Text("存档", "Save"), editType == "save" ? WorkshopUi.Primary : WorkshopUi.Neutral, null);
			PlaceAt(typeSaveBtn, 0.445f, 0.560f, top, rowH);
			// 存档需要包内已有存档信息（关卡/版本），没有就不让选，避免改成装不了的包
			bool allowSaveType = p.IsSave || p.save != null;
			if (!allowSaveType)
			{
				SetButtonColor(typeSaveBtn, WorkshopUi.Neutral);
				WorkshopUi.SetButtonText(typeSaveBtn, WorkshopPlatform.Text("存档(无信息)", "Save (n/a)"));
			}
			Text typeHint = WorkshopUi.Label(panel, "ETypeHint",
				allowSaveType
					? WorkshopPlatform.Text("类型只影响列表归类与安装方式", "Type affects listing and how it installs")
					: WorkshopPlatform.Text("该包没有存档信息，只能标为插件包/其他", "No save info in this pack; addon/other only"),
				16f, TextAnchor.MiddleLeft, WorkshopUi.TextDim);
			RectTransform thr = typeHint.rectTransform;
			thr.anchorMin = new Vector2(0.575f, 1f); thr.anchorMax = new Vector2(1f, 1f); thr.pivot = new Vector2(0.5f, 1f);
			thr.offsetMin = new Vector2(0f, -(top + rowH)); thr.offsetMax = new Vector2(-x, -top);
			WorkshopUi.Fit(typeHint, 11, 16);
			top += rowH + gap;

			// ---- 适配版本（可多选：原版 / 星海 / RC / 塔菲；全不选 = 未标注）----
			List<string> editBpVersions = WorkshopBpVersion.Split(p.bpVersion);
			Text lbp = WorkshopUi.Label(panel, "E7", WorkshopPlatform.Text("适配版本", "BP version"), 20f, TextAnchor.MiddleLeft, WorkshopUi.TextDim);
			PlaceLabel(lbp, x, top, rowH);
			GameObject[] editBpBtns = new GameObject[WorkshopBpVersion.All.Length];
			for (int i = 0; i < WorkshopBpVersion.All.Length; i++)
			{
				editBpBtns[i] = WorkshopUi.Button(panel, "EBP" + i, WorkshopBpVersion.Label(WorkshopBpVersion.All[i]), WorkshopUi.Neutral, null);
				float x0 = 0.19f + i * 0.105f;
				PlaceAt(editBpBtns[i], x0, x0 + 0.098f, top, rowH);
			}
			for (int i = 0; i < editBpBtns.Length; i++)
			{
				int bpIndex = i;
				Bind(editBpBtns[i], delegate
				{
					string code = WorkshopBpVersion.All[bpIndex];
					if (editBpVersions.Contains(code)) editBpVersions.Remove(code);
					else editBpVersions.Add(code);
					RepaintBpButtons(editBpBtns, editBpVersions);
				});
			}
			RepaintBpButtons(editBpBtns, editBpVersions);
			top += rowH + gap;

			// ---- 密码验证（与删除同一套：快捷密码命中就免输入）----
			string editShortcut = WorkshopProfile.ShortcutPassword;
			bool editNeedPwd = WorkshopDeleteAuth.IsProtected(p)
				&& !(!string.IsNullOrEmpty(editShortcut) && WorkshopDeleteAuth.Verify(editShortcut, p.delete));
			InputField editPwd = null;
			if (editNeedPwd)
			{
				Text lp = WorkshopUi.Label(panel, "E6", WorkshopPlatform.Text("删除密码", "Delete key"), 20f, TextAnchor.MiddleLeft, WorkshopUi.TextDim);
				PlaceLabel(lp, x, top, rowH);
				editPwd = WorkshopUi.Input(panel, "EPwd", WorkshopPlatform.Text("改信息需要上传时设置的密码", "needs the password set at upload"), false);
				PlaceField(editPwd, x + 210f, 0.55f, x, top, rowH);
				Text pwdNote = WorkshopUi.Label(panel, "EPwdNote", WorkshopPlatform.Text("（用「快捷密码」验证可免输入）", "(skip by setting Saved key)"), 16f, TextAnchor.MiddleLeft, WorkshopUi.TextDim);
				RectTransform pnr = pwdNote.rectTransform;
				pnr.anchorMin = new Vector2(0.57f, 1f); pnr.anchorMax = new Vector2(1f, 1f); pnr.pivot = new Vector2(0.5f, 1f);
				pnr.offsetMin = new Vector2(0f, -(top + rowH)); pnr.offsetMax = new Vector2(-x, -top);
				WorkshopUi.Fit(pwdNote, 11, 16);
				top += rowH + gap;
			}
			InputField capturedPwd = editPwd;
			bool needPwd = editNeedPwd;

			Text l5 = WorkshopUi.Label(panel, "E5", WorkshopPlatform.Text("封面", "Cover"), 20f, TextAnchor.MiddleLeft, WorkshopUi.TextDim);
			PlaceLabel(l5, x, top, rowH);
			GameObject coverShot = WorkshopUi.Button(panel, "ECoverShot", WorkshopPlatform.Text("截图", "Screenshot"), WorkshopUi.Neutral, null);
			PlaceAt(coverShot, 0.195f, 0.300f, top, rowH);
			GameObject coverFile = WorkshopUi.Button(panel, "ECoverFile", WorkshopPlatform.Text("浏览文件…", "Browse…"), WorkshopUi.Neutral, null);
			PlaceAt(coverFile, 0.310f, 0.425f, top, rowH);
			GameObject coverPath = WorkshopUi.Button(panel, "ECoverPath", WorkshopPlatform.Text("粘贴路径…", "Paste path…"), WorkshopUi.Neutral, null);
			PlaceAt(coverPath, 0.435f, 0.550f, top, rowH);
			GameObject coverKeep = WorkshopUi.Button(panel, "ECoverKeep", WorkshopPlatform.Text("不改封面", "Keep cover"), WorkshopUi.Success, null);
			PlaceAt(coverKeep, 0.560f, 0.675f, top, rowH);
			Text coverInfo = WorkshopUi.Label(panel, "ECoverInfo", WorkshopPlatform.Text("保持原封面", "keep current"), 16f, TextAnchor.MiddleLeft, WorkshopUi.TextDim);
			RectTransform cir = coverInfo.rectTransform;
			cir.anchorMin = new Vector2(0.75f, 1f); cir.anchorMax = new Vector2(1f, 1f); cir.pivot = new Vector2(0.5f, 1f);
			cir.offsetMin = new Vector2(0f, -(top + rowH)); cir.offsetMax = new Vector2(-x, -top);
			WorkshopUi.Fit(coverInfo, 11, 16);
			Image coverPreview = WorkshopUi.PanelImage(panel, "ECoverPreview", new Color(1f, 1f, 1f, 0.08f), 8);
			RectTransform cpr = coverPreview.rectTransform;
			cpr.anchorMin = new Vector2(0.687f, 1f); cpr.anchorMax = new Vector2(0.687f, 1f); cpr.pivot = new Vector2(0f, 1f);
			cpr.anchoredPosition = new Vector2(0f, -top); cpr.sizeDelta = new Vector2(96f, rowH);
			top += rowH + gap;

			Text note = WorkshopUi.Label(panel, "ENote",
				WorkshopPlatform.Text("只改这个包的名称/简介/开发者名/封面；包体、删除密码、开发者 ID 都不变。保存后由索引服务重建索引，列表里就会显示新信息。",
					"Only the name/summary/developer/cover change. Content, delete password and developer ID stay the same. The index service rebuilds shortly after saving."),
				17f, TextAnchor.UpperLeft, WorkshopUi.TextDim);
			RectTransform nr = note.rectTransform;
			nr.anchorMin = new Vector2(0f, 1f); nr.anchorMax = new Vector2(1f, 1f); nr.pivot = new Vector2(0.5f, 1f);
			nr.offsetMin = new Vector2(x, -(top + 46f)); nr.offsetMax = new Vector2(-x, -top);

			Text msg = WorkshopUi.Label(panel, "EMsg", "", 18f, TextAnchor.LowerLeft, new Color(1f, 0.82f, 0.5f, 1f));
			RectTransform mr = msg.rectTransform;
			mr.anchorMin = new Vector2(0f, 0f); mr.anchorMax = new Vector2(1f, 0f); mr.pivot = new Vector2(0.5f, 0f);
			mr.offsetMin = new Vector2(26f, 92f); mr.offsetMax = new Vector2(-26f, 150f);

			Bind(coverShot, delegate
			{
				msg.text = WorkshopPlatform.Text("正在截图…", "Capturing…");
				StartCoroutine(WorkshopScreenshot.CapturePng(delegate (byte[] png)
				{
					newCover = png;
					ShowPreview(coverPreview, newCover);
					coverInfo.text = png != null ? WorkshopPlatform.Text("已截图（将替换封面）", "captured (replaces cover)") : WorkshopPlatform.Text("截图失败", "failed");
					msg.text = "";
				}));
			});
			Bind(coverFile, delegate
			{
				WorkshopPlatform.PickFile(WorkshopPlatform.Text("封面图片（png/jpg）", "Cover image (png/jpg)"), "*.png;*.jpg;*.jpeg", delegate (string path)
				{
					if (string.IsNullOrEmpty(path)) return;
					byte[] png = WorkshopScreenshot.FromFile(path, WorkshopScreenshot.MaxEdge);
					if (png == null) { coverInfo.text = WorkshopPlatform.Text("载入失败（只支持 png / jpg）", "failed (png / jpg only)"); return; }
					newCover = png;
					ShowPreview(coverPreview, newCover);
					coverInfo.text = WorkshopPlatform.Text("已载入（将替换封面）", "loaded (replaces cover)");
				});
			});
			Bind(coverPath, delegate
			{
				ShowPathInput(WorkshopPlatform.Text("封面图片路径", "Cover image path"), delegate (string path)
				{
					byte[] png = WorkshopScreenshot.FromFile(path, WorkshopScreenshot.MaxEdge);
					if (png == null) { coverInfo.text = WorkshopPlatform.Text("载入失败（只支持 png / jpg）", "failed (png / jpg only)"); return; }
					newCover = png;
					ShowPreview(coverPreview, newCover);
					coverInfo.text = WorkshopPlatform.Text("已载入（将替换封面）", "loaded (replaces cover)");
				});
			});
			Bind(coverKeep, delegate
			{
				newCover = null;
				ShowPreview(coverPreview, null);
				coverInfo.text = WorkshopPlatform.Text("保持原封面", "keep current");
			});

			// 类型三选一（存档需要包内已有存档信息，否则不给选）
			Bind(typeAddonBtn, delegate
			{
				editType = "addon";
				SetEditTypeButtons(typeAddonBtn, typeOtherBtn, typeSaveBtn, editType, allowSaveType);
			});
			Bind(typeOtherBtn, delegate
			{
				editType = "other";
				SetEditTypeButtons(typeAddonBtn, typeOtherBtn, typeSaveBtn, editType, allowSaveType);
			});
			Bind(typeSaveBtn, delegate
			{
				if (!allowSaveType)
				{
					msg.text = WorkshopPlatform.Text("该包没有存档信息（关卡/版本），不能标成存档", "no save info in this pack; cannot mark as save");
					return;
				}
				editType = "save";
				SetEditTypeButtons(typeAddonBtn, typeOtherBtn, typeSaveBtn, editType, allowSaveType);
			});

			WorkshopPack captured = p;
			GameObject save = WorkshopUi.Button(panel, "ESave", WorkshopPlatform.Text("保存", "Save"), WorkshopUi.Success, delegate
			{
				if (m_busy) return;
				string nm = nameInput != null ? nameInput.text : "";
				if (string.IsNullOrEmpty(nm)) { msg.text = WorkshopPlatform.Text("名称不能为空", "name required"); return; }
				// 改信息也要密码验证（和删除同一套：快捷密码命中则免输入）
				if (needPwd)
				{
					string pwd = capturedPwd != null ? capturedPwd.text : null;
					if (string.IsNullOrEmpty(pwd)) { msg.text = WorkshopPlatform.Text("请输入删除密码", "enter the delete password"); return; }
					if (!WorkshopDeleteAuth.Verify(pwd, captured.delete))
					{
						msg.text = WorkshopPlatform.Text("密码错误", "wrong password");
						return;
					}
				}
				m_busy = true;
				CloseModal();
				// 跑在常驻对象上：页面被关掉也不会把"写索引"这步掐断
				WorkshopService.Ensure().Run(EditRoutine(captured, nm,
					editSummary[0],
					authorInput != null ? authorInput.text : "",
					newCover, editType, WorkshopBpVersion.Join(editBpVersions)));
			});
			RectTransform sr = (RectTransform)save.transform;
			sr.anchorMin = new Vector2(1f, 0f); sr.anchorMax = new Vector2(1f, 0f); sr.pivot = new Vector2(1f, 0f);
			sr.anchoredPosition = new Vector2(-26f, 22f); sr.sizeDelta = new Vector2(220f, WorkshopUi.ButtonHeight);

			GameObject cancel = WorkshopUi.Button(panel, "ECancel", WorkshopPlatform.Text("取消", "Cancel"), WorkshopUi.Neutral, CloseModal);
			RectTransform ccr = (RectTransform)cancel.transform;
			ccr.anchorMin = new Vector2(1f, 0f); ccr.anchorMax = new Vector2(1f, 0f); ccr.pivot = new Vector2(1f, 0f);
			ccr.anchoredPosition = new Vector2(-260f, 22f); ccr.sizeDelta = new Vector2(200f, WorkshopUi.ButtonHeight);
		}

		/// <summary>把改好的名称/简介/开发者名/类型/适配版本（可选新封面）写回仓库的 cache/&lt;id&gt;/&lt;version&gt;/。</summary>
		private IEnumerator EditRoutine(WorkshopPack p, string name, string summary, string author, byte[] coverPng, string type, string bpVersion)
		{
			SetStatus(WorkshopPlatform.Text("正在保存投稿信息…", "Saving submission info…"));

			// 1) 读远端 pack.json（raw 直链，小文件；加时间戳绕过缓存）
			string url = WorkshopEndpoints.GiteeDefaultRoot + "cache/" + p.id + "/" + p.version + "/pack.json?t=" + DateTime.UtcNow.Ticks;
			string text = null;
			yield return WorkshopService.Fetch(url, delegate (string t) { text = t; }, null);
			if (string.IsNullOrEmpty(text))
			{
				m_busy = false;
				SetStatus(WorkshopPlatform.Text("保存失败：读不到该包的 pack.json（网络？）", "save failed: cannot read the pack.json"));
				yield break;
			}

			string edited = WorkshopJsonEdit.SetString(text, "name", name);
			edited = WorkshopJsonEdit.SetString(edited, "summary", summary);
			if (!string.IsNullOrEmpty(author)) edited = WorkshopJsonEdit.SetString(edited, "author", author);
			if (!string.IsNullOrEmpty(type))
			{
				edited = WorkshopJsonEdit.SetString(edited, "contentType", type);
			}
			// 适配版本（可多选，逗号分隔；全不选=未标注 → 写成空串）
			edited = WorkshopJsonEdit.SetString(edited, "bpVersion", bpVersion ?? "");
			// 信息改了：清掉本机缓存的 pack.json，下次列表会重新取
			WorkshopPackMetaStore.Invalidate(p.id, p.version);

			// 2) 整棵树（拿 sha）
			Dictionary<string, string> tree = null;
			yield return WorkshopGiteeApi.FetchTree(delegate (Dictionary<string, string> t) { tree = t; });
			if (tree == null || tree.Count == 0)
			{
				m_busy = false;
				SetStatus(WorkshopPlatform.Text("保存失败：读不到仓库文件列表", "save failed: cannot read the repo file list"));
				yield break;
			}

			// 3) 新封面：先把封面文件写上去（内容先到，索引才不会指向不存在的封面）
			if (coverPng != null && coverPng.Length > 0)
			{
				edited = WorkshopJsonEdit.SetString(edited, "cover", "cover.png");
				string coverPath = "cache/" + p.id + "/" + p.version + "/cover.png";
				string coverSha = tree.ContainsKey(coverPath) ? tree[coverPath] : null;
				bool okCover = false;
				string msgCover = null;
				yield return WorkshopGiteeApi.PutFile(coverPath, coverPng,
					WorkshopPlatform.Text("编辑: ", "edit: ") + p.id + " cover", WorkshopEndpoints.Branch, coverSha, null,
					delegate (bool o, string m) { okCover = o; msgCover = m; });
				if (!okCover)
				{
					m_busy = false;
					SetStatus(WorkshopPlatform.Text("写封面失败: ", "write cover failed: ") + msgCover);
					yield break;
				}
			}

			// 4) 写 pack.json
			string jsonPath = "cache/" + p.id + "/" + p.version + "/pack.json";
			string sha = tree.ContainsKey(jsonPath) ? tree[jsonPath] : null;
			bool ok = false;
			string msg = null;
			yield return WorkshopGiteeApi.PutFile(jsonPath, Encoding.UTF8.GetBytes(edited),
				WorkshopPlatform.Text("编辑: ", "edit: ") + p.id, WorkshopEndpoints.Branch, sha, null,
				delegate (bool o, string m) { ok = o; msg = m; });

			if (!ok)
			{
				m_busy = false;
				SetStatus(WorkshopPlatform.Text("保存失败: ", "save failed: ") + msg);
				yield break;
			}

			// 5) 立即上架：把新封面复制到 packs/，并把 index.json 里该条目的文字信息改掉。
			//    不做这步的话，内容改了但列表里还是旧的（索引服务不在本机、也不会马上跑）。
			SetStatus(WorkshopPlatform.Text("更新索引…", "Updating index…"));
			bool idxOk = false;
			string idxMsg = null;
			yield return WorkshopIndexPublisher.UpdateEntry(p, name, summary, author,
				type, bpVersion, coverPng != null && coverPng.Length > 0, coverPng,
				delegate (bool o, string m) { idxOk = o; idxMsg = m; });

			WorkshopPackMetaStore.Invalidate(p.id, p.version);   // 缓存里的 pack.json 已过期

			m_busy = false;
			SetStatus(idxOk
				? WorkshopPlatform.Text("已保存并上架（列表里立即可见）", "Saved and published (visible now)")
				: WorkshopPlatform.Text("已保存，但索引更新失败（索引服务稍后会补）: ", "Saved, but the index update failed: ") + idxMsg);
			WorkshopService.Ensure().LoadIndex(true);
		}

		/// <summary>「适配版本」按钮的选中态（多选：列表里包含即高亮）。</summary>
		private static void RepaintBpButtons(GameObject[] buttons, List<string> selected)
		{
			if (buttons == null) return;
			for (int k = 0; k < buttons.Length; k++)
			{
				string code = (k < WorkshopBpVersion.All.Length) ? WorkshopBpVersion.All[k] : null;
				bool on = selected != null && code != null && selected.Contains(code);
				SetButtonColor(buttons[k], on ? WorkshopUi.Primary : WorkshopUi.Neutral);
			}
		}

		/// <summary>编辑弹窗里"类型"三个按钮的选中态。</summary>
		private static void SetEditTypeButtons(GameObject addon, GameObject other, GameObject save, string type, bool allowSave)
		{
			SetButtonColor(addon, type == "addon" ? WorkshopUi.Primary : WorkshopUi.Neutral);
			SetButtonColor(other, type == "other" ? WorkshopUi.Primary : WorkshopUi.Neutral);
			SetButtonColor(save, (allowSave && type == "save") ? WorkshopUi.Primary : WorkshopUi.Neutral);
		}

		// ================= 删除 =================

		private void ShowDelete(WorkshopPack p)
		{
			CloseAllModals();
			RectTransform panel = OpenModal(820f, 450f, WorkshopPlatform.Text("删除：", "Delete: ") + p.name);

			string shortcut = WorkshopProfile.ShortcutPassword;
			bool autoOk = !WorkshopDeleteAuth.IsProtected(p)
				|| (!string.IsNullOrEmpty(shortcut) && WorkshopDeleteAuth.Verify(shortcut, p.delete));

			Text hint = WorkshopUi.Label(panel, "Hint",
				autoOk
					? WorkshopPlatform.Text("已用「快捷密码」验证，可直接删除。", "Verified with your saved key — you can delete directly.")
					: WorkshopPlatform.Text("请输入上传时设置的删除密码。", "Enter the delete password set when uploading."),
				20f, TextAnchor.UpperLeft, WorkshopUi.TextDim);
			RectTransform hr = hint.rectTransform;
			hr.anchorMin = new Vector2(0f, 1f); hr.anchorMax = new Vector2(1f, 1f); hr.pivot = new Vector2(0f, 1f);
			hr.offsetMin = new Vector2(24f, -140f); hr.offsetMax = new Vector2(-24f, -84f);
			hint.horizontalOverflow = HorizontalWrapMode.Wrap;

			InputField pwd = null;
			if (!autoOk)
			{
				pwd = WorkshopUi.Input(panel, "Pwd", WorkshopPlatform.Text("密码", "Password"), false);
				RectTransform prt = (RectTransform)pwd.transform;
				prt.anchorMin = new Vector2(0f, 1f); prt.anchorMax = new Vector2(1f, 1f); prt.pivot = new Vector2(0.5f, 1f);
				prt.offsetMin = new Vector2(24f, -212f); prt.offsetMax = new Vector2(-24f, -152f);
			}

			WorkshopPack captured = p;
			bool auto = autoOk;
			InputField capturedPwd = pwd;

			Text err = WorkshopUi.Label(panel, "Err", "", 18f, TextAnchor.LowerLeft, new Color(1f, 0.55f, 0.55f, 1f));
			RectTransform ert = err.rectTransform;
			ert.anchorMin = new Vector2(0f, 0f); ert.anchorMax = new Vector2(1f, 0f); ert.pivot = new Vector2(0.5f, 0f);
			ert.offsetMin = new Vector2(24f, 96f); ert.offsetMax = new Vector2(-24f, 134f);

			GameObject confirm = WorkshopUi.Button(panel, "DelGo", WorkshopPlatform.Text("确认删除", "Delete"), WorkshopUi.Danger, delegate
			{
				if (!auto)
				{
					string password = capturedPwd != null ? capturedPwd.text : null;
					if (string.IsNullOrEmpty(password)) { err.text = WorkshopPlatform.Text("请输入密码", "enter password"); return; }
					if (WorkshopDeleteAuth.IsProtected(captured) && !WorkshopDeleteAuth.Verify(password, captured.delete))
					{
						err.text = WorkshopPlatform.Text("密码错误", "wrong password");
						return;
					}
				}
				CloseModal();
				WorkshopService.Ensure().Run(DeleteRoutine(captured));
			});
			RectTransform cr = (RectTransform)confirm.transform;
			cr.anchorMin = new Vector2(1f, 0f); cr.anchorMax = new Vector2(1f, 0f); cr.pivot = new Vector2(1f, 0f);
			cr.anchoredPosition = new Vector2(-24f, 22f); cr.sizeDelta = new Vector2(200f, WorkshopUi.ButtonHeight);

			GameObject cancel = WorkshopUi.Button(panel, "DelCancel", WorkshopPlatform.Text("取消", "Cancel"), WorkshopUi.Neutral, CloseModal);
			RectTransform cc = (RectTransform)cancel.transform;
			cc.anchorMin = new Vector2(1f, 0f); cc.anchorMax = new Vector2(1f, 0f); cc.pivot = new Vector2(1f, 0f);
			cc.anchoredPosition = new Vector2(-240f, 22f); cc.sizeDelta = new Vector2(200f, WorkshopUi.ButtonHeight);
		}

		/// <summary>
		/// 删除投稿：先**尽力**删掉仓库里的文件与索引条目，然后**无论服务器端成败都清掉本机记录**，
		/// 让它在列表里立刻消失。Gitee 限流时 git/trees 会 502 —— 不能因此让整个删除卡死不动。
		/// </summary>
		private IEnumerator DeleteRoutine(WorkshopPack p)
		{
			m_busy = true;
			SetStatus(WorkshopPlatform.Text("正在删除…", "Deleting…"));

			List<string> failures = new List<string>();

			// 1) 先取 master 整棵树：一次调用同时拿到"该包有哪些产物"和"每个文件的 sha"（删文件必需）。
			//    树取不到（Gitee 限流会 502）就退回"按命名规则算出来的候选路径"，逐个取 sha 再删。
			Dictionary<string, string> tree = null;
			for (int attempt = 0; attempt < 2; attempt++)
			{
				if (attempt > 0) yield return new WaitForSecondsRealtime(1.5f);   // 502 多是临时的，再试一次
				Dictionary<string, string> fetched = null;
				yield return WorkshopGiteeApi.FetchTree(delegate (Dictionary<string, string> t) { fetched = t; });
				if (fetched != null && fetched.Count > 0) { tree = fetched; break; }
			}

			List<string> targets = new List<string>();
			if (tree != null && tree.Count > 0)
			{
				string cachePrefix = "cache/" + p.id + "/";
				string packsPrefix = "packs/" + p.id + "-";
				foreach (KeyValuePair<string, string> kv in tree)
				{
					if (kv.Key.StartsWith(cachePrefix, StringComparison.Ordinal)
						|| kv.Key.StartsWith(packsPrefix, StringComparison.Ordinal))
					{
						targets.Add(kv.Key);
					}
				}
			}
			if (targets.Count == 0) targets = CandidatePaths(p);
			targets.Sort();

			// 2) 逐个删（每个最多试 3 次；Gitee 偶发 5xx/限流）
			for (int i = 0; i < targets.Count; i++)
			{
				string path = targets[i];
				string sha = (tree != null && tree.ContainsKey(path)) ? tree[path] : null;
				if (string.IsNullOrEmpty(sha))
				{
					string got = null;
					yield return WorkshopGiteeApi.GetFileSha(path, delegate (string s) { got = s; });
					sha = got;
				}
				if (string.IsNullOrEmpty(sha)) continue;   // 这个文件本来就不在（可能已经删过）

				bool ok = false;
				string msg = null;
				for (int attempt = 0; attempt < 3 && !ok; attempt++)
				{
					if (attempt > 0) yield return new WaitForSecondsRealtime(1.2f);
					SetStatus(WorkshopPlatform.Text("正在删除 ", "Deleting ") + (i + 1) + "/" + targets.Count + "  " + path);
					yield return WorkshopGiteeApi.DeleteFile(path, sha,
						WorkshopPlatform.Text("删除: ", "delete: ") + p.id, WorkshopEndpoints.Branch,
						delegate (bool o, string m) { ok = o; msg = m; });
				}
				if (!ok) failures.Add(path + " → " + (msg ?? "?"));
			}

			// 3) 从 index.json 里就地摘掉这个包（不做这步的话内容删了、列表里却还在）
			SetStatus(WorkshopPlatform.Text("更新索引…", "Updating index…"));
			bool indexOk = false;
			yield return RemoveFromIndex(p.id, delegate (bool o) { indexOk = o; });

			// 4) 本机清理：**无论服务器端有没有删干净都执行** —— 用户要的是"删了就别再看见它"，
			//    否则一旦 Gitee 限流就会卡在"看得见、又点不动"的状态。
			WorkshopLocalStore.RemoveInstalled(p.id);
			WorkshopLocalStore.RemoveMine(p.id);
			WorkshopLocalStore.RemoveShortcut(p.id);
			WorkshopLocalStore.RemoveStaged(p.id);
			WorkshopPackMetaStore.Invalidate(p.id, p.version);
			WorkshopSeenStore.Remove(p.id);
			WorkshopSeenStore.Save();
			WorkshopService.Ensure().RemovePack(p.id);

			m_busy = false;
			if (failures.Count > 0)
			{
				SetStatus(WorkshopPlatform.Text("已从列表移除；但服务器上还有文件没删掉（网络/限流），稍后点「刷新」再试：", "Removed from the list, but some files remain on the server: ")
					+ string.Join("；", failures.ToArray()));
			}
			else if (!indexOk)
			{
				SetStatus(WorkshopPlatform.Text("内容已删除，但索引没更新成功（网络/限流），稍后点「刷新」重试", "content deleted, but the index could not be updated; press Refresh later"));
			}
			else
			{
				SetStatus(WorkshopPlatform.Text("已删除", "Deleted"));
			}

			WorkshopService.Ensure().LoadIndex(true);
		}

		/// <summary>
		/// 按仓库命名规则算出这个包"应该有哪些文件"（git/trees 取不到时的兜底）：
		/// packs/&lt;id&gt;-&lt;ver&gt;.{zip,png,avatar.png} 与
		/// cache/&lt;id&gt;/&lt;ver&gt;/{pack.json,cover.png,avatar.png,&lt;id&gt;-&lt;ver&gt;.zip}，
		/// 再加上索引里写的 packFilePath 与下载地址里的那一段。多算几个没关系 —— 不存在的会被跳过。
		/// </summary>
		private static List<string> CandidatePaths(WorkshopPack p)
		{
			List<string> list = new List<string>();
			try
			{
				string id = (p != null) ? p.id : null;
				string v = (p != null) ? p.version : null;
				if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(v)) return list;

				if (!string.IsNullOrEmpty(p.packFilePath)) list.Add(p.packFilePath.TrimStart('/'));
				string fromUrl = PathFromUrl(p.url);
				if (!string.IsNullOrEmpty(fromUrl)) list.Add(fromUrl);

				list.Add("packs/" + id + "-" + v + ".zip");
				list.Add("packs/" + id + "-" + v + ".png");
				list.Add("packs/" + id + "-" + v + ".avatar.png");
				list.Add("cache/" + id + "/" + v + "/pack.json");
				list.Add("cache/" + id + "/" + v + "/cover.png");
				list.Add("cache/" + id + "/" + v + "/avatar.png");
				list.Add("cache/" + id + "/" + v + "/" + id + "-" + v + ".zip");
			}
			catch { }
			return list;
		}

		/// <summary>从下载地址里取出仓库内的相对路径（packs/... 或 cache/...）。</summary>
		private static string PathFromUrl(string url)
		{
			if (string.IsNullOrEmpty(url)) return null;
			int i = url.IndexOf("/packs/", StringComparison.OrdinalIgnoreCase);
			if (i >= 0) return url.Substring(i + 1);
			int j = url.IndexOf("/cache/", StringComparison.OrdinalIgnoreCase);
			if (j >= 0) return url.Substring(j + 1);
			return null;
		}


		/// <summary>把某个 id 从仓库 index.json 里摘掉并推回 master（就地文本删除，保留别人写的字段）。</summary>

		private IEnumerator RemoveFromIndex(string id, Action<bool> done)

		{

			// 用 raw 直链读（不走 contents API，避免大文件/限流问题）；加时间戳绕过 CDN 缓存。

			string url = WorkshopEndpoints.GiteeDefaultRoot + "index.json?t=" + DateTime.UtcNow.Ticks;

			string text = null;

			yield return WorkshopService.Fetch(url, delegate (string t) { text = t; }, null);

			if (string.IsNullOrEmpty(text))

			{

				done(false);

				yield break;

			}


			string patched;

			if (!WorkshopIndexPatch.RemovePack(text, id, out patched))

			{

				if (WorkshopIndexPatch.CountPacks(text) > 0 && !WorkshopIndexPatch.HasPack(text, id))

				{

					done(true);   // 索引里本来就没有它 —— 无需更新

					yield break;

				}

				done(false);

				yield break;

			}


			byte[] bytes = Encoding.UTF8.GetBytes(patched);

			string sha = null;

			yield return WorkshopGiteeApi.GetFileSha("index.json", delegate (string s) { sha = s; });

			if (string.IsNullOrEmpty(sha))

			{

				// 拿不到 sha（限流/大文件）时用整棵树兜底

				Dictionary<string, string> tree = null;

				yield return WorkshopGiteeApi.FetchTree(delegate (Dictionary<string, string> t) { tree = t; });

				if (tree != null && tree.ContainsKey("index.json")) sha = tree["index.json"];

			}

			if (string.IsNullOrEmpty(sha))

			{

				done(false);

				yield break;

			}


			bool ok = false;

			string msg = null;

			yield return WorkshopGiteeApi.PutFile("index.json", bytes,

				WorkshopPlatform.Text("删除: ", "delete: ") + id, WorkshopEndpoints.Branch, sha, null,

				delegate (bool o, string m) { ok = o; msg = m; });

			if (!ok && !string.IsNullOrEmpty(msg)) SetStatus(WorkshopPlatform.Text("索引更新失败: ", "index update failed: ") + msg);

			done(ok);

		}

		// ================= 我的资料 =================

		private void ShowProfile()
		{
			CloseAllModals();
			RectTransform panel = OpenModal(1000f, 760f, WorkshopPlatform.Text("我的资料", "My profile"));

			float x = 24f;
			float top = 92f;
			float rowH = WorkshopUi.ButtonHeight;
			float gap = 16f;

			Text l1 = WorkshopUi.Label(panel, "P1", WorkshopPlatform.Text("开发者名", "Developer name"), 20f, TextAnchor.MiddleLeft, WorkshopUi.TextDim);
			RectTransform l1r = l1.rectTransform;
			l1r.anchorMin = new Vector2(0f, 1f); l1r.anchorMax = new Vector2(0f, 1f); l1r.pivot = new Vector2(0f, 1f);
			l1r.anchoredPosition = new Vector2(x, -top); l1r.sizeDelta = new Vector2(200f, rowH);
			InputField nameInput = WorkshopUi.Input(panel, "PName", WorkshopPlatform.Text("你的名字", "your name"), false);
			nameInput.text = WorkshopProfile.Name;
			RectTransform nr = (RectTransform)nameInput.transform;
			nr.anchorMin = new Vector2(0f, 1f); nr.anchorMax = new Vector2(1f, 1f); nr.pivot = new Vector2(0.5f, 1f);
			nr.offsetMin = new Vector2(x + 210f, -(top + rowH)); nr.offsetMax = new Vector2(-x, -top);
			top += rowH + gap;

			Text l2 = WorkshopUi.Label(panel, "P2", WorkshopPlatform.Text("头像图片路径", "Avatar image path"), 20f, TextAnchor.MiddleLeft, WorkshopUi.TextDim);
			RectTransform l2r = l2.rectTransform;
			l2r.anchorMin = new Vector2(0f, 1f); l2r.anchorMax = new Vector2(0f, 1f); l2r.pivot = new Vector2(0f, 1f);
			l2r.anchoredPosition = new Vector2(x, -top); l2r.sizeDelta = new Vector2(200f, rowH);
			InputField avatarInput = WorkshopUi.Input(panel, "PAvatar", WorkshopPlatform.Text("本地图片完整路径（可选）", "local image path (optional)"), false);
			avatarInput.text = WorkshopProfile.AvatarPath;
			RectTransform ar = (RectTransform)avatarInput.transform;
			ar.anchorMin = new Vector2(0f, 1f); ar.anchorMax = new Vector2(1f, 1f); ar.pivot = new Vector2(0.5f, 1f);
			ar.offsetMin = new Vector2(x + 210f, -(top + rowH)); ar.offsetMax = new Vector2(-x, -top);
			top += rowH + gap;

			Text l3 = WorkshopUi.Label(panel, "P3", WorkshopPlatform.Text("快捷密码", "Saved key"), 20f, TextAnchor.MiddleLeft, WorkshopUi.TextDim);
			RectTransform l3r = l3.rectTransform;
			l3r.anchorMin = new Vector2(0f, 1f); l3r.anchorMax = new Vector2(0f, 1f); l3r.pivot = new Vector2(0f, 1f);
			l3r.anchoredPosition = new Vector2(x, -top); l3r.sizeDelta = new Vector2(200f, rowH);
			InputField keyInput = WorkshopUi.Input(panel, "PKey", WorkshopPlatform.Text("常用删除密码（长期保存在本机）", "common delete password (stored locally)"), false);
			keyInput.contentType = InputField.ContentType.Password;
			keyInput.text = WorkshopProfile.ShortcutPassword;
			RectTransform kr = (RectTransform)keyInput.transform;
			kr.anchorMin = new Vector2(0f, 1f); kr.anchorMax = new Vector2(1f, 1f); kr.pivot = new Vector2(0.5f, 1f);
			kr.offsetMin = new Vector2(x + 210f, -(top + rowH)); kr.offsetMax = new Vector2(-x, -top);
			top += rowH + gap;

			// 开发者密码 → 开发者 ID（十进制）
			Text l4 = WorkshopUi.Label(panel, "P4", WorkshopPlatform.Text("开发者密码", "Developer password"), 20f, TextAnchor.MiddleLeft, WorkshopUi.TextDim);
			RectTransform l4r2 = l4.rectTransform;
			l4r2.anchorMin = new Vector2(0f, 1f); l4r2.anchorMax = new Vector2(0f, 1f); l4r2.pivot = new Vector2(0f, 1f);
			l4r2.anchoredPosition = new Vector2(x, -top); l4r2.sizeDelta = new Vector2(200f, rowH);
			InputField devInput = WorkshopUi.Input(panel, "PDev", WorkshopPlatform.Text("用于生成开发者 ID（只存本机）", "derives your developer ID (local only)"), false);
			devInput.contentType = InputField.ContentType.Password;
			devInput.text = WorkshopProfile.DevPassword;
			RectTransform dvr = (RectTransform)devInput.transform;
			dvr.anchorMin = new Vector2(0f, 1f); dvr.anchorMax = new Vector2(0.60f, 1f); dvr.pivot = new Vector2(0.5f, 1f);
			dvr.offsetMin = new Vector2(x + 210f, -(top + rowH)); dvr.offsetMax = new Vector2(0f, -top);

			Text devIdLabel = WorkshopUi.Label(panel, "PDevId",
				string.IsNullOrEmpty(WorkshopProfile.DevId) ? WorkshopPlatform.Text("ID：未设置", "ID: none") : (WorkshopPlatform.Text("ID：", "ID: ") + WorkshopProfile.DevId),
				18f, TextAnchor.MiddleLeft, new Color(0.7f, 0.95f, 1f, 1f));
			RectTransform didr = devIdLabel.rectTransform;
			didr.anchorMin = new Vector2(0.62f, 1f); didr.anchorMax = new Vector2(1f, 1f); didr.pivot = new Vector2(0.5f, 1f);
			didr.offsetMin = new Vector2(0f, -(top + rowH)); didr.offsetMax = new Vector2(-x, -top);
			top += rowH + gap;

			Text note = WorkshopUi.Label(panel, "PNote",
				WorkshopPlatform.Text("快捷密码只保存在本机（不上传）。上传时会自动填好；删除时若匹配则无需再输入。",
					"The saved key stays on this device (never uploaded). It pre-fills uploads and lets you delete without typing."),
				18f, TextAnchor.UpperLeft, WorkshopUi.TextDim);
			RectTransform nrt2 = note.rectTransform;
			nrt2.anchorMin = new Vector2(0f, 1f); nrt2.anchorMax = new Vector2(1f, 1f); nrt2.pivot = new Vector2(0f, 1f);
			nrt2.offsetMin = new Vector2(x, -(top + 60f)); nrt2.offsetMax = new Vector2(-x, -top);
			note.horizontalOverflow = HorizontalWrapMode.Wrap;

			Text msg = WorkshopUi.Label(panel, "PMsg", "", 18f, TextAnchor.LowerLeft, new Color(0.7f, 1f, 0.7f, 1f));
			RectTransform mrt = msg.rectTransform;
			mrt.anchorMin = new Vector2(0f, 0f); mrt.anchorMax = new Vector2(1f, 0f); mrt.pivot = new Vector2(0.5f, 0f);
			mrt.offsetMin = new Vector2(24f, 96f); mrt.offsetMax = new Vector2(-24f, 134f);

			GameObject save = WorkshopUi.Button(panel, "PSave", WorkshopPlatform.Text("保存", "Save"), WorkshopUi.Success, delegate
			{
				WorkshopProfile.Name = nameInput != null ? nameInput.text : "";
				string avatarSrc = avatarInput != null ? avatarInput.text : "";
				if (!string.IsNullOrEmpty(avatarSrc) && avatarSrc != WorkshopProfile.AvatarPath)
				{
					string internalPath = WorkshopProfile.SetAvatarFromFile(avatarSrc);
					if (internalPath != null && avatarInput != null) avatarInput.text = internalPath;
				}
				WorkshopProfile.ShortcutPassword = keyInput != null ? keyInput.text : "";
				WorkshopProfile.DevPassword = devInput != null ? devInput.text : "";
				devIdLabel.text = string.IsNullOrEmpty(WorkshopProfile.DevId)
					? WorkshopPlatform.Text("ID：未设置", "ID: none")
					: (WorkshopPlatform.Text("ID：", "ID: ") + WorkshopProfile.DevId);
				RefreshMe();
				msg.text = WorkshopPlatform.Text("已保存", "Saved");
			});
			RectTransform sr = (RectTransform)save.transform;
			sr.anchorMin = new Vector2(1f, 0f); sr.anchorMax = new Vector2(1f, 0f); sr.pivot = new Vector2(1f, 0f);
			sr.anchoredPosition = new Vector2(-24f, 22f); sr.sizeDelta = new Vector2(200f, WorkshopUi.ButtonHeight);

			GameObject close = WorkshopUi.Button(panel, "PClose", WorkshopPlatform.Text("关闭", "Close"), WorkshopUi.Neutral, delegate { RefreshMe(); CloseModal(); });
			RectTransform cr = (RectTransform)close.transform;
			cr.anchorMin = new Vector2(1f, 0f); cr.anchorMax = new Vector2(1f, 0f); cr.pivot = new Vector2(1f, 0f);
			cr.anchoredPosition = new Vector2(-240f, 22f); cr.sizeDelta = new Vector2(200f, WorkshopUi.ButtonHeight);
		}

		// ================= 上传 =================

		private void ShowUpload()
		{
			CloseAllModals();
			bool sim = SimCatalog;
			const float modalW = 1280f;
			const float modalH = 810f;
			RectTransform panel = OpenModal(modalW, modalH, sim ? "Sim 工坊 · 投稿" : "BPLE 工坊 · 投稿");
			const WorkshopPublishTarget publishTarget = WorkshopPublishTarget.Bple;

			const float padX = 26f;
			const float contentTop = 78f;
			const float footerH = 82f;
			const float footerGap = 14f;
			const float colGap = 24f;
			const float leftW = 732f;
			const float rightX = padX + leftW + colGap;
			const float rightW = modalW - rightX - padX; // 472f
			const float labelH = 22f;
			const float labelGap = 4f;

			// 状态变量
			string contentType = "addon";
			string selectedPath = null;
			string selectedLabel = null;
			Bpsim.Mods.ModPackage selectedMod = null;
			int saveVersion = CurrentVersionIndex();   // 默认当前版本（自动选择）
			byte[] coverPng = null;
			byte[] avatarPng = null;

			// 左栏：表单垂直流（切换存档/Mod 时自动紧凑排布）
			RectTransform leftCol = WorkshopUi.Rect(panel, "UploadLeftColumn");
			leftCol.anchorMin = Vector2.zero;
			leftCol.anchorMax = Vector2.one;
			leftCol.offsetMin = new Vector2(padX, footerH + footerGap);
			leftCol.offsetMax = new Vector2(-(modalW - padX - leftW), -contentTop);
			VerticalLayoutGroup leftLayout = leftCol.gameObject.AddComponent<VerticalLayoutGroup>();
			leftLayout.spacing = 10f;
			leftLayout.childControlWidth = true;
			leftLayout.childControlHeight = true;
			leftLayout.childForceExpandWidth = true;
			leftLayout.childForceExpandHeight = false;

			RectTransform MakeSection(string name, float height)
			{
				RectTransform sec = WorkshopUi.Rect(leftCol, name);
				LayoutElement le = sec.gameObject.AddComponent<LayoutElement>();
				le.minHeight = height;
				le.preferredHeight = height;
				return sec;
			}

			// --- 1) 内容类型 ---
			const float typeCtrlH = 44f;
			RectTransform typeSec = MakeSection("UTypeSection", labelH + labelGap + typeCtrlH);
			Text l0 = WorkshopUi.Label(typeSec, "U0", WorkshopPlatform.Text("内容类型", "Content type"), 18f, TextAnchor.MiddleLeft, WorkshopUi.TextDim);
			PlacePx(l0.rectTransform, 0f, 0f, leftW, labelH);

			GameObject typeAddon = WorkshopUi.Button(typeSec, "UTypeAddon", sim ? WorkshopPlatform.Text("提交 Mod", "Submit mod")
				: WorkshopPlatform.Text("插件包", "Addon"), WorkshopUi.Primary, null);
			GameObject typeSave = WorkshopUi.Button(typeSec, "UTypeSave", WorkshopPlatform.Text("存档", "Save"), WorkshopUi.Neutral, null);
			GameObject typeOther = WorkshopUi.Button(typeSec, "UTypeOther", WorkshopPlatform.Text("其他", "Other"), WorkshopUi.Neutral, null);
			float typeBtnW = (leftW - 16f) / 3f;
			float typeCtrlY = labelH + labelGap;
			PlacePx((RectTransform)typeAddon.transform, 0f, typeCtrlY, typeBtnW, typeCtrlH);
			PlacePx((RectTransform)typeSave.transform, typeBtnW + 8f, typeCtrlY, typeBtnW, typeCtrlH);
			PlacePx((RectTransform)typeOther.transform, (typeBtnW + 8f) * 2f, typeCtrlY, typeBtnW, typeCtrlH);

			// --- 2) 选择内容 ---
			const float pickBoxH = 86f;
			RectTransform pickSec = MakeSection("UPickSection", labelH + labelGap + pickBoxH);
			Text l1 = WorkshopUi.Label(pickSec, "U1", WorkshopPlatform.Text("选择内容", "Pick content"), 18f, TextAnchor.MiddleLeft, WorkshopUi.TextDim);
			PlacePx(l1.rectTransform, 0f, 0f, leftW, labelH);

			Image pickBox = WorkshopUi.PanelImage(pickSec, "UPickBox", new Color(0f, 0f, 0f, 0.20f), 0);
			PlacePx(pickBox.rectTransform, 0f, labelH + labelGap, leftW, pickBoxH);

			RectTransform pickBtnRow = WorkshopUi.Rect(pickBox.transform, "UPickButtons");
			PlacePx(pickBtnRow, 10f, 8f, leftW - 20f, 42f);
			HorizontalLayoutGroup pickRowLayout = pickBtnRow.gameObject.AddComponent<HorizontalLayoutGroup>();
			pickRowLayout.spacing = 8f;
			pickRowLayout.childAlignment = TextAnchor.MiddleLeft;
			pickRowLayout.childControlWidth = true;
			pickRowLayout.childControlHeight = true;
			pickRowLayout.childForceExpandWidth = false;
			pickRowLayout.childForceExpandHeight = false;

			GameObject pick = WorkshopUi.Button(pickBtnRow, "UPick", sim ? WorkshopPlatform.Text("选 ZIP", "ZIP")
				: WorkshopPlatform.Text("浏览…", "Browse…"), WorkshopUi.Neutral, null);
			Bpsim.Mods.ModUiKit.Size(pick, 42f, 150f);
			GameObject pickPathBtn = WorkshopUi.Button(pickBtnRow, "UPickPath", sim ? WorkshopPlatform.Text("管理器", "Installed")
				: WorkshopPlatform.Text("输入路径…", "Enter path…"), WorkshopUi.Neutral, null);
			Bpsim.Mods.ModUiKit.Size(pickPathBtn, 42f, 160f);
			// 直接选用"我现在正在编辑的这个存档"：点了会先把当前载具**存盘**再选中该文件
			// （不用去长长的存档列表里翻找；存盘保证上传的就是他现在看到的东西）。
			GameObject pickCurrentBtn = WorkshopUi.Button(pickBtnRow, "UPickCurrent", WorkshopPlatform.Text("当前存档", "Current save"), WorkshopUi.Success, null);
			Bpsim.Mods.ModUiKit.Size(pickCurrentBtn, 42f, 160f);

			Text picked = WorkshopUi.Label(pickBox.transform, "UPicked", WorkshopPlatform.Text("未选择", "none"), 17f, TextAnchor.MiddleLeft, new Color(0.8f, 0.9f, 1f, 1f));
			WorkshopUi.Fit(picked, 12, 17);
			PlacePx(picked.rectTransform, 10f, 56f, leftW - 20f, 22f);

			// --- 3) 名称 + 版本号（同行双列） ---
			const float inputCtrlH = 46f;
			RectTransform nameVerSec = MakeSection("UNameVersionSection", labelH + labelGap + inputCtrlH);
			const float verGap = 14f;
			const float verW = 200f;
			float nameW = leftW - verW - verGap;

			Text l2 = WorkshopUi.Label(nameVerSec, "U2", WorkshopPlatform.Text("名称", "Name"), 18f, TextAnchor.MiddleLeft, WorkshopUi.TextDim);
			PlacePx(l2.rectTransform, 0f, 0f, nameW, labelH);
			InputField nameInput = WorkshopUi.Input(nameVerSec, "UName", WorkshopPlatform.Text("例如：我的零件包", "e.g. My Parts Pack"), false);
			PlacePx((RectTransform)nameInput.transform, 0f, labelH + labelGap, nameW, inputCtrlH);

			Text l3 = WorkshopUi.Label(nameVerSec, "U3", WorkshopPlatform.Text("版本", "Version"), 18f, TextAnchor.MiddleLeft, WorkshopUi.TextDim);
			PlacePx(l3.rectTransform, nameW + verGap, 0f, verW, labelH);
			InputField versionInput = WorkshopUi.Input(nameVerSec, "UVersion", "1.0.0", false);
			versionInput.text = "1.0.0";
			PlacePx((RectTransform)versionInput.transform, nameW + verGap, labelH + labelGap, verW, inputCtrlH);

			// --- 4) 存档版本（仅存档时显示） ---
			const float chipH = 42f;
			RectTransform saveVerSec = MakeSection("USaveVersionSection", labelH + labelGap + chipH);
			Text lv = WorkshopUi.Label(saveVerSec, "UV", WorkshopPlatform.Text("存档版本", "Save version"), 18f, TextAnchor.MiddleLeft, WorkshopUi.TextDim);
			PlacePx(lv.rectTransform, 0f, 0f, leftW, labelH);
			string[] versionNames = { WorkshopPlatform.Text("原版", "Original"), "O", "A", "B", "BPSim", "C" };
			GameObject[] versionBtns = new GameObject[versionNames.Length];
			float verBtnW = (leftW - 8f * (versionBtns.Length - 1)) / versionBtns.Length;
			for (int i = 0; i < versionBtns.Length; i++)
			{
				versionBtns[i] = WorkshopUi.Button(saveVerSec, "UVer" + i, versionNames[i], i == 0 ? WorkshopUi.Primary : WorkshopUi.Neutral, null);
				PlacePx((RectTransform)versionBtns[i].transform, i * (verBtnW + 8f), labelH + labelGap, verBtnW, chipH);
			}
			saveVerSec.gameObject.SetActive(false);

			// --- 5) 适配版本（BP 变体：原版 / 星海 / RC / 塔菲）— **可多选** ---
			// 默认：插件包→新创原版；存档/其他→星海版（切换"内容类型"时会跟着回到该类型的默认值）
			List<string> bpVersions = new List<string>();
			bpVersions.Add(WorkshopBpVersion.DefaultFor(contentType));
			RectTransform bpSec = MakeSection("UBpVersionSection", labelH + labelGap + chipH);
			Text lb = WorkshopUi.Label(bpSec, "UB", WorkshopPlatform.Text("适配版本", "BP version"), 18f, TextAnchor.MiddleLeft, WorkshopUi.TextDim);
			PlacePx(lb.rectTransform, 0f, 0f, leftW, labelH);
			GameObject[] bpBtns = new GameObject[WorkshopBpVersion.All.Length];
			float bpBtnW = (leftW - 8f * (bpBtns.Length - 1)) / bpBtns.Length;
			for (int i = 0; i < WorkshopBpVersion.All.Length; i++)
			{
				bpBtns[i] = WorkshopUi.Button(bpSec, "UBP" + i, WorkshopBpVersion.Label(WorkshopBpVersion.All[i]), WorkshopUi.Neutral, null);
				PlacePx((RectTransform)bpBtns[i].transform, i * (bpBtnW + 8f), labelH + labelGap, bpBtnW, chipH);
			}
			for (int i = 0; i < bpBtns.Length; i++)
			{
				int captured = i;
				Bind(bpBtns[i], delegate
				{
					// 多选：点一下切换选中/取消（全不选=未标注）
					string code = WorkshopBpVersion.All[captured];
					if (bpVersions.Contains(code)) bpVersions.Remove(code);
					else bpVersions.Add(code);
					RepaintBpButtons(bpBtns, bpVersions);
				});
			}
			RepaintBpButtons(bpBtns, bpVersions);

			// --- 6) 简介 ---
			const float summaryH = 48f;
			RectTransform summarySec = MakeSection("USummarySection", labelH + labelGap + summaryH);
			Text l4 = WorkshopUi.Label(summarySec, "U4", WorkshopPlatform.Text("简介", "Summary"), 18f, TextAnchor.MiddleLeft, WorkshopUi.TextDim);
			PlacePx(l4.rectTransform, 0f, 0f, leftW, labelH);
			// 简介 = 按钮 → 全屏编辑
			string[] uploadSummary = new string[] { "" };
			GameObject uploadSummaryBtn = WorkshopUi.Button(summarySec, "USummaryBtn", SummaryPreview(""), WorkshopUi.Neutral, null);
			PlacePx((RectTransform)uploadSummaryBtn.transform, 0f, labelH + labelGap, leftW, summaryH);
			Bind(uploadSummaryBtn, delegate
			{
				ShowSummaryEditor(uploadSummary[0], delegate (string txt)
				{
					uploadSummary[0] = txt;
					WorkshopUi.SetButtonText(uploadSummaryBtn, SummaryPreview(txt));
				});
			});

			// --- 7) 开发者名 ---
			RectTransform authorSec = MakeSection("UAuthorSection", labelH + labelGap + inputCtrlH);
			Text l5 = WorkshopUi.Label(authorSec, "U5", WorkshopPlatform.Text("开发者名", "Developer"), 18f, TextAnchor.MiddleLeft, WorkshopUi.TextDim);
			PlacePx(l5.rectTransform, 0f, 0f, leftW, labelH);
			InputField authorInput = WorkshopUi.Input(authorSec, "UAuthor", WorkshopPlatform.Text("你的名字", "your name"), false);
			authorInput.text = WorkshopProfile.Name;
			PlacePx((RectTransform)authorInput.transform, 0f, labelH + labelGap, leftW, inputCtrlH);

			// 右栏：封面 + 头像 + 状态提示（深色扁平分区）
			Image rightPane = WorkshopUi.PanelImage(panel, "UploadRightPane", new Color(0f, 0f, 0f, 0.20f), 0);
			RectTransform rightRt = rightPane.rectTransform;
			rightRt.anchorMin = Vector2.zero;
			rightRt.anchorMax = Vector2.one;
			rightRt.offsetMin = new Vector2(rightX, footerH + footerGap);
			rightRt.offsetMax = new Vector2(-padX, -contentTop);

			const float rPad = 20f;
			float rInnerW = rightW - rPad * 2f; // 432f

			// --- 封面（16:9 大预览 + 下方三等分按钮） ---
			Text l6 = WorkshopUi.Label(rightRt, "U6", WorkshopPlatform.Text("封面", "Cover"), 18f, TextAnchor.MiddleLeft, WorkshopUi.TextDim);
			PlacePx(l6.rectTransform, rPad, 18f, 96f, 24f);
			Text coverInfo = WorkshopUi.Label(rightRt, "UCoverInfo", WorkshopPlatform.Text("未设置", "none"), 16f, TextAnchor.MiddleRight, WorkshopUi.TextDim);
			WorkshopUi.Fit(coverInfo, 11, 16);
			PlacePx(coverInfo.rectTransform, rPad + 100f, 18f, rInnerW - 100f, 24f);

			const float coverH = 243f; // 432 x 243 = 16:9
			Image coverPreview = WorkshopUi.PanelImage(rightRt, "UCoverPreview", new Color(1f, 1f, 1f, 0.08f), 0);
			AddImagePlaceholder(coverPreview, "无预览", 20);
			PlacePx(coverPreview.rectTransform, rPad, 48f, rInnerW, coverH);

			float coverBtnW = (rInnerW - 12f) / 3f;
			const float coverBtnY = 299f;
			const float coverBtnH = 44f;
			GameObject shotBtn = WorkshopUi.Button(rightRt, "UShot", WorkshopPlatform.Text("截图作封面", "Screenshot"), WorkshopUi.Neutral, null);
			PlacePx((RectTransform)shotBtn.transform, rPad, coverBtnY, coverBtnW, coverBtnH);
			GameObject coverFileBtn = WorkshopUi.Button(rightRt, "UCoverFile", WorkshopPlatform.Text("浏览文件…", "Browse…"), WorkshopUi.Neutral, null);
			PlacePx((RectTransform)coverFileBtn.transform, rPad + coverBtnW + 6f, coverBtnY, coverBtnW, coverBtnH);
			GameObject coverPathBtn = WorkshopUi.Button(rightRt, "UCoverPath", WorkshopPlatform.Text("粘贴路径…", "Paste path…"), WorkshopUi.Neutral, null);
			PlacePx((RectTransform)coverPathBtn.transform, rPad + (coverBtnW + 6f) * 2f, coverBtnY, coverBtnW, coverBtnH);

			// --- 头像（左方预览 + 右侧 2×2 按钮） ---
			const float avatarHeaderY = 365f;
			Text l7 = WorkshopUi.Label(rightRt, "U7", WorkshopPlatform.Text("头像", "Avatar"), 18f, TextAnchor.MiddleLeft, WorkshopUi.TextDim);
			PlacePx(l7.rectTransform, rPad, avatarHeaderY, 96f, 24f);
			Text avatarInfo = WorkshopUi.Label(rightRt, "UAvatarInfo", WorkshopPlatform.Text("未设置", "none"), 16f, TextAnchor.MiddleRight, WorkshopUi.TextDim);
			WorkshopUi.Fit(avatarInfo, 11, 16);
			PlacePx(avatarInfo.rectTransform, rPad + 100f, avatarHeaderY, rInnerW - 100f, 24f);

			const float avatarY = 395f;
			const float avatarSize = 92f;
			Image avatarPreview = WorkshopUi.PanelImage(rightRt, "UAvatarPreview", new Color(1f, 1f, 1f, 0.08f), 28);
			AddImagePlaceholder(avatarPreview, "无头像", 16);
			PlacePx(avatarPreview.rectTransform, rPad, avatarY, avatarSize, avatarSize);

			float avBtnX = rPad + avatarSize + 12f;
			float avBtnW = (rInnerW - avatarSize - 12f - 8f) * 0.5f;
			const float avBtnH = 42f;
			GameObject useMyAvatar = WorkshopUi.Button(rightRt, "UMyAvatar", WorkshopPlatform.Text("用我的头像", "Use my avatar"), WorkshopUi.Neutral, null);
			PlacePx((RectTransform)useMyAvatar.transform, avBtnX, avatarY, avBtnW, avBtnH);
			GameObject noAvatarBtn = WorkshopUi.Button(rightRt, "UNoAvatar", WorkshopPlatform.Text("不使用头像", "No avatar"), WorkshopUi.Neutral, null);
			PlacePx((RectTransform)noAvatarBtn.transform, avBtnX + avBtnW + 8f, avatarY, avBtnW, avBtnH);
			GameObject avatarFileBtn = WorkshopUi.Button(rightRt, "UAvatarFile", WorkshopPlatform.Text("浏览文件…", "Browse…"), WorkshopUi.Neutral, null);
			PlacePx((RectTransform)avatarFileBtn.transform, avBtnX, avatarY + avBtnH + 8f, avBtnW, avBtnH);
			GameObject avatarPathBtn = WorkshopUi.Button(rightRt, "UAvatarPath", WorkshopPlatform.Text("粘贴路径…", "Paste path…"), WorkshopUi.Neutral, null);
			PlacePx((RectTransform)avatarPathBtn.transform, avBtnX + avBtnW + 8f, avatarY + avBtnH + 8f, avBtnW, avBtnH);

			// 头像自动填充：默认直接用「我的资料」里的头像（无需手动再选）
			if (!string.IsNullOrEmpty(WorkshopProfile.AvatarPath) && System.IO.File.Exists(WorkshopProfile.AvatarPath))
			{
				avatarPng = WorkshopScreenshot.FromFile(WorkshopProfile.AvatarPath, 512);
				avatarInfo.text = avatarPng != null
					? WorkshopPlatform.Text("已自动填入我的头像", "my avatar (auto-filled)")
					: WorkshopPlatform.Text("未设置", "none");
				ShowPreview(avatarPreview, avatarPng);
			}

			// --- 状态提示（右栏底部） ---
			Text msg = WorkshopUi.Label(rightRt, "UMsg", "", 17f, TextAnchor.UpperLeft, new Color(1f, 0.82f, 0.5f, 1f));
			msg.horizontalOverflow = HorizontalWrapMode.Wrap;
			msg.verticalOverflow = VerticalWrapMode.Truncate;
			PlacePx(msg.rectTransform, rPad, 507f, rInnerW, 112f);
			msg.text = WorkshopPlatform.Text("发布后作品会出现在工坊列表。", "Published items appear in the workshop catalog.");

			// 底部操作条
			Image footerBar = WorkshopUi.PanelImage(panel, "UploadFooter", new Color(0f, 0f, 0f, 0.24f), 0);
			RectTransform footerRt = footerBar.rectTransform;
			footerRt.anchorMin = Vector2.zero;
			footerRt.anchorMax = new Vector2(1f, 0f);
			footerRt.pivot = new Vector2(0.5f, 0f);
			footerRt.offsetMin = Vector2.zero;
			footerRt.offsetMax = new Vector2(0f, footerH);

			// ===== 交互 =====

			WorkshopUploadJob job = new WorkshopUploadJob();
			void ClearSelectedContent()
			{
				selectedMod = null;
				selectedPath = null;
				selectedLabel = null;
				picked.text = WorkshopPlatform.Text("未选择", "none");
			}

			void SyncSaveVersionVisibility()
			{
				saveVerSec.gameObject.SetActive(contentType == "save");
			}

			Bind(typeAddon, delegate
			{
				contentType = "addon";
				SetButtonColor(typeAddon, WorkshopUi.Primary); SetButtonColor(typeSave, WorkshopUi.Neutral); SetButtonColor(typeOther, WorkshopUi.Neutral);
				ClearSelectedContent();
				SyncSaveVersionVisibility();
				if (sim) { pickPathBtn.SetActive(true); pick.GetComponentInChildren<Text>().text = "选 ZIP"; }
				// 切换内容类型时，适配版本回到该类型的默认值（插件包→原版；存档/其他→星海版）
				bpVersions.Clear();
				bpVersions.Add(WorkshopBpVersion.DefaultFor(contentType));
				RepaintBpButtons(bpBtns, bpVersions);
			});
			Bind(typeSave, delegate
			{
				contentType = "save";
				SetButtonColor(typeSave, WorkshopUi.Primary); SetButtonColor(typeAddon, WorkshopUi.Neutral); SetButtonColor(typeOther, WorkshopUi.Neutral);
				ClearSelectedContent();
				SyncSaveVersionVisibility();
				if (sim) { pickPathBtn.SetActive(false); pick.GetComponentInChildren<Text>().text = "浏览…"; }
				bpVersions.Clear();
				bpVersions.Add(WorkshopBpVersion.DefaultFor(contentType));
				RepaintBpButtons(bpBtns, bpVersions);
			});
			Bind(typeOther, delegate
			{
				contentType = "other";
				SetButtonColor(typeOther, WorkshopUi.Primary); SetButtonColor(typeAddon, WorkshopUi.Neutral); SetButtonColor(typeSave, WorkshopUi.Neutral);
				ClearSelectedContent();
				SyncSaveVersionVisibility();
				if (sim) { pickPathBtn.SetActive(false); pick.GetComponentInChildren<Text>().text = "选 ZIP"; }
				bpVersions.Clear();
				bpVersions.Add(WorkshopBpVersion.DefaultFor(contentType));
				RepaintBpButtons(bpBtns, bpVersions);
			});

			for (int i = 0; i < versionBtns.Length; i++)
			{
				int captured = i;
				Bind(versionBtns[i], delegate
				{
					saveVersion = captured;
					for (int k = 0; k < versionBtns.Length; k++)
					{
						SetButtonColor(versionBtns[k], k == captured ? WorkshopUi.Primary : WorkshopUi.Neutral);
					}
					if (contentType == "save") ClearSelectedContent();
				});
			}
			RefreshVersionButtons(versionBtns, saveVersion);

			Bind(pick, delegate
			{
				if (contentType == "save")
				{
					ShowPicker(WorkshopPlatform.Text("选择存档（", "Pick a save (") + WorkshopStorage.Shorten(WorkshopStorage.SaveDirectory(VersionIndexToType(saveVersion))) + ")",
						WorkshopStorage.ListSaves(VersionIndexToType(saveVersion)), delegate (WorkshopStorage.Entry e)
						{
							selectedPath = e.Path;
							selectedLabel = e.Id;
							picked.text = e.Label + "  ·  " + WorkshopCatalog.HumanSize(e.Size);
							if (string.IsNullOrEmpty(nameInput.text)) nameInput.text = e.Label;
						});
				}
				else
				{
					// 其他：用系统文件管理器选一个 zip
					WorkshopPlatform.PickFile(WorkshopPlatform.Text("内容文件（zip）", "content file (zip)"), "*.zip", delegate (string path)
					{
						if (string.IsNullOrEmpty(path) || panel == null) return;
						selectedMod = null;
						selectedPath = path;
						selectedLabel = System.IO.Path.GetFileNameWithoutExtension(path);
						picked.text = selectedLabel;
						if (string.IsNullOrEmpty(nameInput.text)) nameInput.text = selectedLabel;
					}, keepForSubmission: true);
				}
			});
			Bind(pickPathBtn, delegate
			{
				if (sim)
				{
					ShowInstalledModPicker(mod =>
					{
						selectedMod = mod;
						selectedPath = null;
						selectedLabel = mod.DisplayName;
						picked.text = mod.DisplayName + " · " + mod.Version;
						nameInput.text = mod.DisplayName;
						versionInput.text = mod.Version;
						if (!string.IsNullOrWhiteSpace(mod.Manifest.author)) authorInput.text = mod.Manifest.author;
						string summary = mod.Manifest.description ?? "";
						uploadSummary[0] = summary.Substring(0, Math.Min(summary.Length, MaxSummaryChars));
						uploadSummaryBtn.GetComponentInChildren<Text>().text = SummaryPreview(uploadSummary[0]);
						msg.text = "";
					});
					return;
				}
				ShowPathInput(WorkshopPlatform.Text("内容文件路径（zip）", "content file path (zip)"), delegate (string path)
				{
					if (string.IsNullOrEmpty(path)) return;
					if (!System.IO.File.Exists(path)) { picked.text = WorkshopPlatform.Text("路径不存在", "path not found"); return; }
					selectedPath = path;
					selectedLabel = System.IO.Path.GetFileNameWithoutExtension(path);
					try { picked.text = path + "  ·  " + WorkshopCatalog.HumanSize(new System.IO.FileInfo(path).Length); }
					catch { picked.text = path; }
					if (string.IsNullOrEmpty(nameInput.text)) nameInput.text = selectedLabel;
				});
			});
			// 「当前存档」：直接用我现在正在编辑的存档 —— 先存盘（保证内容是最新的、完整的），再选中该文件。
			Bind(pickCurrentBtn, delegate
			{
				string level = WorkshopInstaller.CurrentLevelName();
				if (string.IsNullOrEmpty(level))
				{
					msg.text = WorkshopPlatform.Text("请先进入一个关卡（当前没有打开任何存档）", "enter a level first (no save is open)");
					return;
				}
				if (!WorkshopInstaller.SaveCurrentContraptionToDisk())
				{
					msg.text = WorkshopPlatform.Text("保存当前载具失败（可能还没开始建造）", "failed to save the current contraption");
					return;
				}
				int vt = WorkshopInstaller.CurrentVersionType();
				string path = WorkshopInstaller.ResolveSavePath(vt, level);
				if (!System.IO.File.Exists(path))
				{
					msg.text = WorkshopPlatform.Text("没有找到当前存档文件：", "current save file not found: ") + WorkshopStorage.Shorten(path);
					return;
				}

				// 自动切到「存档」类型 + 当前版本（否则会被当成插件包/其他打包）
				contentType = "save";
				selectedMod = null;
				SyncSaveVersionVisibility();
				if (sim) { pickPathBtn.SetActive(false); pick.GetComponentInChildren<Text>().text = "浏览…"; }
				SetButtonColor(typeAddon, WorkshopUi.Neutral);
				SetButtonColor(typeSave, WorkshopUi.Primary);
				SetButtonColor(typeOther, WorkshopUi.Neutral);
				bpVersions.Clear();
				bpVersions.Add(WorkshopBpVersion.DefaultFor("save"));
				RepaintBpButtons(bpBtns, bpVersions);
				saveVersion = CurrentVersionIndex();
				RefreshVersionButtons(versionBtns, saveVersion);

				selectedPath = path;
				selectedLabel = level;
				long size = 0;
				try { size = new System.IO.FileInfo(path).Length; } catch { }
				picked.text = level + "  ·  " + WorkshopCatalog.HumanSize(size) + WorkshopPlatform.Text("  ·  已同步到最新", "  ·  up to date");
				if (string.IsNullOrEmpty(nameInput.text)) nameInput.text = level;
				msg.text = "";
			});

			Bind(shotBtn, delegate
			{
				msg.text = WorkshopPlatform.Text("正在截图…", "Capturing…");
				StartCoroutine(WorkshopScreenshot.CapturePng(delegate (byte[] png)
				{
					coverPng = png;
					ShowPreview(coverPreview, coverPng);
					coverInfo.text = png != null ? WorkshopPlatform.Text("已截图", "captured") : WorkshopPlatform.Text("截图失败", "failed");
					msg.text = "";
				}));
			});
			Bind(coverFileBtn, delegate
			{
				WorkshopPlatform.PickFile(WorkshopPlatform.Text("封面图片（png/jpg）", "Cover image (png/jpg)"), "*.png;*.jpg;*.jpeg", delegate (string path)
				{
					if (string.IsNullOrEmpty(path)) return;
					coverPng = WorkshopScreenshot.FromFile(path, WorkshopScreenshot.MaxEdge);
					ShowPreview(coverPreview, coverPng);
					coverInfo.text = coverPng != null
						? WorkshopPlatform.Text("已载入封面", "cover loaded")
						: WorkshopPlatform.Text("载入失败（只支持 png / jpg）", "failed (png / jpg only)");
				});
			});
			Bind(coverPathBtn, delegate
			{
				ShowPathInput(WorkshopPlatform.Text("封面图片路径", "Cover image path"), delegate (string path)
				{
					coverPng = WorkshopScreenshot.FromFile(path, WorkshopScreenshot.MaxEdge);
					ShowPreview(coverPreview, coverPng);
					coverInfo.text = coverPng != null
						? WorkshopPlatform.Text("已载入封面", "cover loaded")
						: WorkshopPlatform.Text("载入失败（只支持 png / jpg）", "failed (png / jpg only)");
				});
			});
			Bind(noAvatarBtn, delegate
			{
				avatarPng = null;
				ShowPreview(avatarPreview, null);
				avatarInfo.text = WorkshopPlatform.Text("不使用头像", "no avatar");
			});
			Bind(avatarFileBtn, delegate
			{
				WorkshopPlatform.PickFile(WorkshopPlatform.Text("头像图片（png/jpg）", "Avatar image (png/jpg)"), "*.png;*.jpg;*.jpeg", delegate (string path)
				{
					if (string.IsNullOrEmpty(path)) return;
					string internalPath = WorkshopProfile.SetAvatarFromFile(path);   // 存进内部目录，长期复用
					if (internalPath == null) { avatarInfo.text = WorkshopPlatform.Text("保存头像失败", "save failed"); return; }
					avatarPng = WorkshopScreenshot.FromFile(internalPath, 512);
					ShowPreview(avatarPreview, avatarPng);
					avatarInfo.text = avatarPng != null ? WorkshopPlatform.Text("已载入头像（已存入内部目录）", "avatar loaded (saved locally)") : WorkshopPlatform.Text("载入失败", "failed");
				});
			});
			Bind(avatarPathBtn, delegate
			{
				ShowPathInput(WorkshopPlatform.Text("头像图片路径", "Avatar image path"), delegate (string path)
				{
					string internalPath = WorkshopProfile.SetAvatarFromFile(path);
					if (internalPath == null) { avatarInfo.text = WorkshopPlatform.Text("保存头像失败", "save failed"); return; }
					avatarPng = WorkshopScreenshot.FromFile(internalPath, 512);
					ShowPreview(avatarPreview, avatarPng);
					avatarInfo.text = avatarPng != null ? WorkshopPlatform.Text("已载入头像（已存入内部目录）", "avatar loaded (saved locally)") : WorkshopPlatform.Text("载入失败", "failed");
				});
			});
			Bind(useMyAvatar, delegate
			{
				string path = WorkshopProfile.AvatarPath;
				if (string.IsNullOrEmpty(path)) { msg.text = WorkshopPlatform.Text("还没有设置头像（先在「编辑我的资料」里设置）", "no avatar set (use Edit profile)"); return; }
				avatarPng = WorkshopScreenshot.FromFile(path, 512);
				ShowPreview(avatarPreview, avatarPng);
				avatarInfo.text = avatarPng != null ? WorkshopPlatform.Text("已用我的头像", "using my avatar") : WorkshopPlatform.Text("载入失败", "failed");
			});
			const float footerBtnH = 52f;
			const float footerBtnY = (footerH - footerBtnH) * 0.5f;
			GameObject goBtn = WorkshopUi.Button(footerRt, "UGo", WorkshopPlatform.Text("发布到工坊", "Publish"), WorkshopUi.Primary, delegate
			{
				if (m_busy) return;
				if (sim && (!WorkshopToken.HasToken(WorkshopPublishTarget.SimGitHub) || !WorkshopToken.HasToken(WorkshopPublishTarget.Bpsim)))
				{
					msg.text = WorkshopPlatform.Text("Sim 工坊需要已配置的 GitHub 和 Gitee 发布令牌。",
						"Sim Workshop requires the configured GitHub and Gitee publish tokens.");
					return;
				}
				if (!sim && !WorkshopToken.HasToken(publishTarget))
				{
					msg.text = WorkshopPlatform.Text("请先设置有本工坊仓库写入权限的 Gitee 令牌。", "Set a Gitee token with write access to this workshop.");
					return;
				}
				if (selectedMod == null && (string.IsNullOrEmpty(selectedPath) || !System.IO.File.Exists(selectedPath)))
				{
					msg.text = WorkshopPlatform.Text("请先点「浏览…」选择内容", "pick content first");
					return;
				}
				job.name = nameInput.text.Trim();
				job.author = authorInput.text.Trim();
				job.version = string.IsNullOrWhiteSpace(versionInput != null ? versionInput.text : null) ? "1.0.0" : versionInput.text.Trim();
				if (job.name.Length == 0 || job.author.Length == 0 || !WorkshopPublisher.IsValidVersion(job.version))
				{
					msg.text = WorkshopPlatform.Text("请填写作品名称、作者和有效版本号。", "Enter a name, an author and a valid version.");
					return;
				}
				job.summary = uploadSummary[0];
				job.coverPng = coverPng;
				// 头像没变就不再重复上传（复用上一次已上传的头像）
				bool avatarUnchanged = avatarPng == null || Sha256Hex(avatarPng) == WorkshopProfile.AvatarUploadedSha;
				// 头像策略（"缺了才补传"）：
				//  · 换了新头像 → 必须传（否则别人按 devId 复用到的还是旧头像）；
				//  · 没换、但仓库索引里**没有**我的任何头像 → 补传一份（否则这个包永远没有头像可显示）；
				//  · 没换、仓库里已有我的头像 → 不传（这次投稿靠 devId 复用那份，省流量）。
				bool hasAvatar = sim ? RepoHasMyAvatar(WorkshopPublishTarget.SimGitHub) && RepoHasMyAvatar(WorkshopPublishTarget.Bpsim)
					: RepoHasMyAvatar(publishTarget);
				bool needAvatar = avatarPng != null && (!avatarUnchanged || !hasAvatar);
				job.avatarPng = needAvatar ? avatarPng : null;
				job.id = WorkshopPublisher.AutoId(job.name);
				// id 必须与 zip 内 package.json 的 ID 一致（仓库契约 V9 会校验，否则索引工具直接拒绝）。
				// 所以非存档包一律以**包内 ID** 为准，读不到才退回按名字生成。
				if (contentType != "save" && !string.IsNullOrEmpty(selectedPath))
				{
					string zipId = WorkshopPublisher.ReadPackageId(selectedPath, requireModManifest: sim && contentType == "addon");
					if (!string.IsNullOrEmpty(zipId) && WorkshopPublisher.IsValidId(zipId)) job.id = zipId;
					else if (contentType == "addon")
					{
						msg.text = "Mod ZIP 需要包含有效的 Mod.xml 或 manifest.json。";
						return;
					}
				}
				job.zipFileName = job.id + "-" + job.version + ".zip";

				if (contentType == "save")
				{
					try
					{
						// 读存档用于上传：开了"配置分离"时把 .params 旁挂里的自定义参数并成第 7 列，
						// 保证上传出去的存档是完整的（自定义数值不丢）。
						var save = WorkshopSaveTransfer.Read(selectedPath);
						using (var data = new System.IO.MemoryStream(save.Bytes, writable: false))
							job.saveFormat = Bpsim.Parts.Schematics.DetectFormat(data).ToString().ToLowerInvariant();
						job.zipBytes = WorkshopPublisher.BuildSaveZip(job.id, job.name, job.author, job.version, selectedLabel, save.Bytes, save.Icons);
					}
					catch (Exception e) { msg.text = WorkshopPlatform.Text("读取存档失败: ", "read save failed: ") + e.Message; return; }
					job.contentType = "save";
					job.saveLevel = selectedLabel;
					job.saveVersion = VersionIndexToSuffix(saveVersion);
					if (job.zipBytes == null) { msg.text = WorkshopPlatform.Text("打包存档失败", "pack save failed"); return; }
				}
				else
				{
					try { job.zipBytes = selectedMod == null ? File.ReadAllBytes(selectedPath) : Bpsim.Mods.ModPackageStore.ExportZip(selectedMod); }
					catch (Exception e) { msg.text = WorkshopPlatform.Text("读取包体失败: ", "read failed: ") + e.Message; return; }
					if (selectedMod != null)
					{
						job.id = WorkshopPublisher.ReadPackageId(job.zipBytes) ?? selectedMod.Id;
						if (!WorkshopPublisher.IsValidId(job.id)) { msg.text = "Mod 清单的 ID 不符合工坊格式。"; return; }
						job.zipFileName = job.id + "-" + job.version + ".zip";
					}
					job.contentType = contentType;   // "addon" 或 "other"
				}

				job.bpVersion = WorkshopBpVersion.Join(bpVersions);
				job.publishTarget = publishTarget;
				string password = WorkshopDeleteAuth.Normalize(WorkshopProfile.ShortcutPassword);
				job.delete = password.Length == 0 ? null : WorkshopDeleteAuth.Create(password);
				m_busy = true;
				WorkshopService service = WorkshopService.Ensure();
				Action<string> progress = status =>
				{
					if (msg != null) msg.text = status;
					if (this != null) SetStatus(status);
				};
				Action<bool, string> done = (published, message) =>
				{
					if (this != null)
					{
						m_busy = false;
						SetStatus(message);
					}
					if (msg != null) msg.text = message;
					if (published || sim) service.LoadIndex(forceRemote: true);
				};
				service.Run(sim ? WorkshopPublisher.UploadSim(job, progress, done)
					: WorkshopPublisher.Upload(job, directToMaster: true, progress, done));
			});
			RectTransform gr = (RectTransform)goBtn.transform;
			gr.anchorMin = new Vector2(1f, 0f); gr.anchorMax = new Vector2(1f, 0f); gr.pivot = new Vector2(1f, 0f);
			gr.anchoredPosition = new Vector2(-padX, footerBtnY); gr.sizeDelta = new Vector2(240f, footerBtnH);

			if (sim)
			{
				Text destinations = WorkshopUi.Label(footerRt, "UDestinations",
					WorkshopPlatform.Text("发布至 GitHub 和 Gitee", "Publishes to GitHub and Gitee"), 19f, TextAnchor.MiddleLeft, WorkshopUi.TextDim);
				RectTransform drt = destinations.rectTransform;
				drt.anchorMin = Vector2.zero; drt.anchorMax = Vector2.zero; drt.pivot = Vector2.zero;
				drt.anchoredPosition = new Vector2(padX, footerBtnY); drt.sizeDelta = new Vector2(465f, footerBtnH);
			}
			else
			{
				GameObject tokenBtn = WorkshopUi.Button(footerRt, "UToken", WorkshopPlatform.Text("发布令牌", "Publish token"), WorkshopUi.Neutral, delegate
				{
					if (m_busy) return;
					ShowPathInput(WorkshopPlatform.Text("BPLE 工坊发布令牌", "BPLE Workshop publish token"), token =>
					{
						if (string.IsNullOrWhiteSpace(token)) return;
						try
						{
							WorkshopToken.Save(token, publishTarget);
							msg.text = WorkshopPlatform.Text("发布令牌已保存在本机。", "Publish token saved on this device.");
						}
						catch (System.IO.IOException)
						{
							msg.text = WorkshopPlatform.Text("无法保存发布令牌。", "Could not save the publish token.");
						}
					}, defaultText: WorkshopToken.GiteeAccessToken(publishTarget), secret: true);
				});
				RectTransform trt = (RectTransform)tokenBtn.transform;
				trt.anchorMin = Vector2.zero; trt.anchorMax = Vector2.zero; trt.pivot = Vector2.zero;
				trt.anchoredPosition = new Vector2(padX, footerBtnY); trt.sizeDelta = new Vector2(210f, footerBtnH);
			}

			GameObject cancelBtn = WorkshopUi.Button(footerRt, "UCancel", WorkshopPlatform.Text("取消", "Cancel"), WorkshopUi.Neutral, CloseModal);
			RectTransform cbr = (RectTransform)cancelBtn.transform;
			cbr.anchorMin = new Vector2(1f, 0f); cbr.anchorMax = new Vector2(1f, 0f); cbr.pivot = new Vector2(1f, 0f);
			cbr.anchoredPosition = new Vector2(-(padX + 240f + 14f), footerBtnY); cbr.sizeDelta = new Vector2(180f, footerBtnH);
		}

		private void ShowInstalledModPicker(Action<Bpsim.Mods.ModPackage> select)
		{
			var packages = new Dictionary<string, Bpsim.Mods.ModPackage>(StringComparer.OrdinalIgnoreCase);
			var entries = new List<WorkshopStorage.Entry>();
			foreach (var mod in Bpsim.Mods.ModManager.Ensure().Packages)
			{
				if (mod.Source == Bpsim.Mods.ModSource.BuiltIn || !Directory.Exists(mod.Directory)) continue;
				packages[mod.Id] = mod;
				entries.Add(new WorkshopStorage.Entry { Id = mod.Id, Path = mod.Directory, Size = -1, Label = mod.DisplayName + " · " + mod.Version });
			}
			ShowPicker("选择已安装的 Mod", entries, entry => select(packages[entry.Id]));
		}

		/// <summary>当前游戏版本 → 存档选择器索引（0=原版 1=O 2=A 3=B）。</summary>
		private static int CurrentVersionIndex() => WorkshopPlatform.VersionType;

		private static string Sha256Hex(byte[] bytes)
		{
			try
			{
				using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
				{
					byte[] hash = sha.ComputeHash(bytes);
					System.Text.StringBuilder sb = new System.Text.StringBuilder(hash.Length * 2);
					for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
					return sb.ToString();
				}
			}
			catch
			{
				return "";
			}
		}

		private static int VersionIndexToType(int index) => index;

		private static string VersionIndexToSuffix(int index) => WorkshopPlatform.VersionSuffix(index);

		private void RefreshVersionButtons(GameObject[] buttons, int active)
		{
			for (int i = 0; i < buttons.Length; i++)
			{
				SetButtonColor(buttons[i], i == active ? WorkshopUi.Primary : WorkshopUi.Neutral);
			}
		}

		private void ShowPicker(string title, List<WorkshopStorage.Entry> entries, Action<WorkshopStorage.Entry> onPick)
		{
			// 嵌套弹窗：不要关掉父弹窗（栈顶是上传弹窗）
			RectTransform panel = OpenModal(900f, 700f, title);

			if (entries.Count == 0)
			{
				Text empty = WorkshopUi.Label(panel, "Empty", WorkshopPlatform.Text("该目录下没有可选项", "nothing here"), 22f, TextAnchor.MiddleCenter, WorkshopUi.TextDim);
				WorkshopUi.Stretch(empty.rectTransform, 24f, 90f, 24f, 90f);
			}

			Image listBg = WorkshopUi.PanelImage(panel, "PickList", new Color(0f, 0f, 0f, 0.28f), 14);
			RectTransform lb = listBg.rectTransform;
			lb.anchorMin = Vector2.zero; lb.anchorMax = Vector2.one;
			lb.offsetMin = new Vector2(20f, 92f); lb.offsetMax = new Vector2(-20f, -80f);
			listBg.gameObject.AddComponent<RectMask2D>();
			WorkshopScrollArea scroll = listBg.gameObject.AddComponent<WorkshopScrollArea>();
			scroll.PixelsPerStep = 66f;

			RectTransform content = WorkshopUi.Rect(listBg.transform, "Content");
			content.anchorMin = new Vector2(0f, 1f); content.anchorMax = new Vector2(1f, 1f); content.pivot = new Vector2(0.5f, 1f);
			content.offsetMin = Vector2.zero; content.offsetMax = Vector2.zero;

			int row = 0;
			int total = entries.Count;
			scroll.OnStep = delegate (int steps)
			{
				row = Mathf.Clamp(row + steps, 0, Mathf.Max(0, total - 1));
				content.anchoredPosition = new Vector2(0f, row * 66f);
			};

			float y = 0f;
			for (int i = 0; i < entries.Count; i++)
			{
				WorkshopStorage.Entry entry = entries[i];
				GameObject b = WorkshopUi.Button(content, "Pick" + i,
					entry.Label + (entry.Size < 0 ? "" : ("   (" + WorkshopCatalog.HumanSize(entry.Size) + ")")),
					(i % 2 == 0) ? WorkshopUi.RowA : WorkshopUi.RowB, delegate
					{
						if (onPick != null) onPick(entry);
						CloseModal();
					});
				RectTransform rt = (RectTransform)b.transform;
				rt.anchorMin = new Vector2(0f, 1f); rt.anchorMax = new Vector2(1f, 1f); rt.pivot = new Vector2(0.5f, 1f);
				rt.offsetMin = new Vector2(6f, -(y + 58f)); rt.offsetMax = new Vector2(-6f, -y);
				Text t = b.GetComponentInChildren<Text>();
				if (t != null) t.alignment = TextAnchor.MiddleLeft;
				y += 66f;
			}

			content.sizeDelta = new Vector2(0f, Mathf.Max(y, 1f));

			GameObject cancel = WorkshopUi.Button(panel, "PickCancel", WorkshopPlatform.Text("取消", "Cancel"), WorkshopUi.Neutral, CloseModal);
			RectTransform cr = (RectTransform)cancel.transform;
			cr.anchorMin = new Vector2(1f, 0f); cr.anchorMax = new Vector2(1f, 0f); cr.pivot = new Vector2(1f, 0f);
			cr.anchoredPosition = new Vector2(-24f, 20f); cr.sizeDelta = new Vector2(200f, WorkshopUi.ButtonHeight);
		}

		private void ShowPathInput(string title, Action<string> onOk, string defaultText = null, bool secret = false)
		{
			// 嵌套弹窗：不要关掉父弹窗
			RectTransform panel = OpenModal(900f, 340f, title);
			InputField input = WorkshopUi.Input(panel, "Path", secret
				? WorkshopPlatform.Text("仅保存在本机", "stored on this device")
				: WorkshopPlatform.Text("完整文件路径", "full file path"), false);
			if (secret) input.contentType = InputField.ContentType.Password;
			RectTransform ir = (RectTransform)input.transform;
			ir.anchorMin = new Vector2(0f, 1f); ir.anchorMax = new Vector2(1f, 1f); ir.pivot = new Vector2(0.5f, 1f);
			ir.offsetMin = new Vector2(24f, -160f); ir.offsetMax = new Vector2(-24f, -100f);
			if (!string.IsNullOrEmpty(defaultText))
			{
				// 预填一个"能直接用"的路径（默认导出到数据目录下的 Downloads）。
				input.text = defaultText;
				input.caretPosition = defaultText.Length;
			}

			GameObject ok = WorkshopUi.Button(panel, "PathOk", WorkshopPlatform.Text("确定", "OK"), WorkshopUi.Primary, delegate
			{
				string path = input != null ? input.text : null;
				CloseModal();
				if (onOk != null) onOk(path);
			});
			RectTransform okr = (RectTransform)ok.transform;
			okr.anchorMin = new Vector2(1f, 0f); okr.anchorMax = new Vector2(1f, 0f); okr.pivot = new Vector2(1f, 0f);
			okr.anchoredPosition = new Vector2(-24f, 22f); okr.sizeDelta = new Vector2(200f, WorkshopUi.ButtonHeight);

			GameObject cancel = WorkshopUi.Button(panel, "PathCancel", WorkshopPlatform.Text("取消", "Cancel"), WorkshopUi.Neutral, CloseModal);
			RectTransform cr = (RectTransform)cancel.transform;
			cr.anchorMin = new Vector2(1f, 0f); cr.anchorMax = new Vector2(1f, 0f); cr.pivot = new Vector2(1f, 0f);
			cr.anchoredPosition = new Vector2(-240f, 22f); cr.sizeDelta = new Vector2(200f, WorkshopUi.ButtonHeight);
		}

		private static void SetButtonColor(GameObject go, Color color)
		{
			if (go == null) return;
			Image img = go.GetComponent<Image>();
			if (img != null) img.color = color;
		}

		private static void SetTabColors(GameObject active, GameObject inactive)
		{
			SetButtonColor(active, WorkshopUi.Primary);
			SetButtonColor(inactive, WorkshopUi.Neutral);
		}

		private static void Bind(GameObject go, UnityEngine.Events.UnityAction action)
		{
			if (go == null) return;
			UButton b = go.GetComponent<UButton>();
			if (b != null && action != null) b.onClick.AddListener(action);
		}

		private static void PlaceAt(GameObject go, float x0, float x1, float top, float height)
		{
			if (go == null) return;
			RectTransform rt = (RectTransform)go.transform;
			rt.anchorMin = new Vector2(x0, 1f);
			rt.anchorMax = new Vector2(x1, 1f);
			rt.pivot = new Vector2(0.5f, 1f);
			rt.offsetMin = new Vector2(0f, -(top + height));
			rt.offsetMax = new Vector2(0f, -top);
		}

		private static void PlacePx(RectTransform rt, float left, float top, float width, float height)
		{
			if (rt == null) return;
			rt.anchorMin = new Vector2(0f, 1f);
			rt.anchorMax = new Vector2(0f, 1f);
			rt.pivot = new Vector2(0f, 1f);
			rt.anchoredPosition = new Vector2(left, -top);
			rt.sizeDelta = new Vector2(width, height);
		}

		private static void PlaceLabel(Text label, float x, float top, float height)
		{
			if (label == null) return;
			RectTransform rt = label.rectTransform;
			rt.anchorMin = new Vector2(0f, 1f); rt.anchorMax = new Vector2(0f, 1f); rt.pivot = new Vector2(0f, 1f);
			rt.anchoredPosition = new Vector2(x, -top); rt.sizeDelta = new Vector2(200f, height);
		}

		private static void PlaceField(InputField field, float left, float right, float x, float top, float height)
		{
			if (field == null) return;
			PlaceField(field.gameObject, left, right, x, top, height);
		}

		private static void PlaceField(GameObject go, float left, float right, float x, float top, float height)
		{
			if (go == null) return;
			RectTransform rt = (RectTransform)go.transform;
			rt.anchorMin = new Vector2(0f, 1f); rt.anchorMax = new Vector2(right, 1f); rt.pivot = new Vector2(0.5f, 1f);
			rt.offsetMin = new Vector2(left, -(top + height)); rt.offsetMax = new Vector2(-x, -top);
		}

		// ================= 弹窗基础设施 =================

		private RectTransform OpenModal(float width, float height, string title)
		{
			GameObject root = WorkshopUi.Node(transform, "Modal");
			Image dim = root.AddComponent<Image>();
			dim.color = Dim;
			dim.raycastTarget = true;
			WorkshopUi.Stretch((RectTransform)root.transform, 0f, 0f, 0f, 0f);

			Image panel = WorkshopUi.PanelImage(root.transform, "Panel", WorkshopUi.Panel, 0);
			RectTransform pr = panel.rectTransform;
			pr.anchorMin = new Vector2(0.5f, 0.5f);
			pr.anchorMax = new Vector2(0.5f, 0.5f);
			pr.pivot = new Vector2(0.5f, 0.5f);
			pr.anchoredPosition = Vector2.zero;
			pr.sizeDelta = new Vector2(width, height);
			Rect window = ((RectTransform)transform).rect;
			if (window.width > 0f && window.height > 0f)
			{
				float scale = Mathf.Min(1f, (window.width - 24f) / width, (window.height - 24f) / height);
				pr.localScale = Vector3.one * scale;
			}

			Text titleText = WorkshopUi.Label(panel.transform, "MTitle", title, 26f, TextAnchor.MiddleLeft, WorkshopUi.Text);
			WorkshopUi.Fit(titleText, 16, 26);   // 包名很长时标题自动缩小，不再溢出标题栏
			RectTransform tr = titleText.rectTransform;
			tr.anchorMin = new Vector2(0f, 1f); tr.anchorMax = new Vector2(1f, 1f); tr.pivot = new Vector2(0.5f, 1f);
			tr.offsetMin = new Vector2(24f, -70f); tr.offsetMax = new Vector2(-24f, -18f);

			root.transform.SetAsLastSibling();
			m_modalStack.Add(root);
			return pr;
		}

		/// <summary>关闭最上层弹窗（嵌套时：选择器/路径输入关闭后，父弹窗仍在）。</summary>
		private void CloseModal()
		{
			if (m_modalStack.Count == 0) return;
			int last = m_modalStack.Count - 1;
			GameObject top = m_modalStack[last];
			m_modalStack.RemoveAt(last);
			if (top != null) UnityEngine.Object.Destroy(top);
		}

		/// <summary>关闭全部弹窗（顶层弹窗互相替换时用）。</summary>
		private void CloseAllModals()
		{
			for (int i = 0; i < m_modalStack.Count; i++)
			{
				if (m_modalStack[i] != null) UnityEngine.Object.Destroy(m_modalStack[i]);
			}
			m_modalStack.Clear();
		}

		// ================= 状态 / 图片 =================

		private void SetStatus(string text)
		{
			// 记住并"粘住"这条消息若干秒：否则 UploadFlow/删除 之类的收尾消息会被
			// 紧接着的 Rebuild → UpdateStatus 立刻覆盖成"N 个内容 · 在线 …"，
			// 于是"上架写索引失败"这类关键错误用户根本看不见（本次 aicpu0516_9225 就是没看到错误）。
			if (!string.IsNullOrEmpty(text))
			{
				m_statusSticky = text;
				m_statusStickyUntil = Time.unscaledTime + 12f;
			}
			if (m_status != null) m_status.text = text;
		}

		private void UpdateStatus()
		{
			if (m_status == null) return;
			// 刚发生过的操作结果先留着（见 SetStatus 的说明），别被索引信息立刻覆盖
			if (!string.IsNullOrEmpty(m_statusSticky) && m_statusStickyUntil > Time.unscaledTime)
			{
				m_status.text = m_statusSticky;
				return;
			}
			WorkshopService svc = WorkshopService.Ensure();
			if (svc.Loading) { m_status.text = WorkshopPlatform.Text("正在获取索引…", "Loading index…"); return; }
			WorkshopIndex catalog = svc.GetCatalog(SimCatalog, out bool fromCache, out string error);
			if (catalog == null)
			{
				m_status.text = WorkshopPlatform.Text("当前工坊索引不可用", "Workshop index unavailable")
					+ (string.IsNullOrEmpty(error) ? "" : " · " + error);
				return;
			}
			string src = fromCache ? WorkshopPlatform.Text("缓存", "cache") : WorkshopPlatform.Text("在线", "online");
			m_status.text = catalog.packs.Count + WorkshopPlatform.Text(" 个内容 · ", " items · ") + src;
		}

		/// <summary>用缓存的 pack.json 把索引里缺的字段（类型 / 适配版本 / 存档信息）补上。</summary>
		private static void ApplyPackMeta(WorkshopPack p)
		{
			if (p == null) return;
			WorkshopPack meta = WorkshopPackMetaStore.Get(p.id, p.version);
			if (meta == null) return;
			if (string.IsNullOrEmpty(p.contentType) && !string.IsNullOrEmpty(meta.contentType)) p.contentType = meta.contentType;
			if (string.IsNullOrEmpty(p.bpVersion) && !string.IsNullOrEmpty(meta.bpVersion)) p.bpVersion = meta.bpVersion;
			if (p.save == null && meta.save != null) p.save = meta.save;
		}

		/// <summary>取这些包的 pack.json（几百字节）并把类型/存档信息补上，取完重画一次。</summary>
		private IEnumerator FetchPackMetaRoutine(List<WorkshopPack> need)
		{
			bool gotAny = false;
			for (int i = 0; i < need.Count; i++)
			{
				WorkshopPack p = need[i];
				if (p == null) continue;
				string root = p.CatalogRoot ?? WorkshopEndpoints.GiteeDefaultRoot;
				string url = root + "cache/" + Uri.EscapeDataString(p.id) + "/" + Uri.EscapeDataString(p.version ?? "") + "/pack.json?t=" + DateTime.UtcNow.Ticks;
				string text = null;
				yield return WorkshopService.Fetch(url, delegate (string t) { text = t; }, null);
				if (string.IsNullOrEmpty(text)) continue;
				WorkshopPackMetaStore.Put(p.id, p.version, text);
				gotAny = true;
			}
			if (gotAny && gameObject.activeInHierarchy) Rebuild();
		}

		/// <summary>取开发者头像地址：优先本包 avatarUrl；否则按 devId 找同作者别的包的头像复用。</summary>
		private string ResolveAvatarUrl(WorkshopPack p)
		{
			if (p == null) return null;
			if (!string.IsNullOrEmpty(p.avatarUrl)) return p.avatarUrl;
			if (string.IsNullOrEmpty(p.devId)) return null;

			WorkshopIndex idx = WorkshopService.Instance != null ? WorkshopService.Instance.Index : null;
			if (idx == null || idx.packs == null) return null;
			for (int i = 0; i < idx.packs.Count; i++)
			{
				WorkshopPack q = idx.packs[i];
				if (q == null || q == p) continue;
				if (q.devId == p.devId && !string.IsNullOrEmpty(q.avatarUrl)) return q.avatarUrl;
			}
			return null;
		}

		/// <summary>
		/// 给一个头像位填图：优先用远端头像 URL；没有的话，如果是**自己**的投稿就用本机头像兜底
		/// （因为"头像不重复上传"会让后续投稿本身不带头像文件，索引里也就没有 avatarUrl）。
		/// </summary>
		private void FillAvatar(WorkshopPack p, Image target)
		{
			if (target == null) return;
			string url = ResolveAvatarUrl(p);
			if (!string.IsNullOrEmpty(url))
			{
				StartCoroutine(LoadInto(url, target));
				return;
			}
			Texture2D local = LocalAvatarFor(p);
			if (local != null) Apply(target, local);
		}

		/// <summary>本机头像兜底：仅当这个包是我自己的（devId 一致）才用。</summary>
		private static Texture2D LocalAvatarFor(WorkshopPack p)
		{
			if (p == null) return null;
			string mine = WorkshopProfile.DevId;
			if (string.IsNullOrEmpty(mine) || p.devId != mine) return null;
			return WorkshopProfile.GetAvatarTexture();
		}

		/// <summary>仓库索引里是否已经有「我」的头像（决定投稿时要不要再传一份 —— "缺了才补传"）。</summary>
		private static bool RepoHasMyAvatar(WorkshopPublishTarget target)
		{
			string mine = WorkshopProfile.DevId;
			if (string.IsNullOrEmpty(mine)) return false;
			WorkshopIndex idx = WorkshopService.Instance != null ? WorkshopService.Instance.Index : null;
			if (idx == null || idx.packs == null) return false;
			for (int i = 0; i < idx.packs.Count; i++)
			{
				WorkshopPack q = idx.packs[i];
				if (q != null && q.FromBpssCatalog == (target == WorkshopPublishTarget.Bple)
					&& q.FromSimGitHub == (target == WorkshopPublishTarget.SimGitHub)
					&& q.devId == mine && !string.IsNullOrEmpty(q.avatarUrl)) return true;
			}
			return false;
		}

		private const string ImagePlaceholderName = "ImagePlaceholder";

		private static void AddImagePlaceholder(Image target, string label, int fontSize)
		{
			Text placeholder = WorkshopUi.Label(target.transform, ImagePlaceholderName, label, fontSize,
				TextAnchor.MiddleCenter, WorkshopUi.TextDim);
			WorkshopUi.Stretch(placeholder.rectTransform, 2f, 2f, 2f, 2f);
			WorkshopUi.Fit(placeholder, 8, fontSize);
		}

		/// <summary>把选好的图片字节直接预览出来（封面/头像用）。传 null 恢复空占位。</summary>
		private static void ShowPreview(Image target, byte[] png)
		{
			if (target == null) return;
			if (png == null || png.Length == 0)
			{
				if (target.sprite != null && target.sprite.name == "WorkshopPreview") Destroy(target.sprite);
				target.sprite = WorkshopUi.Rounded(8);
				target.type = Image.Type.Sliced;
				target.preserveAspect = false;
				target.color = new Color(1f, 1f, 1f, 0.08f);
				target.transform.Find(ImagePlaceholderName)?.gameObject.SetActive(true);
				return;
			}
			try
			{
				Texture2D tex = new Texture2D(2, 2);
				if (!tex.LoadImage(png)) { UnityEngine.Object.Destroy(tex); return; }
				Apply(target, tex);
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Workshop] 预览失败: " + e.Message);
			}
		}

		private IEnumerator LoadInto(string url, Image target)
		{
			Texture2D tex;
			if (m_texCache.TryGetValue(url, out tex) && tex != null)
			{
				Apply(target, tex);
				yield break;
			}

			string key = Sha256Hex(Encoding.UTF8.GetBytes(url));
			string cached = Path.Combine(WorkshopPaths.IconCacheDir, key + ".png");
			if (File.Exists(cached))
			{
				tex = new Texture2D(2, 2);
				try
				{
					if (tex.LoadImage(File.ReadAllBytes(cached), markNonReadable: true))
					{
						m_texCache[url] = tex;
						Apply(target, tex);
						yield break;
					}
				}
				catch (IOException) { }
				Destroy(tex);
			}

			using (UnityWebRequest req = UnityWebRequestTexture.GetTexture(url))
			{
				req.timeout = 30;
				yield return req.SendWebRequest();
				if (req.result != UnityWebRequest.Result.Success) yield break;
				tex = DownloadHandlerTexture.GetContent(req);
				if (tex != null)
				{
					try { File.WriteAllBytes(cached, tex.EncodeToPNG()); }
					catch (IOException) { }
				}
			}

			if (tex == null) yield break;
			m_texCache[url] = tex;
			if (target != null) Apply(target, tex);
		}

		private static void Apply(Image target, Texture2D tex)
		{
			if (target == null || tex == null) return;
			try
			{
				UnityEngine.Sprite sprite = UnityEngine.Sprite.Create(
					tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f);
				if (target.sprite != null && target.sprite.name == "WorkshopPreview")
					Destroy(target.sprite);
				sprite.name = "WorkshopPreview";
				target.sprite = sprite;
				target.type = Image.Type.Simple;
				target.preserveAspect = true;
				target.color = Color.white;
				target.transform.Find(ImagePlaceholderName)?.gameObject.SetActive(false);
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Workshop] 封面显示失败: " + e.Message);
			}
		}
	}
}
