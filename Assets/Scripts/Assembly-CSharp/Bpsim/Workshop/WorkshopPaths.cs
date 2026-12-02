using System.IO;

namespace Bpsim.Workshop
{
	/// <summary>
	/// 创意工坊的本地路径（全部位于应用数据目录之下，打包成软件后依然可用）。
	/// 注意：本地根目录用 WorkshopPlatform.DataPath（= Documents/&lt;Application.productName&gt;），
	/// 不要硬编码仓库文档里的 "新创Unity"（那是另一个工程的产品名）。
	/// </summary>
	public static class WorkshopPaths
	{
		/// <summary>工坊私有根目录：&lt;数据目录&gt;/Workshop。</summary>
		public static string Root { get { return Path.Combine(WorkshopPlatform.DataPath, "Workshop"); } }

		/// <summary>本地缓存目录（索引、图标）。</summary>
		public static string CacheDir { get { return Path.Combine(Root, "cache"); } }

		/// <summary>index.json 的本地缓存（离线可用 / 优先读取）。</summary>
		public static string IndexCachePath { get { return Path.Combine(CacheDir, "bpsim-workshop-index.json"); } }
		internal static string BpssIndexCachePath => Path.Combine(CacheDir, "bpss-workshop-index.json");
		internal static string GitHubIndexCachePath => Path.Combine(CacheDir, "sim-github-workshop-index.json");

		/// <summary>封面 / 头像的本地缓存目录。</summary>
		public static string IconCacheDir { get { return Path.Combine(CacheDir, "icons"); } }

		/// <summary>打包 / 截图的临时目录。</summary>
		public static string TmpDir { get { return Path.Combine(Root, "tmp"); } }

		/// <summary>下载目录。**绝不能是 Addons/**（INAddonManager 会拒绝从该目录导入）。</summary>
		public static string DownloadsDir { get { return Path.Combine(WorkshopPlatform.DataPath, "Downloads"); } }

		/// <summary>
		/// 存档暂存目录：下载的存档原样保存在这里（**永不被游戏改写**），
		/// 进入关卡后由「导入」把它复制到 contraptions 目录；可以反复导入，始终是最初下载的那份。
		/// </summary>
		public static string StagedDir { get { return Path.Combine(Root, "staged"); } }

		/// <summary>暂存记录（id → 关卡/版本/暂存路径）。</summary>
		public static string StagedPath { get { return Path.Combine(SettingsDir, "WorkshopStaged.json"); } }

		/// <summary>镜像配置：&lt;数据目录&gt;/mirror.json。</summary>
		public static string MirrorConfigPath { get { return Path.Combine(WorkshopPlatform.DataPath, "mirror.json"); } }

		public static string SettingsDir { get { return WorkshopPlatform.SettingsPath; } }

		/// <summary>已安装记录。</summary>
		public static string InstalledPath { get { return Path.Combine(SettingsDir, "WorkshopInstalled.json"); } }

		/// <summary>本机上传过的包（用于在列表里标「我的」）。</summary>
		public static string MinePath { get { return Path.Combine(SettingsDir, "WorkshopMine.json"); } }

		/// <summary>快捷密码表（只存派生 hash，不含明文）。</summary>
		public static string ShortcutPasswordPath { get { return Path.Combine(SettingsDir, "WorkshopShortcut.json"); } }

		public static void EnsureDirs()
		{
			try
			{
				Directory.CreateDirectory(Root);
				Directory.CreateDirectory(CacheDir);
				Directory.CreateDirectory(IconCacheDir);
				Directory.CreateDirectory(TmpDir);
				Directory.CreateDirectory(DownloadsDir);
				Directory.CreateDirectory(StagedDir);
			}
			catch
			{
			}
		}
	}
}
