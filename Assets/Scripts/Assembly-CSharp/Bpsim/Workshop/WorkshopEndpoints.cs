using System.Collections.Generic;

namespace Bpsim.Workshop
{
	public enum WorkshopPublishTarget
	{
		Bpsim,
		Bple,
		SimGitHub
	}

	/// <summary>
	/// 端点规划：本地缓存 → 自定义镜像 → Gitee → GitHub Pages → GitHub raw。
	/// 内置 Gitee 根是**国内主路径**，排在最前；GitHub 端点默认关闭（仓库主仓在 Gitee）。
	/// </summary>
	public static class WorkshopEndpoints
	{
		public const string Owner = "aeclic";
		public const string Repo = "bpsim-workshop";
		public const string Branch = "master";

		/// <summary>内置 Gitee raw 根（与仓库 index.json 的 baseUrl 一致）。</summary>
		public const string GiteeDefaultRoot = "https://gitee.com/aeclic/bpsim-workshop/raw/master/";
		public const string GitHubDefaultRoot = "https://raw.githubusercontent.com/aeclic/bpsim-workshop/main/";
		public const string BpssCatalogRoot = "https://gitee.com/yctf123123/bple-workshop/raw/master/";
		public const string GitHubIssueUrl = "https://github.com/aeclic/bpsim-workshop/issues/new";

		internal static string GiteeRepository(WorkshopPublishTarget target) =>
			target == WorkshopPublishTarget.Bple ? "yctf123123/bple-workshop" : Owner + "/" + Repo;

		internal static string BranchFor(WorkshopPublishTarget target) =>
			target == WorkshopPublishTarget.SimGitHub ? "main" : Branch;

		internal static string PublishRoot(WorkshopPublishTarget target) => target switch
		{
			WorkshopPublishTarget.SimGitHub => GitHubDefaultRoot,
			WorkshopPublishTarget.Bple => BpssCatalogRoot,
			_ => GiteeDefaultRoot
		};

		public static WorkshopEndpointPlan Build(WorkshopMirrorConfig cfg, bool includeGitHub = true)
		{
			if (cfg == null) cfg = new WorkshopMirrorConfig();
			WorkshopEndpointPlan plan = new WorkshopEndpointPlan();

			// 1) 自定义镜像（indexUrl 等价于 indexMirrors[0]）
			if (!string.IsNullOrEmpty(cfg.indexUrl))
			{
				plan.Add(cfg.indexUrl, cfg.downloadRoot);
			}
			if (cfg.indexMirrors != null)
			{
				for (int i = 0; i < cfg.indexMirrors.Count; i++)
				{
					if (!string.IsNullOrEmpty(cfg.indexMirrors[i]))
					{
						plan.Add(cfg.indexMirrors[i], cfg.downloadRoot);
					}
				}
			}

			// 2) Gitee（国内主路径）
			if (!cfg.disableGitee)
			{
				string root = string.IsNullOrEmpty(cfg.giteeRoot) ? GiteeDefaultRoot : cfg.giteeRoot;
				root = Normalize(root);
				plan.Add(root + "index.json", root);
			}

			if (includeGitHub) AddGitHub(plan, cfg);
			return plan;
		}

		internal static void AddGitHub(WorkshopEndpointPlan plan, WorkshopMirrorConfig cfg)
		{
			if (!cfg.disableGitHub)
			{
				if (!string.IsNullOrEmpty(cfg.pagesRoot))
				{
					string root = Normalize(cfg.pagesRoot);
					plan.Add(root + "index.json", root);
				}
				if (!string.IsNullOrEmpty(cfg.rawRoot))
				{
					string root = Normalize(cfg.rawRoot);
					plan.Add(root + "index.json", root);
				}
				else
				{
					plan.Add(GitHubDefaultRoot + "index.json", GitHubDefaultRoot);
				}
			}

		}

		public static string Normalize(string url)
		{
			if (string.IsNullOrEmpty(url)) return url;
			return url.EndsWith("/") ? url : url + "/";
		}
	}

	/// <summary>有序端点列表：索引地址与下载根一一对应。</summary>
	public class WorkshopEndpointPlan
	{
		public readonly List<string> IndexUrls = new List<string>();
		public readonly List<string> DownloadRoots = new List<string>();

		public int Count { get { return IndexUrls.Count; } }

		public void Add(string indexUrl, string downloadRoot)
		{
			if (string.IsNullOrEmpty(indexUrl)) return;
			IndexUrls.Add(indexUrl);
			DownloadRoots.Add(downloadRoot);
		}
	}
}
