using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Bpsim.Workshop
{
	/// <summary>
	/// 读取游戏**内部存储目录**，列出当前可投稿的存档与插件包。
	///  - 插件包：&lt;数据目录&gt;/Addons/*.zip（= WorkshopPlatform.AddonPath）
	///  - 存档  ：&lt;数据目录&gt;/contraptions[/O|/A|/B]/&lt;关卡名&gt;（= INContraptionDataManager.DataDirectory）
	/// 只读，不修改任何文件。
	/// </summary>
	public static class WorkshopStorage
	{
		public sealed class Entry
		{
			public string Label;     // 显示名
			public string Path;      // 绝对路径
			public long Size;
			public string Id;        // 附加标识（存档用关卡名）
			public DateTime Modified;   // 最后修改时间（UTC），用于"从新到旧"排序
		}

		/// <summary>版本类型 → 目录后缀（与 INContraptionDataManager 一致）。</summary>
		public static string VersionSuffix(int versionType)
		{
			return WorkshopPlatform.VersionSuffix(versionType);
		}

		public static string SaveDirectory(int versionType)
		{
			return versionType == WorkshopPlatform.VersionType ? WorkshopPlatform.SaveDirectory : Path.Combine(WorkshopPlatform.LegacyDataPath, "contraptions" + VersionSuffix(versionType));
		}

		/// <summary>存档版本后缀（""/O/A/B）→ 版本类型（0/1/2/3）。</summary>
		public static int VersionTypeFromSuffix(string suffix)
		{
			if (string.Equals(suffix, "O", StringComparison.OrdinalIgnoreCase)) return 1;
			if (string.Equals(suffix, "A", StringComparison.OrdinalIgnoreCase)) return 2;
			if (string.Equals(suffix, "B", StringComparison.OrdinalIgnoreCase)) return 3;
			if (string.Equals(suffix, "C", StringComparison.OrdinalIgnoreCase)) return 5;
			return 0;
		}

		public static string CurrentSaveDirectory()
		{
			int vt;
			try { vt = WorkshopPlatform.VersionType; }
			catch { vt = 0; }
			return SaveDirectory(vt);
		}

		/// <summary>列出插件包 zip（Addons 目录）。</summary>
		public static List<Entry> ListAddonPackages()
		{
			List<Entry> list = new List<Entry>();
			try
			{
				string dir = WorkshopPlatform.AddonPath;
				if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return list;
				foreach (string file in Directory.GetFiles(dir, "*.zip"))
				{
					FileInfo info = new FileInfo(file);
					Entry e = new Entry();
					e.Path = file;
					e.Label = Path.GetFileNameWithoutExtension(file);
					e.Size = info.Exists ? info.Length : 0;
					e.Modified = info.Exists ? info.LastWriteTimeUtc : DateTime.MinValue;
					list.Add(e);
				}
				// 从新到旧（按最后修改时间；用户要求排序统一"从新到旧"）
				list.Sort(delegate (Entry a, Entry b)
				{
					int c = b.Modified.CompareTo(a.Modified);
					return c != 0 ? c : string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase);
				});
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Workshop] 列出插件包失败: " + e.Message);
			}
			return list;
		}

		/// <summary>列出某个版本分支下的存档（排除 .bak / .params 等）。</summary>
		public static List<Entry> ListSaves(int versionType)
		{
			List<Entry> list = new List<Entry>();
			try
			{
				string dir = SaveDirectory(versionType);
				if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return list;
				foreach (string file in Directory.GetFiles(dir))
				{
					string name = Path.GetFileName(file);
					if (string.IsNullOrEmpty(name)) continue;
					if (name.StartsWith(".")) continue;
					if (name.IndexOf(".bak", StringComparison.OrdinalIgnoreCase) >= 0) continue;
					if (name.EndsWith(".params", StringComparison.OrdinalIgnoreCase)) continue;
					FileInfo info = new FileInfo(file);
					Entry e = new Entry();
					e.Path = file;
					e.Id = name;
					e.Label = name;
					e.Size = info.Exists ? info.Length : 0;
					e.Modified = info.Exists ? info.LastWriteTimeUtc : DateTime.MinValue;
					list.Add(e);
				}
				// 按修改时间从新到旧（用户要求：上传存档时最新的排最前）
				list.Sort(delegate (Entry a, Entry b)
				{
					int c = b.Modified.CompareTo(a.Modified);
					return c != 0 ? c : string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase);
				});
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Workshop] 列出存档失败: " + e.Message);
			}
			return list;
		}

		/// <summary>以数据目录为根的简短相对路径（用于界面提示）。</summary>
		public static string Shorten(string path)
		{
			if (string.IsNullOrEmpty(path)) return "";
			string root = WorkshopPlatform.DataPath;
			if (!string.IsNullOrEmpty(root) && path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
			{
				return "." + path.Substring(root.Length);
			}
			return path;
		}

		/// <summary>
		/// 读存档用于**上传**：保证完整性。
		/// 开了「配置分离」(contraptionDataSettings.separateConfig) 时，自定义参数不在本体里，
		/// 而是旁边那个 &lt;存档&gt;.params 旁挂文件（每行 "x,y,type,index,rot,flip,params"）；
		/// 这里把它并成本体的**第 7 列**（本体每行 "type,index,x,y,rot,flip[,params]"），
		/// 于是上传出去的存档照样带着全部自定义数值。没有旁挂就原样返回。
		/// </summary>
		public static byte[] ReadSaveBytesForUpload(string savePath)
		{
			try
			{
				if (string.IsNullOrEmpty(savePath) || !File.Exists(savePath)) return null;
				byte[] raw = File.ReadAllBytes(savePath);

				string sidecar = savePath + ".params";
				if (!File.Exists(sidecar)) return raw;

				return MergeSidecar(raw, File.ReadAllBytes(sidecar));
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Workshop] 合并旁挂参数失败（改为上传原文件）: " + e.Message);
				return null;
			}
		}

		internal static byte[] MergeSidecar(byte[] raw, byte[] parameters)
		{
			// 旁挂 → 键(本体列序: type,index,x,y,rot,flip) 的值
			Dictionary<string, string> paramMap = new Dictionary<string, string>();
			string[] sideLines = System.Text.Encoding.UTF8.GetString(parameters).Replace("\r\n", "\n").TrimStart('\uFEFF').Split('\n');
			for (int i = 0; i < sideLines.Length; i++)
			{
				string line = sideLines[i];
				if (string.IsNullOrEmpty(line)) continue;
				string[] f = line.Split(',');
				if (f.Length < 6) continue;
				string key = f[2] + "," + f[3] + "," + f[0] + "," + f[1] + "," + f[4] + "," + f[5];
				string p = (f.Length >= 7) ? f[6] : "";
				if (p.Length > 0) paramMap[key] = p;
			}
			if (paramMap.Count == 0) return raw;

			string text = System.Text.Encoding.UTF8.GetString(raw).TrimStart('\uFEFF');
			string nl = text.IndexOf("\r\n", StringComparison.Ordinal) >= 0 ? "\r\n" : "\n";
			string[] lines = text.Replace("\r\n", "\n").Split('\n');
			System.Text.StringBuilder sb = new System.Text.StringBuilder();
			int merged = 0;
			for (int i = 0; i < lines.Length; i++)
			{
				string line = lines[i];
				if (i > 0) sb.Append(nl);
				// 图层分段行 "#layer:N[:名字]" 与空行原样保留
				if (line.Length == 0 || line[0] == '#')
				{
					sb.Append(line);
					continue;
				}
				string[] f = line.Split(',');
				if (f.Length < 6)
				{
					sb.Append(line);
					continue;
				}
				string p;
				if (f.Length < 7
					&& paramMap.TryGetValue(f[0] + "," + f[1] + "," + f[2] + "," + f[3] + "," + f[4] + "," + f[5], out p)
					&& !string.IsNullOrEmpty(p))
				{
					sb.Append(line).Append(',').Append(p);
					merged++;
				}
				else
				{
					sb.Append(line);
				}
			}
			if (merged > 0) Debug.Log("[Workshop] 上传存档：已合并 " + merged + " 条旁挂自定义参数");
			return new System.Text.UTF8Encoding(false).GetBytes(sb.ToString());
		}
	}
}
