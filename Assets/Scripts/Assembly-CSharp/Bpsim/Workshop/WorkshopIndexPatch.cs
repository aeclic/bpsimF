using System;
using System.Collections.Generic;
using System.Text;

namespace Bpsim.Workshop
{
	/// <summary>
	/// 就地修改仓库 index.json 的纯文本工具。
	///
	/// 为什么不用 Json 反序列化后再序列化：index.json 里可能有**客户端不认识的字段**
	/// （如别的工具写入的 packFilePath/tags），重新序列化会把它们丢掉。这里只动目标包那一段，
	/// 其它内容逐字节保持不变。
	///
	/// ⚠ 定位条目时**不能假设空格/换行**：同一个 index.json 里既有"一行一条"的紧凑写法
	/// （`{"id":"2_2092","name":"…"}`，仓库索引服务与客户端写的都是这种），也有"多行缩进"写法
	/// （`{\n  "id": "Level_Sandbox_06",\n …}`）。以前只匹配 `"id": "`（冒号后带空格），
	/// 于是紧凑条目一条都匹配不到 —— 删除时文件删掉了、index.json 却摘不掉，
	/// 表现就是"删了还在列表里、点了没反应"。现在改成按**括号配平 + 字符串状态**扫描，两种写法都认。
	/// </summary>
	public static class WorkshopIndexPatch
	{
		// ===== 摘除 =====

		/// <summary>从 index.json 文本里摘掉 id 对应的那个 pack 对象（连同多余的逗号一起收拾干净）。</summary>
		public static bool RemovePack(string json, string id, out string result)
		{
			result = json;
			if (string.IsNullOrEmpty(json)) return false;

			int start, end;
			if (!FindPackSpan(json, id, out start, out end)) return false;

			int delStart = start;
			int delEnd = end;

			// 后面跟着逗号 → 连逗号与该行剩余空白一起删掉
			int k = delEnd;
			while (k < json.Length && (json[k] == ' ' || json[k] == '\t')) k++;
			if (k < json.Length && json[k] == ',')
			{
				delEnd = k + 1;
				while (delEnd < json.Length && (json[delEnd] == ' ' || json[delEnd] == '\t')) delEnd++;
				if (delEnd < json.Length && json[delEnd] == '\r') delEnd++;
				if (delEnd < json.Length && json[delEnd] == '\n') delEnd++;
			}
			else
			{
				// 是最后一条 → 往前跨过空白/换行，吃掉前一个逗号（否则数组会留下尾逗号，JSON 非法）
				int j = delStart - 1;
				while (j >= 0 && char.IsWhiteSpace(json[j])) j--;
				if (j >= 0 && json[j] == ',') delStart = j;
			}

			// 连同该行行首缩进一起删，免得留下一行空白
			int lineStart = delStart;
			while (lineStart > 0 && (json[lineStart - 1] == ' ' || json[lineStart - 1] == '\t')) lineStart--;
			if (lineStart > 0 && (json[lineStart - 1] == '\n' || json[lineStart - 1] == '\r')) delStart = lineStart;

			result = json.Substring(0, delStart) + json.Substring(delEnd);
			return true;
		}

		// ===== 改字段 =====

		/// <summary>把某个包的某个字符串字段改掉；没有就在该对象闭合括号前插一个。value 必须是已转义好的 JSON 串（含引号）。</summary>
		public static bool SetPackField(string json, string id, string key, string quotedValue, out string result)
		{
			result = json;
			if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(id) || string.IsNullOrEmpty(key)) return false;

			int os, oe;
			if (!FindPackSpan(json, id, out os, out oe)) return false;
			string obj = json.Substring(os, oe - os);

			int vs, ve;
			if (FindFieldValueSpan(obj, key, out vs, out ve))
			{
				result = json.Substring(0, os + vs) + quotedValue + json.Substring(os + ve);
				return true;
			}

			// 没有该字段 → 插到对象闭合括号前
			int close = obj.LastIndexOf('}');
			if (close < 0) return false;
			result = json.Substring(0, os + close) + ",\"" + key + "\": " + quotedValue + json.Substring(os + close);
			return true;
		}

		// ===== 新增 / 替换整条 =====

		/// <summary>
		/// 把整条条目写进 index.json：已存在同 id 就整段替换，否则插到 packs 数组末尾。
		/// entryLines 是完整的对象行（含 "{" 与 "}"，缩进按 index.json 的 4 空格风格）。
		/// </summary>
		public static bool UpsertPack(string json, string id, string[] entryLines, out string result)
		{
			result = json;
			if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(id) || entryLines == null || entryLines.Length == 0) return false;

			string eol;
			string[] lines = Split(json, out eol);
			List<string> outLines = new List<string>(lines);

			int start, end;
			if (FindPackSpan(lines, id, out start, out end))
			{
				outLines.RemoveRange(start, end - start + 1);
				outLines.InsertRange(start, entryLines);
				result = Join(outLines, eol);
				return true;
			}

			// 找 packs 数组
			int packsLine = -1;
			for (int i = 0; i < lines.Length; i++)
			{
				if (lines[i].TrimStart().StartsWith("\"packs\":", StringComparison.Ordinal)) { packsLine = i; break; }
			}
			if (packsLine < 0) return false;

			// 单行写法（"packs": [] ）：整段拆开再插
			if (lines[packsLine].Contains("[") && lines[packsLine].Contains("]"))
			{
				string before = lines[packsLine].Substring(0, lines[packsLine].IndexOf('[') + 1);
				string after = lines[packsLine].Substring(lines[packsLine].LastIndexOf(']'));
				outLines.RemoveAt(packsLine);
				List<string> block = new List<string>();
				block.Add(before);
				block.AddRange(entryLines);
				block.Add(after);
				outLines.InsertRange(packsLine, block);
				result = Join(outLines, eol);
				return true;
			}

			// 找数组结束行（按 [ ] 配对）
			int depth = 0;
			int closeLine = -1;
			for (int i = packsLine; i < lines.Length; i++)
			{
				depth += Count(lines[i], '[') - Count(lines[i], ']');
				if (depth == 0 && i > packsLine) { closeLine = i; break; }
			}
			if (closeLine < 0) return false;

			// 数组里已有条目 → 给最后一条补逗号
			for (int i = closeLine - 1; i > packsLine; i--)
			{
				if (lines[i].Trim().Length == 0) continue;
				string prev = outLines[i].TrimEnd();
				if (prev.EndsWith("}", StringComparison.Ordinal)) outLines[i] = prev + ",";
				break;
			}

			List<string> insert = new List<string>(entryLines);
			outLines.InsertRange(closeLine, insert);
			result = Join(outLines, eol);
			return true;
		}

		/// <summary>仓库里还有多少个包。</summary>
		public static int CountPacks(string json)
		{
			if (string.IsNullOrEmpty(json)) return 0;
			string[] lines = json.Replace("\r\n", "\n").Split('\n');
			int count = 0;
			for (int i = 0; i < lines.Length; i++)
			{
				string k;
				if (TryReadTopLevelKey(StringTrim(lines[i]), out k) && k == "id") count++;
			}
			return count;
		}

		/// <summary>该 id 是否已在索引里。</summary>
		public static bool HasPack(string json, string id)
		{
			int s, e;
			return FindPackSpan(json, id, out s, out e);
		}

		// ===== 定位（格式无关） =====

		/// <summary>
		/// 定位 index.json 文本里某个包对象的**字符区间** [start, endExclusive)（含该对象的 '{' 与 '}'）。
		/// 只按括号配平与字符串状态扫描，因此"一行一条"与"多行缩进"两种写法都适用。
		/// </summary>
		public static bool FindPackSpan(string json, string id, out int start, out int end)
		{
			start = -1;
			end = -1;
			if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(id)) return false;

			int depth = 0;
			bool inStr = false;
			bool esc = false;
			int objStart = -1;

			for (int i = 0; i < json.Length; i++)
			{
				char c = json[i];
				if (inStr)
				{
					if (esc) { esc = false; continue; }
					if (c == '\\') { esc = true; continue; }
					if (c == '"') inStr = false;
					continue;
				}
				if (c == '"') { inStr = true; continue; }

				if (c == '{')
				{
					depth++;
					if (depth == 2) objStart = i;   // packs 数组里的一个包对象（根对象是 1 层）
					continue;
				}
				if (c == '}')
				{
					if (depth == 2 && objStart >= 0)
					{
						string obj = json.Substring(objStart, i - objStart + 1);
						if (HasId(obj, id))
						{
							start = objStart;
							end = i + 1;
							return true;
						}
						objStart = -1;
					}
					depth--;
					continue;
				}
			}
			return false;
		}

		/// <summary>行区间版（供按行改写的 UpsertPack 用）。</summary>
		private static bool FindPackSpan(string[] lines, string id, out int start, out int end)
		{
			start = -1;
			end = -1;
			string joined = string.Join("\n", lines);
			int cs, ce;
			if (!FindPackSpan(joined, id, out cs, out ce)) return false;

			start = 0;
			for (int i = 0; i < cs && i < joined.Length; i++) if (joined[i] == '\n') start++;

			end = start;
			for (int i = cs; i < ce && i < joined.Length; i++) if (joined[i] == '\n') end++;
			return true;
		}

		/// <summary>对象文本里的顶层 id 字段是不是 id（容忍 `"id":"x"` 与 `"id": "x"`）。</summary>
		private static bool HasId(string obj, string id)
		{
			string v;
			if (!TryGetTopLevelField(obj, "id", out v)) return false;
			return v == id;
		}

		/// <summary>取对象文本里某个顶层字段的字符串值（取不到返回 false）。</summary>
		private static bool TryGetTopLevelField(string obj, string key, out string value)
		{
			value = null;
			if (string.IsNullOrEmpty(obj) || string.IsNullOrEmpty(key)) return false;

			int depth = 0;
			bool inStr = false;
			bool esc = false;
			string want = "\"" + key + "\"";

			for (int i = 0; i < obj.Length; i++)
			{
				char c = obj[i];
				if (inStr)
				{
					if (esc) { esc = false; continue; }
					if (c == '\\') { esc = true; continue; }
					if (c == '"') inStr = false;
					continue;
				}
				if (c == '"')
				{
					// 只看顶层（对象自身内部 depth == 1）的键
					if (depth == 1 && i + want.Length <= obj.Length && string.CompareOrdinal(obj, i, want, 0, want.Length) == 0)
					{
						int j = i + want.Length;
						while (j < obj.Length && char.IsWhiteSpace(obj[j])) j++;
						if (j < obj.Length && obj[j] == ':')
						{
							j++;
							while (j < obj.Length && char.IsWhiteSpace(obj[j])) j++;
							if (j < obj.Length && obj[j] == '"')
							{
								j++;
								StringBuilder sb = new StringBuilder();
								while (j < obj.Length && obj[j] != '"')
								{
									if (obj[j] == '\\' && j + 1 < obj.Length) j++;
									sb.Append(obj[j]);
									j++;
								}
								value = sb.ToString();
								return true;
							}
						}
						i = j;
						continue;
					}
					inStr = true;
					continue;
				}
				if (c == '{' || c == '[') { depth++; continue; }
				if (c == '}' || c == ']') { depth--; continue; }
			}
			return false;
		}

		/// <summary>对象文本里某个顶层字段的**值区间**（含引号）。</summary>
		private static bool FindFieldValueSpan(string obj, string key, out int vStart, out int vEnd)
		{
			vStart = -1;
			vEnd = -1;
			if (string.IsNullOrEmpty(obj) || string.IsNullOrEmpty(key)) return false;

			int depth = 0;
			bool inStr = false;
			bool esc = false;
			string want = "\"" + key + "\"";

			for (int i = 0; i < obj.Length; i++)
			{
				char c = obj[i];
				if (inStr)
				{
					if (esc) { esc = false; continue; }
					if (c == '\\') { esc = true; continue; }
					if (c == '"') inStr = false;
					continue;
				}
				if (c == '"')
				{
					if (depth == 1 && i + want.Length <= obj.Length && string.CompareOrdinal(obj, i, want, 0, want.Length) == 0)
					{
						int j = i + want.Length;
						while (j < obj.Length && char.IsWhiteSpace(obj[j])) j++;
						if (j < obj.Length && obj[j] == ':')
						{
							j++;
							while (j < obj.Length && char.IsWhiteSpace(obj[j])) j++;
							vStart = j;
							if (j < obj.Length && obj[j] == '"')
							{
								j++;
								while (j < obj.Length && obj[j] != '"')
								{
									if (obj[j] == '\\' && j + 1 < obj.Length) j++;
									j++;
								}
								vEnd = (j < obj.Length) ? j + 1 : j;
								return true;
							}
							// 非字符串值（数字/布尔/对象）→ 扫到下一个顶层逗号或闭合
							int d2 = 0;
							while (j < obj.Length && obj[j] != '"')
							{
								char c2 = obj[j];
								if (c2 == '{' || c2 == '[') d2++;
								else if (c2 == '}' || c2 == ']') { if (d2 == 0) break; d2--; }
								else if (c2 == ',' && d2 == 0) break;
								else if (c2 == '"') break;
								j++;
							}
							vEnd = j;
							return vEnd > vStart;
						}
					}
					inStr = true;
					continue;
				}
				if (c == '{' || c == '[') { depth++; continue; }
				if (c == '}' || c == ']') { depth--; continue; }
			}
			return false;
		}

		/// <summary>读一行的顶层键名（形如 `"id": …`；不是键返回 false）。</summary>
		private static bool TryReadTopLevelKey(string line, out string key)
		{
			key = null;
			if (string.IsNullOrEmpty(line)) return false;
			int i = 0;
			if (line[i] == '{') i++;                       // 紧凑写法：行首可能是 '{'
			while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
			if (i >= line.Length || line[i] != '"') return false;
			i++;
			StringBuilder sb = new StringBuilder();
			while (i < line.Length && line[i] != '"')
			{
				if (line[i] == '\\' && i + 1 < line.Length) i++;
				sb.Append(line[i]);
				i++;
			}
			if (i >= line.Length) return false;
			i++;
			while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
			if (i >= line.Length || line[i] != ':') return false;
			key = sb.ToString();
			return true;
		}

		private static string StringTrim(string s)
		{
			return s == null ? null : s.Trim();
		}

		// ===== 内部小工具 =====

		private static string[] Split(string json, out string eol)
		{
			eol = (json != null && json.Contains("\r\n")) ? "\r\n" : "\n";
			return (json ?? "").Replace("\r\n", "\n").Split('\n');
		}

		private static string Join(List<string> lines, string eol)
		{
			StringBuilder sb = new StringBuilder();
			for (int i = 0; i < lines.Count; i++)
			{
				sb.Append(lines[i]);
				if (i < lines.Count - 1) sb.Append(eol);
			}
			return sb.ToString();
		}

		private static int Count(string s, char c)
		{
			int n = 0;
			for (int i = 0; i < s.Length; i++) if (s[i] == c) n++;
			return n;
		}
	}
}
