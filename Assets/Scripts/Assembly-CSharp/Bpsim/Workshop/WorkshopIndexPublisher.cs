using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace Bpsim.Workshop
{
	/// <summary>
	/// "立即上架"：客户端在**上传完成**或**编辑保存**之后，自己把条目写进仓库的 index.json
	/// （并把 zip / 封面 / 头像复制到 packs/，让 index 里的下载地址立刻可用）。
	///
	/// 为什么需要：index.json 原本由仓库侧的索引服务生成，客户端只读。该服务不在本机、
	/// 也不一定及时跑，于是"上传/改完信息"后列表里看不到变化。这里就地补上，做到保存即可见；
	/// 索引服务以后重跑也会得到同样的结果（字段一致），不会冲突。
	/// </summary>
	public static class WorkshopIndexPublisher
	{
		/// <summary>当前下载根地址（优先用已加载索引里的 baseUrl）。</summary>
		public static string BaseRoot()
		{
			WorkshopIndex idx = WorkshopService.Instance != null ? WorkshopService.Instance.Index : null;
			if (idx != null && !string.IsNullOrEmpty(idx.baseUrl)) return WorkshopEndpoints.Normalize(idx.baseUrl);
			return WorkshopEndpoints.GiteeDefaultRoot;
		}

		/// <summary>组件码：sha256(基准) 前 6 位十六进制转十进制（与 wpctl 同一算法）。</summary>
		public static string ComponentCode(string zipSha256, string id, string version, string url)
		{
			string basis = !string.IsNullOrEmpty(zipSha256)
				? zipSha256
				: (id + "@" + version + "@" + (url ?? ""));
			try
			{
				using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
				{
					byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(basis));
					StringBuilder sb = new StringBuilder(8);
					for (int i = 0; i < 4; i++) sb.Append(hash[i].ToString("x2"));
					return Convert.ToUInt32(sb.ToString().Substring(0, 6), 16).ToString();
				}
			}
			catch { return ""; }
		}

		/// <summary>拼一条 index.json 的 pack 对象（整段行，含 "{" 与 "}"）。</summary>
		public static string[] BuildEntryLines(
			string id, string name, string author, string version, string summary,
			long size, string sha256, string baseUrl,
			bool requiresScript, bool isSave,
			string contentType, string bpVersion, string devId, string componentCode,
			string coverUrl, string avatarUrl,
			WorkshopDeleteCred delete, WorkshopSaveInfo save)
		{
			string root = WorkshopEndpoints.Normalize(string.IsNullOrEmpty(baseUrl) ? GiteeDefaultRootSafe() : baseUrl);
			List<string> l = new List<string>();
			l.Add("    {");
			l.Add("      \"id\": " + J(id) + ",");
			l.Add("      \"name\": " + J(name) + ",");
			if (!string.IsNullOrEmpty(author)) l.Add("      \"author\": " + J(author) + ",");
			l.Add("      \"version\": " + J(version) + ",");
			l.Add("      \"summary\": " + J(summary ?? "") + ",");
			l.Add("      \"size\": " + size.ToString(CultureInfo.InvariantCulture) + ",");
			l.Add("      \"sha256\": " + J(sha256) + ",");
			l.Add("      \"url\": " + J(root + "packs/" + id + "-" + version + ".zip") + ",");
			l.Add("      \"affectsSimulation\": true,");
			l.Add("      \"multiplayerSafe\": false,");
			l.Add("      \"requiresScript\": " + (requiresScript ? "true" : "false") + ",");
			if (!string.IsNullOrEmpty(contentType)) l.Add("      \"contentType\": " + J(contentType) + ",");
			if (!string.IsNullOrEmpty(bpVersion)) l.Add("      \"bpVersion\": " + J(bpVersion) + ",");
			if (!string.IsNullOrEmpty(coverUrl)) l.Add("      \"coverUrl\": " + J(coverUrl) + ",");
			if (!string.IsNullOrEmpty(avatarUrl)) l.Add("      \"avatarUrl\": " + J(avatarUrl) + ",");
			if (!string.IsNullOrEmpty(devId)) l.Add("      \"devId\": " + J(devId) + ",");
			if (!string.IsNullOrEmpty(componentCode)) l.Add("      \"componentCode\": " + J(componentCode) + ",");

			string tail = "";
			if (delete != null && !string.IsNullOrEmpty(delete.hash))
			{
				tail += "      \"delete\": { \"algo\": " + J(delete.algo)
					+ ", \"iterations\": " + delete.iterations.ToString(CultureInfo.InvariantCulture)
					+ ", \"salt\": " + J(delete.salt)
					+ ", \"hash\": " + J(delete.hash) + " }";
			}
			if (isSave && save != null)
			{
				if (tail.Length > 0) tail += ",";
				tail += "\n      \"save\": { \"version\": " + J(save.version ?? "")
					+ ", \"level\": " + J(save.level ?? "")
					+ ", \"format\": " + J(string.IsNullOrEmpty(save.format) ? "csv" : save.format) + " }";
			}
			if (tail.Length > 0) l.Add(tail.StartsWith("\n") ? tail.Substring(1) : tail);

			// 最后一行不能带逗号
			int last = l.Count - 1;
			l[last] = l[last].TrimEnd().TrimEnd(',');
			l.Add("    }");
			return l.ToArray();
		}

		/// <summary>写一个 packs/ 下的文件（zip / 封面 / 头像）。</summary>
		public static IEnumerator PutPacksFile(string repoPath, byte[] bytes, string message, Action<bool, string> done,
			WorkshopPublishTarget target = WorkshopPublishTarget.Bpsim)
		{
			Dictionary<string, string> tree = null;
			yield return WorkshopGiteeApi.FetchTree(delegate (Dictionary<string, string> t) { tree = t; }, target);
			string sha = (tree != null && tree.ContainsKey(repoPath)) ? tree[repoPath] : null;

			bool ok = false;
			string msg = null;
			yield return WorkshopGiteeApi.PutFile(repoPath, bytes, message, WorkshopEndpoints.BranchFor(target), sha, null,
				delegate (bool o, string m) { ok = o; msg = m; }, target);
			if (done != null) done(ok, msg);
		}

		/// <summary>读 index.json → 改文本 → 推回。</summary>
		public static IEnumerator PatchIndex(Func<string, string> transform, string message, Action<bool, string> done,
			WorkshopPublishTarget target = WorkshopPublishTarget.Bpsim)
		{
			string lastMsg = null;
			for (int attempt = 0; attempt < 3; attempt++)
			{
				if (attempt > 0) yield return new WaitForSecondsRealtime(1.5f);

				// Pair each edit with the revision of the same response.
				string text = null;
				string sha = null;
				yield return WorkshopGiteeApi.ReadIndex((content, revision) => { text = content; sha = revision; }, target);
				if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(sha))
				{
					lastMsg = WorkshopPlatform.Text("读不到 index.json", "cannot read index.json");
					continue;
				}
				string patched;
				try { patched = transform?.Invoke(text); }
				catch (Exception e)
				{
					done?.Invoke(false, e.Message);
					yield break;
				}
				if (string.IsNullOrEmpty(patched) || string.Equals(patched, text, StringComparison.Ordinal))
				{
					done?.Invoke(false, WorkshopPlatform.Text("索引未变化", "index unchanged"));
					yield break;
				}

				bool ok = false;
				string msg = null;
				yield return WorkshopGiteeApi.PutFile("index.json", Encoding.UTF8.GetBytes(patched), message,
					WorkshopEndpoints.BranchFor(target), sha, null, delegate (bool o, string m) { ok = o; msg = m; }, target);
				if (ok)
				{
					if (done != null) done(true, msg);
					yield break;
				}
				lastMsg = msg;
			}
			if (done != null) done(false, lastMsg);
		}

		/// <summary>上传完成后"立即上架"：写 packs/ 下的下载文件 + 把条目写进 index.json。</summary>
		public static IEnumerator PublishNew(WorkshopUploadJob job, Action<bool, string> done)
			=> PublishNew(job, done, job.publishTarget, false);

		internal static IEnumerator PublishNew(WorkshopUploadJob job, Action<bool, string> done,
			WorkshopPublishTarget target, bool protectExisting)
		{
			string root = WorkshopEndpoints.PublishRoot(target);
			string zipPacks = "packs/" + job.id + "-" + job.version + ".zip";
			string coverPacks = "packs/" + job.id + "-" + job.version + ".png";
			string avatarPacks = "packs/" + job.id + "-" + job.version + ".avatar.png";

			bool ok = false;
			string msg = null;

			// 1) 下载文件先就位（索引里一旦写了地址就必须能下载到）
			if (job.zipBytes != null && job.zipBytes.Length > 0)
			{
				yield return PutPacksFile(zipPacks, job.zipBytes, WorkshopPlatform.Text("上架: ", "publish: ") + job.id, delegate (bool o, string m) { ok = o; msg = m; }, target);
				if (!ok) { if (done != null) done(false, WorkshopPlatform.Text("写包体失败: ", "write pack failed: ") + msg); yield break; }
			}
			if (job.coverPng != null)
			{
				ok = false;
				yield return PutPacksFile(coverPacks, job.coverPng, WorkshopPlatform.Text("上架: ", "publish: ") + job.id + " cover", delegate (bool o, string m) { ok = o; msg = m; }, target);
				if (!ok) { if (done != null) done(false, WorkshopPlatform.Text("写封面失败: ", "write cover failed: ") + msg); yield break; }
			}
			if (job.avatarPng != null)
			{
				ok = false;
				yield return PutPacksFile(avatarPacks, job.avatarPng, WorkshopPlatform.Text("上架: ", "publish: ") + job.id + " avatar", delegate (bool o, string m) { ok = o; msg = m; }, target);
				if (!ok) { if (done != null) done(false, WorkshopPlatform.Text("写头像失败: ", "write avatar failed: ") + msg); yield break; }
			}

			// 2) 写索引条目
			string sha256 = WorkshopPublisher.Sha256Hex(job.zipBytes);
			long size = job.zipBytes != null ? job.zipBytes.Length : 0;
			bool isSave = string.Equals(job.contentType, "save", StringComparison.OrdinalIgnoreCase);
			WorkshopSaveInfo saveInfo = null;
			if (isSave)
			{
				saveInfo = new WorkshopSaveInfo();
				saveInfo.version = job.saveVersion ?? "";
				saveInfo.level = job.saveLevel ?? "";
				saveInfo.format = job.saveFormat ?? "csv";
			}

			string[] entry = BuildEntryLines(
				job.id, job.name, job.author, job.version, job.summary,
				size, sha256, root, !isSave, isSave,
				job.contentType, job.bpVersion, WorkshopProfile.DevId,
				ComponentCode(sha256, job.id, job.version, root + zipPacks),
				job.coverPng != null ? (root + coverPacks) : null,
				job.avatarPng != null ? (root + avatarPacks) : null,
				job.delete, saveInfo);

			string capturedId = job.id;
			bool okIndex = false;
			bool alreadyPublished = false;
			string msgIndex = null;
			yield return PatchIndex(delegate (string json)
			{
				if (protectExisting)
				{
					string error = WorkshopPublisher.CheckIndexForSubmission(json, job, sha256, out alreadyPublished);
					if (error != null) throw new InvalidOperationException(error);
					if (alreadyPublished) return json;
				}
				string outJson;
				return WorkshopIndexPatch.UpsertPack(json, capturedId, entry, out outJson) ? outJson : null;
			}, WorkshopPlatform.Text("上架: ", "publish: ") + job.id, delegate (bool o, string m) { okIndex = o; msgIndex = m; }, target);

			if (done != null) done(okIndex || alreadyPublished, (okIndex || alreadyPublished) ? null : msgIndex);
		}

		/// <summary>编辑保存后：更新 packs/ 里的封面（若有）＋ 把 index.json 里该条目的文字信息改掉。</summary>
		public static IEnumerator UpdateEntry(WorkshopPack p, string name, string summary, string author,
			string contentType, string bpVersion, bool hasNewCover, byte[] coverPng, Action<bool, string> done)
		{
			if (p == null) { if (done != null) done(false, "no pack"); yield break; }

			if (hasNewCover && coverPng != null && coverPng.Length > 0)
			{
				bool okCover = false;
				string msgCover = null;
				yield return PutPacksFile("packs/" + p.id + "-" + p.version + ".png", coverPng,
					WorkshopPlatform.Text("编辑: ", "edit: ") + p.id + " cover", delegate (bool o, string m) { okCover = o; msgCover = m; });
				if (!okCover) { if (done != null) done(false, WorkshopPlatform.Text("写封面失败: ", "write cover failed: ") + msgCover); yield break; }
			}

			string id = p.id;
			List<KeyValuePair<string, string>> fields = new List<KeyValuePair<string, string>>();
			fields.Add(new KeyValuePair<string, string>("name", WorkshopPublisher.JsonString(name)));
			fields.Add(new KeyValuePair<string, string>("summary", WorkshopPublisher.JsonString(summary ?? "")));
			if (!string.IsNullOrEmpty(author)) fields.Add(new KeyValuePair<string, string>("author", WorkshopPublisher.JsonString(author)));
			if (!string.IsNullOrEmpty(contentType)) fields.Add(new KeyValuePair<string, string>("contentType", WorkshopPublisher.JsonString(contentType)));
			// 适配版本：空串也要写（多选可全不选 = 未标注，需要能覆盖掉旧值）
			fields.Add(new KeyValuePair<string, string>("bpVersion", WorkshopPublisher.JsonString(bpVersion ?? "")));

			bool ok = false;
			string msg = null;
			yield return PatchIndex(delegate (string json)
			{
				string cur = json;
				if (!WorkshopIndexPatch.HasPack(cur, id)) return null;   // 不在索引里就交给索引服务
				for (int i = 0; i < fields.Count; i++)
				{
					string next;
					if (!WorkshopIndexPatch.SetPackField(cur, id, fields[i].Key, fields[i].Value, out next)) return null;
					cur = next;
				}
				return cur;
			}, WorkshopPlatform.Text("编辑: ", "edit: ") + id, delegate (bool o, string m) { ok = o; msg = m; });

			if (done != null) done(ok, msg);
		}

		/// <summary>
		/// 「修复索引」：把**仓库里存在、index.json 里却缺**的包补进索引。
		///
		/// 缺条目的成因通常是"写索引"那一步失败过（Gitee 限流 502/403、或上传中途页面被关掉导致协程被掐断），
		/// 于是包体明明在仓库里、列表里却一直看不到。
		///
		/// 做法：取整棵树 → 找出 `cache/&lt;id&gt;/&lt;版本&gt;/pack.json` 但索引里没有的包 →
		/// 读它的 pack.json、**下载包体算 sha256**（索引里的 sha256 是下载端完整性校验的硬要求，省不掉）→
		/// 拼出条目（包体不在 packs/ 就顺手补上；封面/头像只在 packs/ 已有时才写上）→ 一次性写回 index.json。
		/// </summary>
		public static IEnumerator ReconcileWithRepo(Action<string> status, Action<bool, string, int> done)
		{
			string root = BaseRoot();

			// 1) 整棵树（限流时重试一次）
			Dictionary<string, string> tree = null;
			for (int attempt = 0; attempt < 2; attempt++)
			{
				if (attempt > 0) yield return new WaitForSecondsRealtime(1.5f);
				Dictionary<string, string> fetched = null;
				yield return WorkshopGiteeApi.FetchTree(delegate (Dictionary<string, string> t) { fetched = t; });
				if (fetched != null && fetched.Count > 0) { tree = fetched; break; }
			}
			if (tree == null || tree.Count == 0)
			{
				if (done != null) done(false, WorkshopPlatform.Text("读不到仓库文件列表（网络/限流）", "cannot read the repo file list"), 0);
				yield break;
			}

			// 2) 当前索引里已有的 id@版本
			string indexUrl = WorkshopEndpoints.GiteeDefaultRoot + "index.json?t=" + DateTime.UtcNow.Ticks;
			string indexText = null;
			yield return WorkshopService.Fetch(indexUrl, delegate (string t) { indexText = t; }, null);
			HashSet<string> have = new HashSet<string>();
			if (!string.IsNullOrEmpty(indexText))
			{
				WorkshopIndex idx = WorkshopService.TryParse(indexText);
				if (idx != null && idx.packs != null)
				{
					for (int i = 0; i < idx.packs.Count; i++)
					{
						WorkshopPack q = idx.packs[i];
						if (q != null && !string.IsNullOrEmpty(q.id)) have.Add(q.id + "@" + q.version);
					}
				}
			}

			// 3) 逐个补
			List<string> packJsonPaths = new List<string>();
			foreach (KeyValuePair<string, string> kv in tree)
			{
				if (kv.Key.StartsWith("cache/", StringComparison.Ordinal)
					&& kv.Key.EndsWith("/pack.json", StringComparison.Ordinal))
				{
					packJsonPaths.Add(kv.Key);
				}
			}
			packJsonPaths.Sort();

			List<string[]> newEntries = new List<string[]>();
			List<string> newIds = new List<string>();
			int failed = 0;

			for (int i = 0; i < packJsonPaths.Count; i++)
			{
				string packJsonPath = packJsonPaths[i];
				string rel = packJsonPath.Substring("cache/".Length);          // <id>/<版本>/pack.json
				int slash = rel.IndexOf('/');
				if (slash <= 0) continue;
				string dirId = rel.Substring(0, slash);
				string rest = rel.Substring(slash + 1);
				int slash2 = rest.IndexOf('/');
				string dirVer = (slash2 > 0) ? rest.Substring(0, slash2) : rest;
				if (have.Contains(dirId + "@" + dirVer)) continue;             // 已在索引里

				if (status != null) status(WorkshopPlatform.Text("补索引：", "fix index: ") + dirId + " …");

				string metaText = null;
				yield return WorkshopService.Fetch(root + packJsonPath + "?t=" + DateTime.UtcNow.Ticks,
					delegate (string t) { metaText = t; }, null);
				if (string.IsNullOrEmpty(metaText)) { failed++; continue; }

				WorkshopPack meta = null;
				try { meta = Newtonsoft.Json.JsonConvert.DeserializeObject<WorkshopPack>(metaText); }
				catch (Exception ex) { Debug.LogWarning("[Workshop] 补索引：解析 pack.json 失败 " + packJsonPath + ": " + ex.Message); }
				if (meta == null) { failed++; continue; }

				string id = string.IsNullOrEmpty(meta.id) ? dirId : meta.id;
				string version = string.IsNullOrEmpty(meta.version) ? dirVer : meta.version;
				if (have.Contains(id + "@" + version)) continue;
				if (!WorkshopPublisher.IsValidId(id) || !WorkshopPublisher.IsValidVersion(version)) { failed++; continue; }

				// 包体：优先 pack.json 里的 file，其次目录下第一个 zip
				string cacheDir = "cache/" + dirId + "/" + dirVer + "/";
				string zipName = !string.IsNullOrEmpty(meta.file) ? meta.file : (id + "-" + version + ".zip");
				string cacheZip = cacheDir + zipName;
				if (!tree.ContainsKey(cacheZip))
				{
					string found = null;
					foreach (KeyValuePair<string, string> kv in tree)
					{
						if (kv.Key.StartsWith(cacheDir, StringComparison.Ordinal)
							&& kv.Key.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
						{
							found = kv.Key;
							break;
						}
					}
					if (string.IsNullOrEmpty(found)) { failed++; continue; }
					cacheZip = found;
				}

				// 下载包体算 sha256（索引里必须有可信哈希）
				byte[] zipBytes = null;
				yield return WorkshopService.FetchBytes(root + cacheZip + "?t=" + DateTime.UtcNow.Ticks,
					delegate (byte[] b) { zipBytes = b; }, null);
				if (zipBytes == null || zipBytes.Length == 0) { failed++; continue; }

				string sha256 = WorkshopPublisher.Sha256Hex(zipBytes);
				long size = zipBytes.Length;

				// 下载地址指向 packs/，包体不在那儿就补一份
				string packsZip = "packs/" + id + "-" + version + ".zip";
				if (!tree.ContainsKey(packsZip))
				{
					bool okZip = false;
					yield return PutPacksFile(packsZip, zipBytes, WorkshopPlatform.Text("补索引: ", "fix index: ") + id,
						delegate (bool o, string m) { okZip = o; });
					if (!okZip) { failed++; continue; }
				}

				// 封面/头像：只在 packs/ 里已经有的时候才写进条目（没封面不影响使用）
				string coverPacks = "packs/" + id + "-" + version + ".png";
				string avatarPacks = "packs/" + id + "-" + version + ".avatar.png";
				string coverUrl = tree.ContainsKey(coverPacks) ? (root + coverPacks) : null;
				string avatarUrl = tree.ContainsKey(avatarPacks) ? (root + avatarPacks) : null;

				bool isSave = string.Equals(meta.contentType, "save", StringComparison.OrdinalIgnoreCase)
					|| (meta.save != null && !string.IsNullOrEmpty(meta.save.level));

				string[] entry = BuildEntryLines(
					id, meta.name, meta.author, version, meta.summary,
					size, sha256, root, !isSave, isSave,
					meta.contentType, meta.bpVersion, meta.devId,
					ComponentCode(sha256, id, version, root + packsZip),
					coverUrl, avatarUrl, meta.delete, meta.save);

				newEntries.Add(entry);
				newIds.Add(id);
				have.Add(id + "@" + version);
			}

			if (newEntries.Count == 0)
			{
				if (done != null) done(failed == 0, failed == 0
					? WorkshopPlatform.Text("索引已是最新，无需修复", "the index is up to date")
					: (WorkshopPlatform.Text("有 ", "failed on ") + failed + WorkshopPlatform.Text(" 个包读不出来（网络/限流），稍后再试", " pack(s) (network/rate limit), try again later")), 0);
				yield break;
			}

			bool okIdx = false;
			string msgIdx = null;
			yield return PatchIndex(delegate (string json)
			{
				string cur = json;
				for (int i = 0; i < newEntries.Count; i++)
				{
					string next;
					if (!WorkshopIndexPatch.UpsertPack(cur, newIds[i], newEntries[i], out next)) return null;
					cur = next;
				}
				return cur;
			}, WorkshopPlatform.Text("修复索引: 补条目 ", "fix index: add ") + newEntries.Count,
				delegate (bool o, string m) { okIdx = o; msgIdx = m; });

			if (done != null) done(okIdx, okIdx
				? (WorkshopPlatform.Text("已补进索引 ", "added to the index: ") + newEntries.Count + WorkshopPlatform.Text(" 条", " item(s)"))
				: msgIdx, newEntries.Count);
		}

		private static string GiteeDefaultRootSafe()
		{
			return WorkshopEndpoints.GiteeDefaultRoot;
		}

		private static string J(string value)
		{
			return WorkshopPublisher.JsonString(value);
		}
	}
}
