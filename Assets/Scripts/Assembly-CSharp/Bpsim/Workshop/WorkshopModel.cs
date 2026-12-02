using System;
using System.Collections.Generic;

namespace Bpsim.Workshop
{
	/// <summary>工坊索引（= 仓库的 index.json）。客户端只读它，不读 cache/、不读 pack.json。</summary>
	[Serializable]
	public class WorkshopIndex
	{
		public int schema;
		public string generatedAt;
		public string baseUrl;
		public string generator;
		public List<WorkshopPack> packs = new List<WorkshopPack>();
	}

	/// <summary>索引里的一个内容包（= index.json 的 packs[] 条目）。</summary>
	[Serializable]
	public class WorkshopPack
	{
		public string id;
		public string name;
		public string author;          // 开发者名称（对应 zip 内 package.json 的 Developer）
		public string version;
		public string summary;
		public string url;             // 主下载地址
		public List<string> mirrors = new List<string>();  // 备用下载地址，按序尝试
		public long size;
		public string sha256;          // 必须非空且校验；为空 / 不符一律拒绝安装
		public bool affectsSimulation = true;
		public bool multiplayerSafe;
		public bool requiresScript;

		public string contentType;     // "addon"（默认）| "save"
		public string bpVersion;       // 适配的 BP 版本：bple(新创原版) / bpss(星海版) / bprc(RC版) / bpir(塔菲版)
		public string cover;           // 封面文件名（仓库内）
		public string coverUrl;        // 封面绝对地址（wpctl index 生成）
		public string avatarUrl;       // 开发者头像绝对地址（wpctl index 生成）
		public string devId;           // 开发者 ID（十进制数字串；由作者密码派生，可搜索定位开发者）
		public string componentCode;   // 组件码（由 wpctl index 生成；sha256(内容哈希) 前 6 位十六进制转十进制）
		public string packFilePath;    // 仓库内的包体路径（老格式索引会写，如 cache/<id>/<version>/<id>-<version>.zip）
		public string file;            // pack.json 里的包体文件名（如 <id>-<version>.zip；索引里没有，仅 pack.json）
		public List<string> tags;      // 标签（别人写的索引可能带；客户端不显示）
		[NonSerialized] public bool notIndexed;   // 本地状态：仅存在于本机记录、尚未进入索引（"待合并"）
		public WorkshopDeleteCred delete;   // 删除凭据（存在即受密码保护）
		public WorkshopSaveInfo save;       // 存档信息（contentType=="save" 时）

		// 本地瞬时状态（不进 JSON，仅内存）
		[NonSerialized] public WorkshopInstallState state = WorkshopInstallState.None;
		[NonSerialized] internal bool FromBpssCatalog;
		[NonSerialized] internal bool FromSimGitHub;
		[NonSerialized] internal string CatalogRoot;

		/// <summary>
		/// 是否存档包：显式 contentType=="save"，或索引里带了 save 信息（兼容旧索引没写 contentType 的情况）。
		/// </summary>
		public bool IsSave
		{
			get
			{
				if (string.Equals(contentType, "save", StringComparison.OrdinalIgnoreCase)) return true;
				return save != null && !string.IsNullOrEmpty(save.level);
			}
		}

		/// <summary>是否 addon 包：必须**显式**声明 contentType=="addon"。旧的/他人未标注类型的包一律不算 addon（归入"其他"）。</summary>
		public bool IsAddon
		{
			get { return string.Equals(contentType, "addon", StringComparison.OrdinalIgnoreCase); }
		}

		/// <summary>是否"其他"（既非存档也非显式 addon）。</summary>
		public bool IsOther
		{
			get { return !IsSave && !IsAddon; }
		}
	}

	/// <summary>
	/// 内容适配的 BP 版本（当前有四个：新创原版 / 星海版 / RC版 / 塔菲版）。
	/// 存档、其他 默认「星海版」；插件包默认「新创原版」——上传时都可改。
	/// </summary>
	public static class WorkshopBpVersion
	{
		public const string Bple = "bple";   // 新创原版（BPLE）
		public const string Bpss = "bpss";   // 星海版（BPSS）
		public const string Bprc = "bprc";   // RC 版（BPRC）
		public const string Bpir = "bpir";   // 塔菲版（BPIR）

		public static readonly string[] All = { Bple, Bpss, Bprc, Bpir };

		/// <summary>按钮/标签上的短名。</summary>
		public static string Label(string code)
		{
			switch ((code ?? "").ToLowerInvariant())
			{
				case Bple: return WorkshopPlatform.Text("原版", "BPLE");
				case Bpss: return WorkshopPlatform.Text("星海", "BPSS");
				case Bprc: return WorkshopPlatform.Text("RC版", "BPRC");
				case Bpir: return WorkshopPlatform.Text("塔菲", "BPIR");
				default: return WorkshopPlatform.Text("未标注", "n/a");
			}
		}

		/// <summary>带前缀的完整名（详情里显示）。</summary>
		public static string FullLabel(string code)
		{
			switch ((code ?? "").ToLowerInvariant())
			{
				case Bple: return WorkshopPlatform.Text("新创原版 BPLE", "BPLE (original)");
				case Bpss: return WorkshopPlatform.Text("星海版 BPSS", "BPSS (StarSea)");
				case Bprc: return WorkshopPlatform.Text("RC 版 BPRC", "BPRC (RC)");
				case Bpir: return WorkshopPlatform.Text("塔菲版 BPIR", "BPIR (Tafi)");
				default: return WorkshopPlatform.Text("未标注", "n/a");
			}
		}

		/// <summary>上传时的默认值：插件包→新创原版；存档/其他→星海版。</summary>
		public static string DefaultFor(string contentType)
		{
			return string.Equals(contentType, "addon", StringComparison.OrdinalIgnoreCase) ? Bple : Bpss;
		}

		public static bool IsValid(string code)
		{
			if (string.IsNullOrEmpty(code)) return true;   // 允许空（未标注）
			string c = code.ToLowerInvariant();
			for (int i = 0; i < All.Length; i++) if (All[i] == c) return true;
			return false;
		}

		// ===== 多选支持（字段里存逗号分隔，例如 "bple,bpss"；空=未标注）=====

		/// <summary>把字段值拆成版本列表（去空、去重、按 All 顺序）。</summary>
		public static List<string> Split(string code)
		{
			List<string> list = new List<string>();
			if (string.IsNullOrEmpty(code)) return list;
			string[] parts = code.Split(',');
			for (int i = 0; i < parts.Length; i++)
			{
				string c = (parts[i] ?? "").Trim().ToLowerInvariant();
				if (!IsValid(c) || c.Length == 0) continue;
				if (!list.Contains(c)) list.Add(c);
			}
			// 按固定顺序排列，保证存进去的字符串稳定
			List<string> ordered = new List<string>();
			for (int i = 0; i < All.Length; i++) if (list.Contains(All[i])) ordered.Add(All[i]);
			return ordered;
		}

		/// <summary>版本列表 → 字段值（逗号分隔；空列表得到空串=未标注）。</summary>
		public static string Join(List<string> codes)
		{
			List<string> list = new List<string>();
			if (codes != null)
			{
				for (int i = 0; i < All.Length; i++) if (codes.Contains(All[i])) list.Add(All[i]);
			}
			return string.Join(",", list.ToArray());
		}

		/// <summary>该字段值里是否包含某个版本。</summary>
		public static bool Contains(string code, string value)
		{
			if (string.IsNullOrEmpty(value)) return false;
			return Split(code).Contains(value.ToLowerInvariant());
		}

		/// <summary>整个字段值是否合法（每个逗号分隔项都要合法）。</summary>
		public static bool IsValidSet(string code)
		{
			if (string.IsNullOrEmpty(code)) return true;
			string[] parts = code.Split(',');
			for (int i = 0; i < parts.Length; i++)
			{
				string c = (parts[i] ?? "").Trim();
				if (c.Length == 0) continue;
				if (!IsValid(c)) return false;
			}
			return true;
		}

		/// <summary>多选版本的短标签，用于列表/详情：如「星海/原版」；空=未标注。</summary>
		public static string SetLabel(string code)
		{
			List<string> list = Split(code);
			if (list.Count == 0) return Label("");
			string s = "";
			for (int i = 0; i < list.Count; i++)
			{
				if (i > 0) s += "/";
				s += Label(list[i]);
			}
			return s;
		}
	}

	/// <summary>存档信息（index.json 的 save 字段，contentType=="save" 时）。</summary>
	[Serializable]
	public class WorkshopSaveInfo
	{
		public string version;   // ""=原版 / O / A / B
		public string level;     // 目标关卡名
		public string format;    // csv
	}

	/// <summary>删除凭据：PBKDF2-HMAC-SHA256 派生（见 WorkshopDeleteAuth）。</summary>
	[Serializable]
	public class WorkshopDeleteCred
	{
		public string algo = "pbkdf2-sha256";
		public int iterations = 100000;
		public string salt;
		public string hash;
	}

	public enum WorkshopInstallState
	{
		None = 0,
		Installed = 1,
		UpdateAvailable = 2
	}
}
