using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using UnityEngine;

namespace Bpsim.Workshop
{
	[Serializable]
	public class WorkshopSeenEntry
	{
		public string key;    // "id@version"
		public long ticks;    // 第一次在索引里见到它的时间（UTC ticks）
	}

	[Serializable]
	public class WorkshopSeenFile
	{
		public List<WorkshopSeenEntry> entries = new List<WorkshopSeenEntry>();
	}

	/// <summary>
	/// 本机"第一次见到某个包"的时间。
	///
	/// 为什么需要：仓库 index.json（以及各包的 pack.json）**都没有上传时间**，
	/// 客户端光看索引无法按"新到旧"排序。这里给每个 id@version 记一个首次见到的时间，
	/// 于是：新出现的包（= 别人刚上传的）立刻排到最前；已有的包保持原来的相对次序。
	/// 同一批新见到的包用索引里的先后做次序（索引服务通常把新包追加在最后 → 越靠后算越新）。
	/// </summary>
	public static class WorkshopSeenStore
	{
		private static WorkshopSeenFile s_file;

		private static string FilePath
		{
			get
			{
				try { return System.IO.Path.Combine(WorkshopPaths.SettingsDir, "WorkshopSeen.json"); }
				catch { return null; }
			}
		}

		private static string KeyOf(string id, string version)
		{
			return (id ?? "") + "@" + (version ?? "");
		}

		private static WorkshopSeenFile File_
		{
			get
			{
				if (s_file == null) Load();
				return s_file;
			}
		}

		public static bool Has(string id, string version)
		{
			return Get(id, version) > 0L;
		}

		/// <summary>首次见到的时间（0 = 没记录过）。</summary>
		public static long Get(string id, string version)
		{
			string key = KeyOf(id, version);
			WorkshopSeenFile f = File_;
			for (int i = 0; i < f.entries.Count; i++)
			{
				if (f.entries[i] != null && f.entries[i].key == key) return f.entries[i].ticks;
			}
			return 0L;
		}

		/// <summary>记录首次见到的时间（已存在则不动）。</summary>
		public static void Set(string id, string version, long ticks)
		{
			if (string.IsNullOrEmpty(id)) return;
			WorkshopSeenFile f = File_;
			string key = KeyOf(id, version);
			for (int i = 0; i < f.entries.Count; i++)
			{
				if (f.entries[i] != null && f.entries[i].key == key) return;   // 只记第一次
			}
			WorkshopSeenEntry e = new WorkshopSeenEntry();
			e.key = key;
			e.ticks = ticks;
			f.entries.Add(e);
		}

		public static void Remove(string id)
		{
			WorkshopSeenFile f = File_;
			string prefix = (id ?? "") + "@";
			f.entries.RemoveAll(delegate (WorkshopSeenEntry e) { return e == null || e.key.StartsWith(prefix, StringComparison.Ordinal); });
		}

		public static void Save()
		{
			try
			{
				string path = FilePath;
				if (path == null) return;
				string dir = System.IO.Path.GetDirectoryName(path);
				if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
				File.WriteAllText(path, Newtonsoft.Json.JsonConvert.SerializeObject(s_file ?? new WorkshopSeenFile()));
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Workshop] 写入排序记录失败: " + e.Message);
			}
		}

		private static void Load()
		{
			s_file = new WorkshopSeenFile();
			try
			{
				string path = FilePath;
				if (path == null || !File.Exists(path)) return;
				WorkshopSeenFile loaded = Newtonsoft.Json.JsonConvert.DeserializeObject<WorkshopSeenFile>(File.ReadAllText(path));
				if (loaded != null)
				{
					if (loaded.entries == null) loaded.entries = new List<WorkshopSeenEntry>();
					s_file = loaded;
				}
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Workshop] 读取排序记录失败: " + e.Message);
			}
		}
	}
}
