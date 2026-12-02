using System;
using System.IO;
using System.IO.Compression;
using UnityEngine;

namespace Bpsim.Workshop
{
	/// <summary>
	/// 扫描包体（zip）判断它是"存档"还是"插件包"。
	///
	/// 为什么需要：别的版本 / 早期客户端上传的包，索引（index.json）与 pack.json 里
	/// 都可能**没有 contentType**，光看元数据分不出来，于是一律落进「其他」。
	/// 只看 zip 的条目名（不解压、不执行任何内容）就能可靠区分 —— 实测三种包体：
	///   · `package.json` + `content/&lt;关卡&gt;.contraption`（旧版存档）→ 存档
	///   · `package.json` + `save/&lt;关卡&gt;`（新版存档，资源 Kind=TextAsset）→ 存档
	///   · `package.json` + `main.cs` + 贴图/custom-part*.json（插件包）→ 插件包
	/// 判据：
	///   ① 有 `*.contraption` 条目        → 存档（关卡名 = 文件名去扩展名）
	///   ② 有 `*.cs` 脚本                 → 插件包（插件才有 EntryPoint/脚本）
	///   ③ 有 `save/xxx` 条目             → 存档（关卡名 = 文件名）
	///   ④ 有 `package.json`（无脚本无存档）→ 插件包
	///   ⑤ 都没有                         → 判不出来（保持"其他"）
	/// </summary>
	public static class WorkshopTypeScan
	{
		public const string SaveDir = "save/";
		public const string ContraptionExt = ".contraption";

		public sealed class Result
		{
			public string contentType;   // "save" | "addon" | null（null = 判不出来）
			public string level;         // 存档的关卡名（contentType == "save" 时）
			public string reason;        // 判定依据（显示/调试用）
		}

		public static Result Scan(string zipPath)
		{
			Result r = new Result();
			try
			{
				if (string.IsNullOrEmpty(zipPath) || !File.Exists(zipPath))
				{
					r.reason = WorkshopPlatform.Text("包体不存在", "pack file missing");
					return r;
				}

				using (FileStream fs = File.OpenRead(zipPath))
				using (ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Read))
				{
					bool hasPackageJson = false;
					bool hasModManifest = false;
					bool hasScript = false;
					string contraptionName = null;   // 文件名（不含扩展名）
					string saveEntryName = null;     // save/ 下的文件名

					foreach (ZipArchiveEntry entry in zip.Entries)
					{
						string name = (entry.FullName ?? "").Replace('\\', '/');
						if (name.Length == 0 || name.EndsWith("/", StringComparison.Ordinal)) continue;   // 目录
						string fileName = System.IO.Path.GetFileName(name);
						if (fileName.Equals("Mod.xml", StringComparison.OrdinalIgnoreCase)
							|| fileName.Equals("manifest.json", StringComparison.OrdinalIgnoreCase))
						{
							hasModManifest = true;
							continue;
						}

						if (name.EndsWith("package.json", StringComparison.OrdinalIgnoreCase))
						{
							hasPackageJson = true;
							continue;
						}
						if (name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
						{
							hasScript = true;
							continue;
						}
						if (name.EndsWith(ContraptionExt, StringComparison.OrdinalIgnoreCase))
						{
							if (contraptionName == null) contraptionName = FileNameNoExt(name);
							continue;
						}

						// "save/<文件>"（允许前面有目录层级；必须是完整的一段目录名）
						int idx = name.IndexOf(SaveDir, StringComparison.OrdinalIgnoreCase);
						if (idx < 0) continue;
						if (idx > 0 && name[idx - 1] != '/') continue;
						string rest = name.Substring(idx + SaveDir.Length);
						if (rest.Length == 0 || rest.IndexOf('/') >= 0) continue;   // 只要 save/ 下的直接文件
						if (saveEntryName == null) saveEntryName = rest;
					}

					if (hasModManifest)
					{
						r.contentType = "addon";
						r.reason = "Mod.xml / manifest.json";
					}
					else if (!string.IsNullOrEmpty(contraptionName))
					{
						r.contentType = "save";
						r.level = contraptionName;
						r.reason = WorkshopPlatform.Text("含 .contraption 存档", "has a .contraption save");
					}
					else if (hasScript)
					{
						r.contentType = "addon";
						r.reason = WorkshopPlatform.Text("含脚本 (main.cs)", "has a script (main.cs)");
					}
					else if (!string.IsNullOrEmpty(saveEntryName))
					{
						r.contentType = "save";
						r.level = saveEntryName;
						r.reason = WorkshopPlatform.Text("含 save/ 存档条目", "has a save/ entry");
					}
					else if (hasPackageJson)
					{
						r.contentType = "addon";
						r.reason = WorkshopPlatform.Text("含 package.json 插件清单", "has a package.json manifest");
					}
					else
					{
						r.contentType = null;
						r.reason = WorkshopPlatform.Text("既无存档也无 package.json", "neither a save nor a package.json");
					}
				}
			}
			catch (Exception e)
			{
				r.contentType = null;
				r.reason = e.Message;
				Debug.LogWarning("[Workshop] 扫描包体失败: " + e.Message);
			}
			return r;
		}

		/// <summary>扫描并把结论写进本机缓存（按 id@version）；判不出来时不动缓存。返回结论。</summary>
		public static Result ScanAndStore(string id, string version, string zipPath)
		{
			Result r = Scan(zipPath);
			if (!string.IsNullOrEmpty(r.contentType))
			{
				WorkshopScanStore.Put(id, version, r.contentType, r.level, r.reason);
			}
			return r;
		}

		private static string FileNameNoExt(string path)
		{
			string name = path;
			int slash = name.LastIndexOf('/');
			if (slash >= 0) name = name.Substring(slash + 1);
			if (name.EndsWith(ContraptionExt, StringComparison.OrdinalIgnoreCase))
			{
				name = name.Substring(0, name.Length - ContraptionExt.Length);
			}
			return name;
		}
	}
}
