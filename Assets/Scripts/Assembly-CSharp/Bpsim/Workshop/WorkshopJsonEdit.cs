using System;
using System.Text;

namespace Bpsim.Workshop
{
	/// <summary>
	/// 按字段就地修改 pack.json 的纯文本工具。
	///
	/// 为什么不用"反序列化再序列化"：编辑时只该改名称/简介等少数几个字段，
	/// 其余（id / delete 凭据 / save / devId / 别人的未知字段）必须**逐字节保持原样**，
	/// 否则可能把删除密码或存档信息弄丢。
	/// </summary>
	public static class WorkshopJsonEdit
	{
		/// <summary>取字符串字段的值（找不到或不是字符串返回 null）。</summary>
		public static string GetString(string json, string key)
		{
			int start;
			int end;
			if (!FindStringValue(json, key, out start, out end)) return null;
			return Unescape(json.Substring(start, end - start));
		}

		/// <summary>设置或新增字符串字段（新增时插到最后一个 } 之前，保持缩进风格）。</summary>
		public static string SetString(string json, string key, string value)
		{
			if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(key)) return json;
			string quoted = Escape(value ?? "");

			int start;
			int end;
			if (FindStringValue(json, key, out start, out end))
			{
				return json.Substring(0, start) + quoted + json.Substring(end);
			}

			int close = json.LastIndexOf('}');
			if (close < 0) return json;
			int cut = close;
			while (cut > 0 && (json[cut - 1] == '\n' || json[cut - 1] == '\r' || json[cut - 1] == ' ' || json[cut - 1] == '\t')) cut--;
			string indent = DetectIndent(json);
			string insert = ",\n" + indent + "\"" + key + "\": " + quoted + "\n";
			return json.Substring(0, cut) + insert + json.Substring(close);
		}

		/// <summary>是否存在该字段（字符串或其它类型）。</summary>
		public static bool HasKey(string json, string key)
		{
			int start;
			int end;
			if (FindStringValue(json, key, out start, out end)) return true;
			return FindKeyColon(json, key) >= 0;
		}

		// ===== 内部 =====

		/// <summary>找到 "key" 的位置（要求它前面是 { 或 ,，避免命中别的键的一部分）。找不到返回 -1。</summary>
		private static int FindKeyColon(string json, string key)
		{
			if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(key)) return -1;
			string needle = "\"" + key + "\"";
			int from = 0;
			while (true)
			{
				int k = json.IndexOf(needle, from, StringComparison.Ordinal);
				if (k < 0) return -1;
				int p = k - 1;
				while (p >= 0 && char.IsWhiteSpace(json[p])) p--;
				if (p >= 0 && (json[p] == '{' || json[p] == ','))
				{
					int c = json.IndexOf(':', k + needle.Length);
					if (c >= 0)
					{
						int i = k + needle.Length;
						bool onlySpace = true;
						while (i < c)
						{
							if (!char.IsWhiteSpace(json[i])) { onlySpace = false; break; }
							i++;
						}
						if (onlySpace) return c;
					}
				}
				from = k + needle.Length;
			}
		}

		/// <summary>字符串字段的值区间（不含两侧引号）。</summary>
		private static bool FindStringValue(string json, string key, out int start, out int end)
		{
			start = -1;
			end = -1;
			int colon = FindKeyColon(json, key);
			if (colon < 0) return false;

			int i = colon + 1;
			while (i < json.Length && char.IsWhiteSpace(json[i])) i++;
			if (i >= json.Length || json[i] != '"') return false;

			int s = i + 1;
			int j = s;
			while (j < json.Length)
			{
				if (json[j] == '\\') { j += 2; continue; }
				if (json[j] == '"') break;
				j++;
			}
			if (j >= json.Length) return false;
			start = s;
			end = j;
			return true;
		}

		private static string DetectIndent(string json)
		{
			string[] lines = json.Replace("\r\n", "\n").Split('\n');
			for (int i = 0; i < lines.Length; i++)
			{
				string line = lines[i];
				int w = 0;
				while (w < line.Length && (line[w] == ' ' || line[w] == '\t')) w++;
				if (w > 0 && w < line.Length && line[w] == '"') return line.Substring(0, w);
			}
			return "  ";
		}

		private static string Escape(string value)
		{
			StringBuilder sb = new StringBuilder(value.Length + 8);
			for (int i = 0; i < value.Length; i++)
			{
				char c = value[i];
				switch (c)
				{
					case '"': sb.Append("\\\""); break;
					case '\\': sb.Append("\\\\"); break;
					case '\n': sb.Append("\\n"); break;
					case '\r': sb.Append("\\r"); break;
					case '\t': sb.Append("\\t"); break;
					default:
						if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
						else sb.Append(c);
						break;
				}
			}
			return sb.ToString();
		}

		private static string Unescape(string value)
		{
			if (value.IndexOf('\\') < 0) return value;
			StringBuilder sb = new StringBuilder(value.Length);
			for (int i = 0; i < value.Length; i++)
			{
				char c = value[i];
				if (c != '\\' || i + 1 >= value.Length) { sb.Append(c); continue; }
				i++;
				char e = value[i];
				switch (e)
				{
					case 'n': sb.Append('\n'); break;
					case 'r': sb.Append('\r'); break;
					case 't': sb.Append('\t'); break;
					case 'b': sb.Append('\b'); break;
					case 'f': sb.Append('\f'); break;
					case '"': sb.Append('"'); break;
					case '\\': sb.Append('\\'); break;
					case '/': sb.Append('/'); break;
					case 'u':
						if (i + 4 < value.Length)
						{
							int code;
							if (int.TryParse(value.Substring(i + 1, 4), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out code))
							{
								sb.Append((char)code);
								i += 4;
							}
						}
						break;
					default: sb.Append(e); break;
				}
			}
			return sb.ToString();
		}
	}
}
