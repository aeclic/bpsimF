using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using UnityEngine;

namespace Bpsim.Workshop
{
	[Serializable]
	public class WorkshopRecordEntry
	{
		public string id;
		public string version;
		public string sha256;
		public string path;
		public string contentType;
		public string at;
	}

	[Serializable]
	public class WorkshopRecordFile
	{
		public List<WorkshopRecordEntry> entries = new List<WorkshopRecordEntry>();
	}

	[Serializable]
	public class WorkshopShortcutEntry
	{
		public string id;
		public string algo = "pbkdf2-sha256";
		public int iterations = 100000;
		public string salt;
		public string hash;
	}

	[Serializable]
	public class WorkshopShortcutFile
	{
		public List<WorkshopShortcutEntry> entries = new List<WorkshopShortcutEntry>();
	}

	/// <summary>暂存的存档：下载后放在 Workshop/staged/ 下，导入时从这份原样复制（原文件永不改动）。</summary>
	[Serializable]
	public class WorkshopStagedEntry
	{
		public string id;
		public string version;
		public string level;        // 目标关卡名（文件名）
		public int versionType;     // 0=原版 1=O 2=A 3=B
		public string path;         // 暂存目录里的原始文件路径
		public string at;
	}

	[Serializable]
	public class WorkshopStagedFile
	{
		public List<WorkshopStagedEntry> entries = new List<WorkshopStagedEntry>();
	}

	/// <summary>本地记录：已安装 / 我上传过 / 快捷密码 / 暂存的存档（全部存 Settings 目录，列表式 JSON）。</summary>
	public static class WorkshopLocalStore
	{
		// ===== 暂存的存档 =====

		public static WorkshopStagedEntry GetStaged(string id)
		{
			WorkshopStagedFile f = LoadStaged();
			for (int i = 0; i < f.entries.Count; i++)
			{
				if (f.entries[i] != null && f.entries[i].id == id) return f.entries[i];
			}
			return null;
		}

		public static bool IsStaged(string id)
		{
			return GetStaged(id) != null;
		}

		public static void SetStaged(string id, string version, string level, int versionType, string path)
		{
			if (string.IsNullOrEmpty(id)) return;
			WorkshopStagedFile f = LoadStaged();
			WorkshopStagedEntry e = null;
			for (int i = 0; i < f.entries.Count; i++)
			{
				if (f.entries[i] != null && f.entries[i].id == id) { e = f.entries[i]; break; }
			}
			if (e == null)
			{
				e = new WorkshopStagedEntry();
				e.id = id;
				f.entries.Add(e);
			}
			e.version = version;
			e.level = level;
			e.versionType = versionType;
			e.path = path;
			e.at = System.DateTime.UtcNow.ToString("o");
			SaveStaged(f);
		}

		public static void RemoveStaged(string id)
		{
			WorkshopStagedFile f = LoadStaged();
			f.entries.RemoveAll(delegate (WorkshopStagedEntry e) { return e == null || e.id == id; });
			SaveStaged(f);
		}

		public static List<WorkshopStagedEntry> ListStaged()
		{
			return LoadStaged().entries;
		}

		private static WorkshopStagedFile LoadStaged()
		{
			try
			{
				string path = WorkshopPaths.StagedPath;
				if (File.Exists(path))
				{
					WorkshopStagedFile f = Newtonsoft.Json.JsonConvert.DeserializeObject<WorkshopStagedFile>(File.ReadAllText(path));
					if (f != null)
					{
						if (f.entries == null) f.entries = new List<WorkshopStagedEntry>();
						return f;
					}
				}
			}
			catch (System.Exception e) { Debug.LogWarning("[Workshop] 读取暂存记录失败: " + e.Message); }
			return new WorkshopStagedFile();
		}

		private static void SaveStaged(WorkshopStagedFile f)
		{
			try
			{
				string path = WorkshopPaths.StagedPath;
				string dir = Path.GetDirectoryName(path);
				if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
				File.WriteAllText(path, Newtonsoft.Json.JsonConvert.SerializeObject(f));
			}
			catch (System.Exception e) { Debug.LogWarning("[Workshop] 写入暂存记录失败: " + e.Message); }
		}

		// ===== 已安装 =====

		public static WorkshopRecordEntry GetInstalled(string id)
		{
			WorkshopRecordFile f = LoadRecords(WorkshopPaths.InstalledPath);
			return Find(f.entries, id);
		}

		public static bool IsInstalled(string id)
		{
			WorkshopRecordEntry e = GetInstalled(id);
			return e != null && !string.IsNullOrEmpty(e.version);
		}

		public static void SetInstalled(string id, string version, string sha256, string path, string contentType)
		{
			WorkshopRecordFile f = LoadRecords(WorkshopPaths.InstalledPath);
			WorkshopRecordEntry e = Find(f.entries, id);
			if (e == null)
			{
				e = new WorkshopRecordEntry();
				e.id = id;
				f.entries.Add(e);
			}
			e.version = version;
			e.sha256 = sha256;
			e.path = path;
			e.contentType = contentType;
			e.at = DateTime.UtcNow.ToString("o");
			SaveRecords(WorkshopPaths.InstalledPath, f);
		}

		public static void RemoveInstalled(string id)
		{
			WorkshopRecordFile f = LoadRecords(WorkshopPaths.InstalledPath);
			f.entries.RemoveAll(delegate (WorkshopRecordEntry e) { return e != null && e.id == id; });
			SaveRecords(WorkshopPaths.InstalledPath, f);
		}

		// ===== 我上传过 =====

		public static bool IsMine(string id)
		{
			WorkshopRecordEntry e = Find(LoadRecords(WorkshopPaths.MinePath).entries, id);
			return e != null;
		}

		public static void SetMine(string id, string version)		{
			WorkshopRecordFile f = LoadRecords(WorkshopPaths.MinePath);
			WorkshopRecordEntry e = Find(f.entries, id);
			if (e == null)
			{
				e = new WorkshopRecordEntry();
				e.id = id;
				f.entries.Add(e);
			}
			e.version = version;
			e.at = DateTime.UtcNow.ToString("o");
			SaveRecords(WorkshopPaths.MinePath, f);
		}

		/// <summary>本机「我上传过」的条目（可能还没进索引）。</summary>
		public static List<WorkshopRecordEntry> ListMine()
		{
			return LoadRecords(WorkshopPaths.MinePath).entries;
		}

		/// <summary>删除某条「我上传过」记录（投稿真正被删除后调用）。</summary>
		public static void RemoveMine(string id)
		{
			WorkshopRecordFile f = LoadRecords(WorkshopPaths.MinePath);
			f.entries.RemoveAll(delegate (WorkshopRecordEntry e) { return e == null || e.id == id; });
			SaveRecords(WorkshopPaths.MinePath, f);
		}

		/// <summary>本机「我下载过」的条目。</summary>
		public static List<WorkshopRecordEntry> ListInstalled()
		{
			return LoadRecords(WorkshopPaths.InstalledPath).entries;
		}

		// ===== 快捷密码 =====

		public static WorkshopShortcutEntry GetShortcut(string id)
		{
			WorkshopShortcutFile f = LoadShortcuts();
			for (int i = 0; i < f.entries.Count; i++)
			{
				WorkshopShortcutEntry e = f.entries[i];
				if (e != null && e.id == id) return e;
			}
			return null;
		}

		public static void SetShortcut(string id, WorkshopDeleteCred cred)
		{
			if (string.IsNullOrEmpty(id) || cred == null) return;
			WorkshopShortcutFile f = LoadShortcuts();
			WorkshopShortcutEntry e = null;
			for (int i = 0; i < f.entries.Count; i++)
			{
				if (f.entries[i] != null && f.entries[i].id == id) { e = f.entries[i]; break; }
			}
			if (e == null)
			{
				e = new WorkshopShortcutEntry();
				e.id = id;
				f.entries.Add(e);
			}
			e.algo = cred.algo;
			e.iterations = cred.iterations;
			e.salt = cred.salt;
			e.hash = cred.hash;
			SaveShortcuts(f);
		}

		public static void RemoveShortcut(string id)
		{
			WorkshopShortcutFile f = LoadShortcuts();
			f.entries.RemoveAll(delegate (WorkshopShortcutEntry e) { return e != null && e.id == id; });
			SaveShortcuts(f);
		}

		public static void ClearShortcuts()
		{
			SaveShortcuts(new WorkshopShortcutFile());
		}

		// ===== 底层 =====

		private static WorkshopRecordEntry Find(List<WorkshopRecordEntry> list, string id)
		{
			if (list == null || string.IsNullOrEmpty(id)) return null;
			for (int i = 0; i < list.Count; i++)
			{
				if (list[i] != null && list[i].id == id) return list[i];
			}
			return null;
		}

		private static WorkshopRecordFile LoadRecords(string path)
		{
			try
			{
				if (File.Exists(path))
				{
					WorkshopRecordFile f = Newtonsoft.Json.JsonConvert.DeserializeObject<WorkshopRecordFile>(File.ReadAllText(path));
					if (f != null)
					{
						if (f.entries == null) f.entries = new List<WorkshopRecordEntry>();
						return f;
					}
				}
			}
			catch (Exception e) { Debug.LogWarning("[Workshop] 读取记录失败 " + path + ": " + e.Message); }
			return new WorkshopRecordFile();
		}

		private static void SaveRecords(string path, WorkshopRecordFile f)
		{
			try
			{
				string dir = Path.GetDirectoryName(path);
				if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
				File.WriteAllText(path, Newtonsoft.Json.JsonConvert.SerializeObject(f));
			}
			catch (Exception e) { Debug.LogWarning("[Workshop] 写入记录失败 " + path + ": " + e.Message); }
		}

		private static WorkshopShortcutFile LoadShortcuts()
		{
			try
			{
				string path = WorkshopPaths.ShortcutPasswordPath;
				if (File.Exists(path))
				{
					WorkshopShortcutFile f = Newtonsoft.Json.JsonConvert.DeserializeObject<WorkshopShortcutFile>(File.ReadAllText(path));
					if (f != null)
					{
						if (f.entries == null) f.entries = new List<WorkshopShortcutEntry>();
						return f;
					}
				}
			}
			catch (Exception e) { Debug.LogWarning("[Workshop] 读取快捷密码失败: " + e.Message); }
			return new WorkshopShortcutFile();
		}

		private static void SaveShortcuts(WorkshopShortcutFile f)
		{
			try
			{
				string path = WorkshopPaths.ShortcutPasswordPath;
				string dir = Path.GetDirectoryName(path);
				if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
				File.WriteAllText(path, Newtonsoft.Json.JsonConvert.SerializeObject(f));
			}
			catch (Exception e) { Debug.LogWarning("[Workshop] 写入快捷密码失败: " + e.Message); }
		}
	}
}
