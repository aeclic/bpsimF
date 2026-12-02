using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace Bpsim.Workshop
{
	/// <summary>git/trees 的条目（只取需要的三个字段）。</summary>
	[Serializable]
	public sealed class GiteeTreeEntry
	{
		public string path;
		public string type;
		public string sha;
	}

	/// <summary>git/trees 的响应。</summary>
	[Serializable]
	public sealed class GiteeTreeFile
	{
		public List<GiteeTreeEntry> tree = new List<GiteeTreeEntry>();
		public bool truncated;
	}

	/// <summary>
	/// Gitee OpenAPI v5 的最小封装（协程版）。
	/// 用到的写接口（契约 §5 已核实）：
	///  - POST   /v5/repos/{owner}/{repo}/branches              （建分支）
	///  - POST   /v5/repos/{owner}/{repo}/contents/{path}       （新建文件，**不带 sha**）
	///  - PUT    /v5/repos/{owner}/{repo}/contents/{path}       （更新文件，**必须带 sha**）
	///  - DELETE /v5/repos/{owner}/{repo}/contents/{path}       （删除文件，需 sha）
	///  - POST   /v5/repos/{owner}/{repo}/pulls                 （建 PR）
	/// </summary>
	public static class WorkshopGiteeApi
	{
		public const string ApiBase = "https://gitee.com/api/v5";

		public static string Owner { get { return WorkshopEndpoints.Owner; } }
		public static string Repo { get { return WorkshopEndpoints.Repo; } }
		public static string BaseBranch { get { return WorkshopEndpoints.Branch; } }

		/// <summary>令牌是否可用（解密成功且非空）。</summary>
		public static bool HasToken { get { return !string.IsNullOrEmpty(WorkshopToken.GiteeAccessToken()); } }

		// ===== 读 =====

		/// <summary>取某文件在当前分支的 sha；不存在/出错回调 null。</summary>
		public static IEnumerator GetFileSha(string path, Action<string> onDone, WorkshopPublishTarget target = WorkshopPublishTarget.Bpsim)
		{
			string url = ContentsUrl(path, target) + "?ref=" + WorkshopEndpoints.BranchFor(target);
			using (UnityWebRequest req = UnityWebRequest.Get(url))
			{
				Authorize(req, WorkshopToken.GiteeAccessToken(target), target);
				req.timeout = 30;
				yield return req.SendWebRequest();
				if (req.result == UnityWebRequest.Result.Success && req.downloadHandler != null)
				{
					if (onDone != null) onDone(ExtractJsonString(req.downloadHandler.text, "sha"));
					yield break;
				}

				if (onDone != null) onDone(null);
			}
		}

		internal static IEnumerator ReadIndex(Action<string, string> done, WorkshopPublishTarget target = WorkshopPublishTarget.Bpsim)
		{
			string url = ContentsUrl("index.json", target) + "?ref=" + WorkshopEndpoints.BranchFor(target);
			using var request = UnityWebRequest.Get(url);
			Authorize(request, WorkshopToken.GiteeAccessToken(target), target);
			request.SetRequestHeader("Cache-Control", "no-cache");
			request.timeout = 30;
			yield return request.SendWebRequest();
			string content = null;
			string sha = null;
			if (request.result == UnityWebRequest.Result.Success)
			{
				try
				{
					var file = JObject.Parse(request.downloadHandler.text);
					sha = (string)file["sha"];
					content = Encoding.UTF8.GetString(Convert.FromBase64String((string)file["content"] ?? ""));
				}
				catch (JsonException) { }
				catch (FormatException) { }
			}
			done(content, sha);
		}

		// ===== 写 =====

		public static IEnumerator CreateBranch(string branchName, Action<bool, string> done)
		{
			string token = WorkshopToken.GiteeAccessToken();
			string url = ApiBase + "/repos/" + Owner + "/" + Repo + "/branches?access_token=" + token;
			string body = "{\"refs\":" + Quote(BaseBranch)
				+ ",\"branch_name\":" + Quote(branchName)
				+ ",\"access_token\":" + Quote(token) + "}";
			yield return Send("POST", url, body, null, done);
		}

		/// <summary>写文件：existingSha 为空 → 新建(POST)，否则更新(PUT)。progress 为 0..1 上传进度。</summary>
		public static IEnumerator PutFile(string path, byte[] content, string message, string branch, string existingSha, Action<float> progress, Action<bool, string> done,
			WorkshopPublishTarget target = WorkshopPublishTarget.Bpsim)
		{
			string token = WorkshopToken.GiteeAccessToken(target);
			string url = ContentsUrl(path, target);
			bool github = target == WorkshopPublishTarget.SimGitHub;
			string method = github || !string.IsNullOrEmpty(existingSha) ? "PUT" : "POST";

			StringBuilder sb = new StringBuilder();
			sb.Append('{');
			sb.Append("\"content\":").Append(Quote(Convert.ToBase64String(content)));
			sb.Append(",\"message\":").Append(Quote(message));
			sb.Append(",\"branch\":").Append(Quote(branch));
			if (!github) sb.Append(",\"access_token\":").Append(Quote(token));
			if (!string.IsNullOrEmpty(existingSha))
			{
				sb.Append(",\"sha\":").Append(Quote(existingSha));
			}
			sb.Append('}');

			yield return Send(method, url, sb.ToString(), progress, done, token, target);
		}

		public static IEnumerator DeleteFile(string path, string sha, string message, string branch, Action<bool, string> done)
		{
			string token = WorkshopToken.GiteeAccessToken();
			string url = ContentsUrl(path) + "?access_token=" + token;
			string body = "{\"sha\":" + Quote(sha)
				+ ",\"message\":" + Quote(message)
				+ ",\"branch\":" + Quote(branch)
				+ ",\"access_token\":" + Quote(token) + "}";
			yield return Send("DELETE", url, body, null, done);
		}

		public static IEnumerator CreatePull(string title, string head, string bodyText, Action<bool, string> done)
		{
			string token = WorkshopToken.GiteeAccessToken();
			string url = ApiBase + "/repos/" + Owner + "/" + Repo + "/pulls?access_token=" + token;
			string body = "{\"title\":" + Quote(title)
				+ ",\"head\":" + Quote(head)
				+ ",\"base\":" + Quote(BaseBranch)
				+ ",\"body\":" + Quote(bodyText) + "}";
			yield return Send("POST", url, body, null, done);
		}

		/// <summary>
		/// 合并 Pull Request（令牌需带 pull_requests 权限）。
		/// merge_method: merge / rebase / squash；pruneSourceBranch=true 时合并后删除源分支。
		/// </summary>
		public static IEnumerator MergePull(long number, string mergeMethod, bool pruneSourceBranch, Action<bool, string> done)
		{
			string token = WorkshopToken.GiteeAccessToken();
			string url = ApiBase + "/repos/" + Owner + "/" + Repo + "/pulls/" + number + "/merge?access_token=" + token;
			string body = "{\"merge_method\":" + Quote(string.IsNullOrEmpty(mergeMethod) ? "merge" : mergeMethod)
				+ ",\"prune_source_branch\":" + (pruneSourceBranch ? "true" : "false") + "}";
			yield return Send("PUT", url, body, null, done);
		}

		/// <summary>
		/// 审查通过（force=true 强制通过）。仓库若要求"合并前须审查"，不通过就合不了（405）。
		/// 实测：该接口只吃表单编码，传 JSON 会 400。
		/// </summary>
		public static IEnumerator ReviewPull(long number, Action<bool, string> done)
		{
			string token = WorkshopToken.GiteeAccessToken();
			string url = ApiBase + "/repos/" + Owner + "/" + Repo + "/pulls/" + number + "/review?access_token=" + token;
			yield return SendForm("POST", url, "force=true", done);
		}

		/// <summary>测试通过（force=true 强制通过）。仓库若要求"合并前须测试"，同样缺一不可。</summary>
		public static IEnumerator TestPull(long number, Action<bool, string> done)
		{
			string token = WorkshopToken.GiteeAccessToken();
			string url = ApiBase + "/repos/" + Owner + "/" + Repo + "/pulls/" + number + "/test?access_token=" + token;
			yield return SendForm("POST", url, "force=true", done);
		}

		/// <summary>从 JSON 文本里取一个整数字段（取不到返回 0）。用于拿建 PR 返回的 number。</summary>
		public static long ExtractJsonLong(string json, string field)
		{
			if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(field)) return 0;
			string needle = "\"" + field + "\"";
			int index = json.IndexOf(needle, StringComparison.Ordinal);
			if (index < 0) return 0;
			index = json.IndexOf(':', index + needle.Length);
			if (index < 0) return 0;
			index++;
			while (index < json.Length && char.IsWhiteSpace(json[index])) index++;
			long value = 0;
			bool any = false;
			while (index < json.Length && json[index] >= '0' && json[index] <= '9')
			{
				value = value * 10 + (json[index] - '0');
				any = true;
				index++;
			}
			return any ? value : 0;
		}

		/// <summary>
		/// 在「打开中的 PR」里按源分支名找 PR 编号（找不到返回 0）。
		/// 建 PR 的响应若没带 number，用它兜底。
		/// </summary>
		public static IEnumerator FindOpenPullNumber(string headBranch, Action<long> onDone)
		{
			if (string.IsNullOrEmpty(headBranch)) { if (onDone != null) onDone(0); yield break; }
			string token = WorkshopToken.GiteeAccessToken();
			string url = ApiBase + "/repos/" + Owner + "/" + Repo + "/pulls?state=open&per_page=100&access_token=" + token;
			using (UnityWebRequest req = UnityWebRequest.Get(url))
			{
				req.timeout = 30;
				yield return req.SendWebRequest();
				long number = 0;
				if (req.result == UnityWebRequest.Result.Success && req.downloadHandler != null)
				{
					string text = req.downloadHandler.text;
					// 列表里每个 PR 的字段顺序是 ... "number":N ... 然后才是 "head":{... "ref":"<branch>" ...}
					int refIndex = text.IndexOf("\"ref\":\"" + headBranch + "\"", StringComparison.Ordinal);
					if (refIndex > 0)
					{
						int numIndex = text.LastIndexOf("\"number\":", refIndex, StringComparison.Ordinal);
						if (numIndex >= 0)
						{
							int i = numIndex + 9;
							while (i < text.Length && (text[i] < '0' || text[i] > '9')) i++;
							long v = 0;
							bool any = false;
							while (i < text.Length && text[i] >= '0' && text[i] <= '9')
							{
								v = v * 10 + (text[i] - '0');
								any = true;
								i++;
							}
							if (any) number = v;
						}
					}
				}
				if (onDone != null) onDone(number);
			}
		}

		// ===== 底层 =====

		/// <summary>
		/// 一次取回 master 的整棵树（path → blob sha，只含 blob）。
		/// 用它判断"文件是否存在 / 取删除所需的 sha"，比逐个 GET contents 可靠得多：
		/// contents GET 在文件 >1MB 或触发限流时会失败（此前正是因此删不掉大包体）。
		/// 失败时回调空表。
		/// </summary>
		public static IEnumerator FetchTree(Action<Dictionary<string, string>> onDone, WorkshopPublishTarget target = WorkshopPublishTarget.Bpsim)
		{
			string url = RepositoryApiUrl(target) + "/git/trees/" + WorkshopEndpoints.BranchFor(target) + "?recursive=1";
			Dictionary<string, string> map = new Dictionary<string, string>();
			using (UnityWebRequest req = UnityWebRequest.Get(url))
			{
				Authorize(req, WorkshopToken.GiteeAccessToken(target), target);
				req.timeout = 60;
				yield return req.SendWebRequest();
				if (req.result == UnityWebRequest.Result.Success && req.downloadHandler != null)
				{
					try
					{
						GiteeTreeFile file = Newtonsoft.Json.JsonConvert.DeserializeObject<GiteeTreeFile>(req.downloadHandler.text);
						if (file != null && file.tree != null)
						{
							for (int i = 0; i < file.tree.Count; i++)
							{
								GiteeTreeEntry e = file.tree[i];
								if (e != null && !string.IsNullOrEmpty(e.path) && e.type == "blob")
								{
									map[e.path] = e.sha;
								}
							}
						}
					}
					catch (Exception ex)
					{
						Debug.LogWarning("[Workshop] 解析 git/trees 失败: " + ex.Message);
					}
				}
				else
				{
					Debug.LogWarning("[Workshop] 取 git/trees 失败: " + req.error);
				}
			}
			if (onDone != null) onDone(map);
		}

		private static string ContentsUrl(string path, WorkshopPublishTarget target = WorkshopPublishTarget.Bpsim)
		{
			return RepositoryApiUrl(target) + "/contents/" + path;
		}

		private static string RepositoryApiUrl(WorkshopPublishTarget target) =>
			target == WorkshopPublishTarget.SimGitHub ? "https://api.github.com/repos/" + Owner + "/" + Repo
				: ApiBase + "/repos/" + WorkshopEndpoints.GiteeRepository(target);

		private static void Authorize(UnityWebRequest request, string token, WorkshopPublishTarget target)
		{
			bool github = target == WorkshopPublishTarget.SimGitHub;
			if (github)
			{
				request.SetRequestHeader("User-Agent", "Sim-Workshop");
				request.SetRequestHeader("Accept", "application/vnd.github+json");
			}
			if (!string.IsNullOrEmpty(token))
			{
				request.redirectLimit = 0;
				request.SetRequestHeader("Authorization", (github ? "Bearer " : "token ") + token);
			}
		}

		/// <summary>发送表单编码请求（审查/测试这类接口只认 form-urlencoded，不能发 JSON）。</summary>
		private static IEnumerator SendForm(string method, string url, string formBody, Action<bool, string> done)
		{
			byte[] payload = Encoding.UTF8.GetBytes(formBody ?? "");
			using (UnityWebRequest req = new UnityWebRequest(url, method))
			{
				req.timeout = 60;
				req.uploadHandler = new UploadHandlerRaw(payload);
				req.downloadHandler = new DownloadHandlerBuffer();
				req.SetRequestHeader("Content-Type", "application/x-www-form-urlencoded");
				req.SetRequestHeader("Accept", "application/json");
				yield return req.SendWebRequest();

				string text = req.downloadHandler != null ? req.downloadHandler.text : null;
				if (req.result == UnityWebRequest.Result.Success)
				{
					if (done != null) done(true, text);
					yield break;
				}

				string message = ExtractJsonString(text, "message");
				if (string.IsNullOrEmpty(message)) message = req.error;
				if (done != null) done(false, "HTTP " + req.responseCode + " · " + message);
			}
		}

		private static IEnumerator Send(string method, string url, string jsonBody, Action<float> progress, Action<bool, string> done, string token = null,
			WorkshopPublishTarget target = WorkshopPublishTarget.Bpsim)
		{
			byte[] payload = Encoding.UTF8.GetBytes(jsonBody ?? "{}");
			using (UnityWebRequest req = new UnityWebRequest(url, method))
			{
				req.timeout = 120;
				req.uploadHandler = new UploadHandlerRaw(payload);
				req.downloadHandler = new DownloadHandlerBuffer();
				req.SetRequestHeader("Content-Type", "application/json");
				req.SetRequestHeader("Accept", "application/json");
				Authorize(req, token, target);

				UnityWebRequestAsyncOperation op = req.SendWebRequest();
				while (!op.isDone)
				{
					if (progress != null) progress(Mathf.Clamp01(req.uploadProgress));
					yield return null;
				}
				if (progress != null) progress(1f);

				string text = req.downloadHandler != null ? req.downloadHandler.text : null;
				if (req.result == UnityWebRequest.Result.Success)
				{
					if (done != null) done(true, text);
					yield break;
				}

				string message = ExtractJsonString(text, "message");
				if (string.IsNullOrEmpty(message)) message = req.error;
				if (done != null) done(false, "HTTP " + req.responseCode + " · " + message);
			}
		}

		private static string Quote(string value)
		{
			if (value == null) return "\"\"";
			StringBuilder sb = new StringBuilder(value.Length + 8);
			sb.Append('"');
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
					case '\b': sb.Append("\\b"); break;
					case '\f': sb.Append("\\f"); break;
					default:
						if (c < 0x20)
						{
							sb.Append("\\u").Append(((int)c).ToString("x4"));
						}
						else
						{
							sb.Append(c);
						}
						break;
				}
			}
			sb.Append('"');
			return sb.ToString();
		}

		/// <summary>从 JSON 文本里粗略取某个字符串字段（够用即可，避免引入完整解析）。</summary>
		private static string ExtractJsonString(string json, string field)
		{
			if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(field)) return null;
			string needle = "\"" + field + "\"";
			int index = json.IndexOf(needle, StringComparison.Ordinal);
			if (index < 0) return null;
			index = json.IndexOf(':', index + needle.Length);
			if (index < 0) return null;
			index++;
			while (index < json.Length && char.IsWhiteSpace(json[index])) index++;
			if (index >= json.Length || json[index] != '"') return null;
			index++;
			StringBuilder sb = new StringBuilder();
			while (index < json.Length)
			{
				char c = json[index];
				if (c == '\\' && index + 1 < json.Length)
				{
					index++;
					char e = json[index];
					switch (e)
					{
						case 'n': sb.Append('\n'); break;
						case 'r': sb.Append('\r'); break;
						case 't': sb.Append('\t'); break;
						case '"': sb.Append('"'); break;
						case '\\': sb.Append('\\'); break;
						case '/': sb.Append('/'); break;
						default: sb.Append(e); break;
					}
					index++;
					continue;
				}
				if (c == '"') break;
				sb.Append(c);
				index++;
			}
			return sb.ToString();
		}
	}
}
