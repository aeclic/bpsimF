using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using UnityEngine;

namespace Bpsim.Workshop
{
	/// <summary>
	/// 镜像配置 &lt;数据目录&gt;/mirror.json —— 字段名严格对齐仓库文档 docs/RELEASE-DIST.md。
	/// 注意：**没有 `mirrors` 这个键**；写错不会报错，只会静默退回内置端点。
	/// </summary>
	[Serializable]
	public class WorkshopMirrorConfig
	{
		public string indexUrl;                 // 首选镜像的索引地址（等价于 indexMirrors[0]）
		public List<string> indexMirrors = new List<string>();
		public string downloadRoot;             // 相对 url 的下载根（镜像站根，建议以 / 结尾）
		public string giteeRoot;                // 覆盖内置 Gitee 根
		public string pagesRoot;                // 覆盖内置 GitHub Pages 根
		public string rawRoot;                  // 覆盖内置 GitHub raw 根
		public bool disableGitHub;
		public bool disableGitee;

		public static WorkshopMirrorConfig Load()
		{
			try
			{
				string path = WorkshopPaths.MirrorConfigPath;
				if (File.Exists(path))
				{
					WorkshopMirrorConfig cfg = Newtonsoft.Json.JsonConvert.DeserializeObject<WorkshopMirrorConfig>(File.ReadAllText(path));
					if (cfg != null)
					{
						if (cfg.indexMirrors == null) cfg.indexMirrors = new List<string>();
						return cfg;
					}
				}
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Workshop] mirror.json 解析失败，退回内置端点: " + e.Message);
			}
			return new WorkshopMirrorConfig();
		}
	}
}
