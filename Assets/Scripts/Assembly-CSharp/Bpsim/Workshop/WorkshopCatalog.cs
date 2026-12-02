using System;
using System.Collections.Generic;
using System.Globalization;

namespace Bpsim.Workshop
{
	/// <summary>列表的过滤 / 排序 / 格式化（纯逻辑，便于离线测试）。</summary>
	public static class WorkshopCatalog
	{
		/// <summary>内容类型筛选。</summary>
		public enum TypeFilter
		{
			All = 0,
			Save = 1,
			Addon = 2,
			Other = 3
		}

		public static List<WorkshopPack> Filter(WorkshopIndex index, string query)
		{
			return Filter(index, query, TypeFilter.All);
		}

		public static List<WorkshopPack> Filter(WorkshopIndex index, string query, TypeFilter typeFilter)
		{
			List<WorkshopPack> list = new List<WorkshopPack>();
			if (index == null || index.packs == null) return list;

			for (int i = 0; i < index.packs.Count; i++)
			{
				WorkshopPack p = index.packs[i];
				if (p == null) continue;
				if (!MatchesType(p, typeFilter)) continue;
				if (!MatchesQuery(p, query)) continue;
				list.Add(p);
			}

			list.Sort(delegate (WorkshopPack a, WorkshopPack b)
			{
				int c = CompareVersion(b.version, a.version);   // 高版本在前
				if (c != 0) return c;
				return string.Compare(a.name, b.name, StringComparison.OrdinalIgnoreCase);
			});
			return list;
		}

		public static bool MatchesType(WorkshopPack p, TypeFilter filter)
		{
			if (filter == TypeFilter.All) return true;
			switch (filter)
			{
				case TypeFilter.Save: return p.IsSave;
				case TypeFilter.Addon: return p.IsAddon;
				case TypeFilter.Other: return p.IsOther;
				default: return true;
			}
		}

		/// <summary>
		/// 搜索。支持指定字段：`作者:xxx` / `名称:xxx` / `简介:xxx` / `ID:xxx` / `码:xxx` / `开发者:xxx`
		/// （英文别名 author:/name:/summary:/id:/code:/dev:，中英文冒号都可）。
		/// 不带前缀则匹配全部字段。
		/// </summary>
		public static bool MatchesQuery(WorkshopPack p, string query)
		{
			if (string.IsNullOrEmpty(query)) return true;
			string q = query.Trim();
			if (q.Length == 0) return true;

			int idx = q.IndexOfAny(new char[] { ':', '：' });
			if (idx > 0)
			{
				string field = q.Substring(0, idx).Trim().ToLowerInvariant();
				string term = q.Substring(idx + 1).Trim().ToLowerInvariant();
				if (term.Length > 0)
				{
					switch (field)
					{
						case "作者": case "author": case "a": return Contains(p.author, term);
						case "名称": case "名字": case "name": case "n": return Contains(p.name, term);
						case "简介": case "summary": case "s": return Contains(p.summary, term);
						case "id": return Contains(p.id, term);
						case "码": case "code": case "组件码": return Contains(p.componentCode, term);
						case "开发者": case "dev": case "devid": return Contains(p.devId, term);
					}
				}
			}

			string plain = q.ToLowerInvariant();
			return Contains(p.name, plain)
				|| Contains(p.author, plain)
				|| Contains(p.summary, plain)
				|| Contains(p.id, plain)
				|| Contains(p.devId, plain)
				|| Contains(p.componentCode, plain);
		}

		private static bool Contains(string s, string lowerTerm)
		{
			return !string.IsNullOrEmpty(s) && s.ToLowerInvariant().Contains(lowerTerm);
		}

		/// <summary>数值逐段比较（1.10.0 &gt; 1.9.0 —— 不要用字符串比较）。</summary>
		public static int CompareVersion(string a, string b)
		{
			if (string.IsNullOrEmpty(a) && string.IsNullOrEmpty(b)) return 0;
			if (string.IsNullOrEmpty(a)) return -1;
			if (string.IsNullOrEmpty(b)) return 1;

			string[] pa = a.Split('.');
			string[] pb = b.Split('.');
			int n = Math.Max(pa.Length, pb.Length);
			for (int i = 0; i < n; i++)
			{
				int na = (i < pa.Length) ? ParseSegment(pa[i]) : 0;
				int nb = (i < pb.Length) ? ParseSegment(pb[i]) : 0;
				if (na != nb) return na < nb ? -1 : 1;
			}
			return 0;
		}

		private static int ParseSegment(string s)
		{
			int v;
			return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : 0;
		}

		public static string HumanSize(long bytes)
		{
			if (bytes <= 0) return "-";
			if (bytes < 1024) return bytes + " B";
			double kb = bytes / 1024.0;
			if (kb < 1024.0) return kb.ToString("0.0", CultureInfo.InvariantCulture) + " KB";
			double mb = kb / 1024.0;
			if (mb < 1024.0) return mb.ToString("0.00", CultureInfo.InvariantCulture) + " MB";
			return (mb / 1024.0).ToString("0.00", CultureInfo.InvariantCulture) + " GB";
		}
	}
}
