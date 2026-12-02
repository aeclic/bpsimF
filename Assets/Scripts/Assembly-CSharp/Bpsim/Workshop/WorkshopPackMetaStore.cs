using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using UnityEngine;

namespace Bpsim.Workshop
{
	[Serializable]
	public class WorkshopMetaEntry
	{
		public string key;    // "id@version"
		public string json;   // 该包 cache/<id>/<version>/pack.json 的原文
	}

	[Serializable]
	public class WorkshopMetaFile
	{
		public List<WorkshopMetaEntry> entries = new List<WorkshopMetaEntry>();
	}

	/// <summary>
	/// 本地缓存"每个包的 pack.json"（按 id@version）。
	///
	/// 为什么需要：仓库侧写 index.json 的服务**不输出 contentType / save** 字段，
	/// 客户端光看索引无法判断一个包是"插件包"还是"存档"，于是一律落进「其他」。
	/// 这里补一次 pack.json（只有几百字节），就能把类型（以及存档的关卡/版本）补齐 ——
	/// 顺带让"存档安装"也有信息可用。缺失的字段补一次就长期缓存，不会反复请求。
	/// </summary>
	public static class WorkshopPackMetaStore
	{
		private static WorkshopMetaFile s_file;
		private static readonly Dictionary<string, WorkshopPack> s_parsed = new Dictionary<string, WorkshopPack>();

		private static string Path_
		{
			get { return System.IO.Path.Combine(WorkshopPaths.SettingsDir, "WorkshopPackMeta.json"); }
		}

		private static string Key(string id, string version)
		{
			return (id ?? "") + "@" + (version ?? "");
		}

		private static WorkshopMetaFile File_
		{
			get
			{
				if (s_file == null) Load();
				return s_file;
			}
		}

		/// <summary>是否已经取过该包的 pack.json（取过就不再请求，避免循环）。</summary>
		public static bool Has(string id, string version)
		{
			WorkshopMetaFile f = File_;
			string key = Key(id, version);
			for (int i = 0; i < f.entries.Count; i++)
			{
				if (f.entries[i] != null && f.entries[i].key == key) return true;
			}
			return false;
		}

		/// <summary>取解析好的 pack.json（没取过 / 解析失败返回 null）。</summary>
		public static WorkshopPack Get(string id, string version)
		{
			string key = Key(id, version);
			WorkshopPack cached;
			if (s_parsed.TryGetValue(key, out cached)) return cached;

			WorkshopMetaFile f = File_;
			for (int i = 0; i < f.entries.Count; i++)
			{
				WorkshopMetaEntry e = f.entries[i];
				if (e == null || e.key != key) continue;
				WorkshopPack parsed = null;
				try { parsed = Newtonsoft.Json.JsonConvert.DeserializeObject<WorkshopPack>(e.json); }
				catch (Exception ex) { Debug.LogWarning("[Workshop] 解析缓存 pack.json 失败: " + ex.Message); }
				s_parsed[key] = parsed;
				return parsed;
			}
			return null;
		}

		/// <summary>存一份 pack.json 原文（落盘，长期复用）。</summary>
		public static void Put(string id, string version, string json)
		{
			if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(version) || string.IsNullOrEmpty(json)) return;
			string key = Key(id, version);
			WorkshopMetaFile f = File_;

			WorkshopMetaEntry found = null;
			for (int i = 0; i < f.entries.Count; i++)
			{
				if (f.entries[i] != null && f.entries[i].key == key) { found = f.entries[i]; break; }
			}
			if (found == null)
			{
				found = new WorkshopMetaEntry();
				found.key = key;
				f.entries.Add(found);
			}
			found.json = json;

			try { s_parsed[key] = Newtonsoft.Json.JsonConvert.DeserializeObject<WorkshopPack>(json); }
			catch { s_parsed[key] = null; }

			Save();
		}

		/// <summary>清掉某个包的缓存（编辑过信息后要重新取）。</summary>
		public static void Invalidate(string id, string version)
		{
			string key = Key(id, version);
			WorkshopMetaFile f = File_;
			f.entries.RemoveAll(delegate (WorkshopMetaEntry e) { return e == null || e.key == key; });
			s_parsed.Remove(key);
			Save();
		}

		private static void Load()
		{
			s_file = new WorkshopMetaFile();
			try
			{
				string path = Path_;
				if (File.Exists(path))
				{
					WorkshopMetaFile loaded = Newtonsoft.Json.JsonConvert.DeserializeObject<WorkshopMetaFile>(File.ReadAllText(path));
					if (loaded != null)
					{
						if (loaded.entries == null) loaded.entries = new List<WorkshopMetaEntry>();
						s_file = loaded;
					}
				}
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Workshop] 读取 pack.json 缓存失败: " + e.Message);
			}
		}

		private static void Save()
		{
			try
			{
				string path = Path_;
				string dir = System.IO.Path.GetDirectoryName(path);
				if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
				File.WriteAllText(path, Newtonsoft.Json.JsonConvert.SerializeObject(s_file ?? new WorkshopMetaFile()));
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Workshop] 写入 pack.json 缓存失败: " + e.Message);
			}
		}
	}
}
