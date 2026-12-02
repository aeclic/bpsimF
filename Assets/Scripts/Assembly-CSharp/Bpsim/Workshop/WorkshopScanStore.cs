using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using UnityEngine;

namespace Bpsim.Workshop
{
	[Serializable]
	public class WorkshopScanEntry
	{
		public string key;          // "id@version"
		public string contentType;  // "save" | "addon"
		public string level;        // 存档的关卡名（contentType == "save" 时）
		public string reason;       // 判定依据
		public string at;
	}

	[Serializable]
	public class WorkshopScanFile
	{
		public List<WorkshopScanEntry> entries = new List<WorkshopScanEntry>();
	}

	/// <summary>
	/// 本机"扫描结论"缓存：id@version → 扫描包体得到的类型。
	///
	/// 索引与 pack.json 都没写 contentType 的包（别的版本 / 早期客户端上传的），
	/// 下载后由 <see cref="WorkshopTypeScan"/> 扫出来存这里，列表于是能自动归到「存档 / 插件包」，
	/// 不必每次都重新打开 zip。扫描只读条目名，不解压、不执行包内内容。
	/// </summary>
	public static class WorkshopScanStore
	{
		private static WorkshopScanFile s_file;

		private static string FilePath
		{
			get
			{
				try { return System.IO.Path.Combine(WorkshopPaths.SettingsDir, "WorkshopScanned.json"); }
				catch { return null; }
			}
		}

		private static string KeyOf(string id, string version)
		{
			return (id ?? "") + "@" + (version ?? "");
		}

		private static WorkshopScanFile File_
		{
			get
			{
				if (s_file == null) Load();
				return s_file;
			}
		}

		public static bool Has(string id, string version)
		{
			return Get(id, version) != null;
		}

		public static WorkshopScanEntry Get(string id, string version)
		{
			WorkshopScanFile f = File_;
			string key = KeyOf(id, version);
			for (int i = 0; i < f.entries.Count; i++)
			{
				if (f.entries[i] != null && f.entries[i].key == key) return f.entries[i];
			}
			return null;
		}

		public static void Put(string id, string version, string contentType, string level, string reason)
		{
			if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(version) || string.IsNullOrEmpty(contentType)) return;
			WorkshopScanFile f = File_;
			string key = KeyOf(id, version);

			WorkshopScanEntry e = null;
			for (int i = 0; i < f.entries.Count; i++)
			{
				if (f.entries[i] != null && f.entries[i].key == key) { e = f.entries[i]; break; }
			}
			if (e == null)
			{
				e = new WorkshopScanEntry();
				e.key = key;
				f.entries.Add(e);
			}
			e.contentType = contentType;
			e.level = level;
			e.reason = reason;
			e.at = DateTime.UtcNow.ToString("o");
			Save();
		}

		public static void Clear()
		{
			s_file = new WorkshopScanFile();
			Save();
		}

		public static int Count
		{
			get { return File_.entries.Count; }
		}

		private static void Load()
		{
			s_file = new WorkshopScanFile();
			try
			{
				string path = FilePath;
				if (path == null || !File.Exists(path)) return;
				WorkshopScanFile loaded = Newtonsoft.Json.JsonConvert.DeserializeObject<WorkshopScanFile>(File.ReadAllText(path));
				if (loaded != null)
				{
					if (loaded.entries == null) loaded.entries = new List<WorkshopScanEntry>();
					s_file = loaded;
				}
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Workshop] 读取扫描缓存失败: " + e.Message);
			}
		}

		private static void Save()
		{
			try
			{
				string path = FilePath;
				if (path == null) return;
				string dir = System.IO.Path.GetDirectoryName(path);
				if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
				File.WriteAllText(path, Newtonsoft.Json.JsonConvert.SerializeObject(s_file ?? new WorkshopScanFile()));
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Workshop] 写入扫描缓存失败: " + e.Message);
			}
		}
	}
}
