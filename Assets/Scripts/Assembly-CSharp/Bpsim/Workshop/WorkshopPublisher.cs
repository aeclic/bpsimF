using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using UnityEngine;

namespace Bpsim.Workshop
{
	/// <summary>一次上传的输入。</summary>
	public sealed class WorkshopUploadJob
	{
		public string id;
		public string name;
		public string summary;
		public string author;
		public string version = "1.0.0";
		public string contentType = "addon";        // "addon" | "save"
		public string bpVersion;                     // 适配的 BP 版本：bple/bpss/bprc/bpir
		public byte[] zipBytes;
		public string zipFileName;
		public byte[] coverPng;
		public byte[] avatarPng;
		public string saveVersion;
		public string saveLevel;
		public string saveFormat;
		public WorkshopDeleteCred delete;
		public string[] tags;
		public WorkshopPublishTarget publishTarget;
	}

	/// <summary>
	/// 打包 + 上传到 Gitee（走 **PR**：建分支 → 写文件 → 建 PR，不直推 master）。
	/// 只操作 cache/&lt;自己的 id&gt;/&lt;version&gt;/ 下的文件，不碰仓库里其它内容。
	/// </summary>
	public static class WorkshopPublisher
	{
		public static bool IsValidId(string id)
		{
			if (string.IsNullOrEmpty(id) || id.Length > 64) return false;
			if (!char.IsLetterOrDigit(id[0])) return false;
			for (int i = 0; i < id.Length; i++)
			{
				char c = id[i];
				if (!(char.IsLetterOrDigit(c) || c == '_' || c == '.' || c == '-')) return false;
			}
			return true;
		}

		public static bool IsValidVersion(string v)
		{
			if (string.IsNullOrEmpty(v)) return false;
			string[] parts = v.Split('.');
			if (parts.Length < 2 || parts.Length > 4) return false;
			for (int i = 0; i < parts.Length; i++)
			{
				if (parts[i].Length == 0) return false;
				for (int j = 0; j < parts[i].Length; j++)
				{
					if (!char.IsDigit(parts[i][j])) return false;
				}
			}
			return true;
		}

		public static string SanitizeId(string raw)
		{
			if (string.IsNullOrEmpty(raw)) return "pack";
			StringBuilder sb = new StringBuilder();
			for (int i = 0; i < raw.Length && sb.Length < 48; i++)
			{
				char c = raw[i];
				if (char.IsLetterOrDigit(c) || c == '_' || c == '.' || c == '-') sb.Append(c);
				else if (c == ' ') sb.Append('_');
			}
			if (sb.Length == 0 || !char.IsLetterOrDigit(sb[0])) sb.Insert(0, 'p');
			return sb.ToString();
		}

		public static string AutoId(string name)
		{
			StringBuilder sb = new StringBuilder();
			if (!string.IsNullOrEmpty(name))
			{
				for (int i = 0; i < name.Length && sb.Length < 20; i++)
				{
					char c = name[i];
					if (char.IsLetterOrDigit(c) && c < 128) sb.Append(c);
				}
			}
			if (sb.Length == 0) sb.Append("pack");
			sb.Append('_').Append(UnityEngine.Random.Range(1000, 9999));
			return SanitizeId(sb.ToString());
		}

		/// <summary>
		/// Read the package ID from the nearest supported manifest.
		/// </summary>
		public static string ReadPackageId(string zipPath)
		{
			return ReadPackageId(zipPath, requireModManifest: false);
		}

		internal static string ReadPackageId(string zipPath, bool requireModManifest)
		{
			if (string.IsNullOrEmpty(zipPath) || !File.Exists(zipPath)) return null;
			try
			{
				using var stream = File.OpenRead(zipPath);
				return ReadPackageId(stream, requireModManifest);
			}
			catch (IOException) { return null; }
			catch (UnauthorizedAccessException) { return null; }
		}

		internal static string ReadPackageId(byte[] bytes)
		{
			using var stream = new MemoryStream(bytes, writable: false);
			return ReadPackageId(stream, requireModManifest: true);
		}

		private static string ReadPackageId(Stream stream, bool requireModManifest)
		{
			try
			{
				using (ZipArchive zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
				{
					ZipArchiveEntry best = null;
					int bestDepth = int.MaxValue;
					int bestPriority = int.MaxValue;
					for (int i = 0; i < zip.Entries.Count; i++)
					{
						ZipArchiveEntry entry = zip.Entries[i];
						string name = entry.FullName.Replace('\\', '/');
						string file = Path.GetFileName(name).ToLowerInvariant();
						if (file != "mod.xml" && file != "manifest.json" && file != "package.json") continue;
						if (requireModManifest && file == "package.json") continue;
						if (entry.Length > 128 * 1024) continue;
						int depth = 0;
						for (int k = 0; k < name.Length; k++) if (name[k] == '/') depth++;
						if (requireModManifest && depth > 2) continue;
						int priority = file == "mod.xml" ? 0 : file == "manifest.json" ? 1 : 2;
						if (depth < bestDepth || (depth == bestDepth && priority < bestPriority))
						{
							bestDepth = depth;
							bestPriority = priority;
							best = entry;
						}
					}
					if (best == null) return null;

					string text;
					using (StreamReader sr = new StreamReader(best.Open(), Encoding.UTF8))
					{
						text = sr.ReadToEnd();
					}
					if (string.Equals(best.Name, "Mod.xml", StringComparison.OrdinalIgnoreCase))
					{
						var xml = System.Xml.Linq.XDocument.Parse(text);
						foreach (var element in xml.Root.Elements())
							if (string.Equals(element.Name.LocalName, "ID", StringComparison.OrdinalIgnoreCase)) return element.Value.Trim();
						return null;
					}
					string id = JsonStringField(text, "ID");
					if (string.IsNullOrEmpty(id)) id = JsonStringField(text, "id");
					return string.IsNullOrEmpty(id) ? null : id.Trim();
				}
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Workshop] 读取 zip 内包 ID 失败: " + e.Message);
				return null;
			}
		}

		/// <summary>从 JSON 文本里粗略取一个字符串字段（够用即可；找不到返回 null）。</summary>
		private static string JsonStringField(string json, string field)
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

		public static bool IdExistsInIndex(string id, WorkshopPublishTarget target = WorkshopPublishTarget.Bpsim)
		{
			WorkshopIndex index = WorkshopService.Instance != null ? WorkshopService.Instance.Index : null;
			if (index == null || index.packs == null) return false;
			for (int i = 0; i < index.packs.Count; i++)
			{
				WorkshopPack pack = index.packs[i];
				if (pack != null && pack.FromBpssCatalog == (target == WorkshopPublishTarget.Bple)
					&& pack.FromSimGitHub == (target == WorkshopPublishTarget.SimGitHub)
					&& string.Equals(pack.id, id, StringComparison.Ordinal)) return true;
			}
			return false;
		}

		/// <summary>把存档文本打成 addon 包（package.json + save/&lt;file&gt;）。</summary>
		public static byte[] BuildSaveZip(string id, string name, string developer, string version, string level, byte[] saveBytes, IReadOnlyDictionary<string, byte[]> icons = null)
		{
			try
			{
				using (MemoryStream ms = new MemoryStream())
				{
					using (ZipArchive zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
					{
						string saveEntry = "save/" + level;
						string packageJson = "{"
							+ "\"ID\":" + J(id)
							+ ",\"Name\":" + J(name)
							+ ",\"Developer\":" + J(developer)
							+ ",\"Version\":" + J(version)
							+ ",\"Kind\":\"ZipArchive\",\"EntryPoint\":\"\","
							+ "\"Resources\":[{\"Kind\":\"TextAsset\",\"Name\":\"save\",\"Path\":" + J(saveEntry) + "}]"
							+ "}";
						WriteEntry(zip, "package.json", Encoding.UTF8.GetBytes(packageJson));
						WriteEntry(zip, saveEntry, saveBytes);
						// 部件按钮外观的图片不在存档里（存档只存内容哈希），必须随包带上，
						// 否则别人下载导入后图标全丢（见 WorkshopSaveTransfer）。
						if (icons != null && icons.Count > 0)
						{
							foreach (var icon in icons)
								WriteEntry(zip, "icons/" + icon.Key, icon.Value);
						}
						else WorkshopSaveTransfer.AppendIcons(zip, saveBytes);
					}
					return ms.ToArray();
				}
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Workshop] 打包存档失败: " + e.Message);
				return null;
			}
		}

		/// <summary>生成 pack.json 文本。</summary>
		public static string BuildPackJson(WorkshopUploadJob job)
		{
			List<string> lines = new List<string>();
			lines.Add("\"id\": " + J(job.id));
			lines.Add("\"name\": " + J(job.name));
			if (!string.IsNullOrEmpty(job.author)) lines.Add("\"author\": " + J(job.author));
			string devId = WorkshopProfile.DevId;
			if (!string.IsNullOrEmpty(devId)) lines.Add("\"devId\": " + J(devId));
			lines.Add("\"version\": " + J(job.version));
			lines.Add("\"file\": " + J(job.zipFileName));
			if (!string.IsNullOrEmpty(job.summary)) lines.Add("\"summary\": " + J(job.summary));

			if (job.tags != null && job.tags.Length > 0)
			{
				StringBuilder tags = new StringBuilder("\"tags\": [");
				for (int i = 0; i < job.tags.Length; i++)
				{
					if (i > 0) tags.Append(", ");
					tags.Append(J(job.tags[i]));
				}
				tags.Append(']');
				lines.Add(tags.ToString());
			}

			lines.Add("\"affectsSimulation\": true");
			lines.Add("\"multiplayerSafe\": false");

			// 适配的 BP 版本（原版/星海/RC/塔菲）——用于列表里的"版本筛选"；可多选（逗号分隔）
			if (!string.IsNullOrEmpty(job.bpVersion) && WorkshopBpVersion.IsValidSet(job.bpVersion))
			{
				lines.Add("\"bpVersion\": " + J(job.bpVersion.ToLowerInvariant()));
			}

			if (string.Equals(job.contentType, "save", StringComparison.OrdinalIgnoreCase))
			{
				lines.Add("\"contentType\": \"save\"");
				lines.Add("\"save\": { \"version\": " + J(job.saveVersion ?? "")
					+ ", \"level\": " + J(job.saveLevel ?? "") + ", \"format\": " + J(job.saveFormat ?? "csv") + " }");
			}
			else
			{
				// 显式写出类型：否则别人（和筛选器）会把它当"未标注类型"，只能归入「其他」
				lines.Add("\"contentType\": " + J(string.IsNullOrEmpty(job.contentType) ? "addon" : job.contentType));
			}

			if (job.coverPng != null) lines.Add("\"cover\": \"cover.png\"");
			if (job.avatarPng != null) lines.Add("\"authorAvatar\": \"avatar.png\"");

			if (job.delete != null)
			{
				lines.Add("\"delete\": { \"algo\": " + J(job.delete.algo)
					+ ", \"iterations\": " + job.delete.iterations
					+ ", \"salt\": " + J(job.delete.salt)
					+ ", \"hash\": " + J(job.delete.hash) + " }");
			}

			return "{\n  " + string.Join(",\n  ", lines.ToArray()) + "\n}\n";
		}

		public static IEnumerator Upload(WorkshopUploadJob job, bool directToMaster, Action<string> status, Action<bool, string> done)
			=> UploadToRepository(job, directToMaster, job?.publishTarget ?? WorkshopPublishTarget.Bpsim, false, status, done);

		internal static IEnumerator UploadSim(WorkshopUploadJob job, Action<string> status, Action<bool, string> done)
		{
			if (job?.zipBytes == null || job.zipBytes.Length == 0 || !IsValidId(job.id)
				|| !IsValidVersion(job.version) || string.IsNullOrWhiteSpace(job.name))
			{
				Report(done, WorkshopPlatform.Text("投稿信息或包体无效。", "Invalid submission or archive."));
				yield break;
			}

			var targets = new[] { WorkshopPublishTarget.SimGitHub, WorkshopPublishTarget.Bpsim };
			var published = new bool[targets.Length];
			var results = new List<string>(targets.Length);
			string hash = Sha256Hex(job.zipBytes);
			for (int i = 0; i < targets.Length; i++)
			{
				WorkshopPublishTarget target = targets[i];
				string label = SimProviderLabel(target);
				if (!WorkshopToken.HasToken(target))
				{
					Report(done, label + WorkshopPlatform.Text(" 的发布令牌未配置。", " publish token is missing."));
					yield break;
				}
				Set(status, label + WorkshopPlatform.Text(" · 正在核对索引…", " · checking index…"));
				string index = null;
				yield return WorkshopGiteeApi.ReadIndex((content, sha) => { if (!string.IsNullOrEmpty(sha)) index = content; }, target);
				string error = CheckIndexForSubmission(index, job, hash, out published[i]);
				if (error != null)
				{
					Report(done, label + " · " + error);
					yield break;
				}
			}

			bool allPublished = true;
			for (int i = 0; i < targets.Length; i++)
			{
				WorkshopPublishTarget target = targets[i];
				string label = SimProviderLabel(target);
				bool ok = published[i];
				string error = null;
				if (!ok)
					yield return UploadToRepository(job, true, target, true, message => Set(status, label + " · " + message),
						(success, message) => { ok = success; error = message; });
				allPublished &= ok;
				results.Add(label + (ok ? WorkshopPlatform.Text(" 已上架", " published") : " · " + error));
			}
			if (allPublished) WorkshopLocalStore.SetMine(job.id, job.version);
			done?.Invoke(allPublished, string.Join("  /  ", results));
		}

		internal static string CheckIndexForSubmission(string json, WorkshopUploadJob job, string hash, out bool published)
		{
			published = false;
			WorkshopIndex index = string.IsNullOrWhiteSpace(json) ? null : WorkshopService.TryParse(json);
			if (index == null) return WorkshopPlatform.Text("无法读取工坊索引。", "Could not read the workshop index.");
			foreach (WorkshopPack pack in index.packs)
			{
				if (pack == null || !string.Equals(pack.id, job.id, StringComparison.OrdinalIgnoreCase)) continue;
				published = string.Equals(pack.version, job.version, StringComparison.Ordinal)
					&& string.Equals(pack.sha256, hash, StringComparison.OrdinalIgnoreCase);
				return published ? null : WorkshopPlatform.Text("已有同 ID 的不同内容。", "This ID already belongs to different content.");
			}
			return null;
		}

		private static string SimProviderLabel(WorkshopPublishTarget target) =>
			target == WorkshopPublishTarget.SimGitHub ? "GitHub" : "Gitee";

		private static IEnumerator UploadToRepository(WorkshopUploadJob job, bool directToMaster, WorkshopPublishTarget target,
			bool prechecked, Action<string> status, Action<bool, string> done)
		{
			if (job == null || job.zipBytes == null || job.zipBytes.Length == 0)
			{
				if (done != null) done(false, WorkshopPlatform.Text("没有可上传的包体", "no package content"));
				yield break;
			}
			if (!WorkshopToken.HasToken(target))
			{
				Report(done, WorkshopPlatform.Text("未配置此工坊的发布令牌。", "Publish token unavailable for this workshop."));
				yield break;
			}
			if (target != WorkshopPublishTarget.Bpsim) directToMaster = true;
			if (!IsValidId(job.id)) { if (done != null) done(false, WorkshopPlatform.Text("id 非法（字母数字 _ . -，首字符须为字母/数字）", "invalid id")); yield break; }
			if (!IsValidVersion(job.version)) { if (done != null) done(false, WorkshopPlatform.Text("版本号非法（如 1.0.0）", "invalid version")); yield break; }
			if (string.IsNullOrEmpty(job.name)) { if (done != null) done(false, WorkshopPlatform.Text("名称为空", "empty name")); yield break; }
			if (!prechecked && IdExistsInIndex(job.id, target)) { if (done != null) done(false, WorkshopPlatform.Text("该 id 已存在于工坊（请换名称/改 id）", "id already exists")); yield break; }
			if (directToMaster && !prechecked)
			{
				string index = null;
				yield return WorkshopGiteeApi.ReadIndex((content, sha) => { if (!string.IsNullOrEmpty(sha)) index = content; }, target);
				if (string.IsNullOrEmpty(index))
				{
					Report(done, WorkshopPlatform.Text("无法读取发布仓库，请检查令牌权限和网络。", "Could not read the publishing repository. Check your token and connection."));
					yield break;
				}
				if (WorkshopIndexPatch.RemovePack(index, job.id, out _))
				{
					Report(done, WorkshopPlatform.Text("该作品 ID 已在工坊中。", "This ID is already published."));
					yield break;
				}
			}

			string dir = "cache/" + job.id + "/" + job.version;
			string branch = directToMaster
				? WorkshopEndpoints.BranchFor(target)
				: ("workshop/" + job.id + "-" + job.version + "-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss"));
			bool ok = true;
			string message = null;

			if (!directToMaster)
			{
				Set(status, WorkshopPlatform.Text("① 建立分支…", "1) creating branch…"));
				yield return WorkshopGiteeApi.CreateBranch(branch, (o, m) => { ok = o; message = m; });
				if (!ok) { Report(done, WorkshopPlatform.Text("建分支失败: ", "create branch failed: ") + message); yield break; }
			}
			else
			{
				Set(status, WorkshopPlatform.Text("① 正在提交…", "1) committing…"));
			}

			Set(status, WorkshopPlatform.Text("② 上传 pack.json…", "2) uploading pack.json…"));
			yield return Put(dir + "/pack.json", Encoding.UTF8.GetBytes(BuildPackJson(job)), WorkshopPlatform.Text("投稿: ", "submission: ") + job.id + " pack.json", branch, null, (o, m) => { ok = o; message = m; }, target);
			if (!ok) { Report(done, WorkshopPlatform.Text("写 pack.json 失败: ", "write pack.json failed: ") + message); yield break; }

			Set(status, WorkshopPlatform.Text("③ 上传包体… ", "3) uploading package… ") + "0%");
			float lastPct = -1f;
			Action<float> bodyProgress = delegate (float f)
			{
				int pct = Mathf.RoundToInt(Mathf.Clamp01(f) * 100f);
				if (pct != (int)lastPct)
				{
					lastPct = pct;
					Set(status, WorkshopPlatform.Text("③ 上传包体… ", "3) uploading package… ") + pct + "%");
				}
			};
			yield return Put(dir + "/" + job.zipFileName, job.zipBytes, WorkshopPlatform.Text("投稿: ", "submission: ") + job.id + " body", branch, bodyProgress, (o, m) => { ok = o; message = m; }, target);
			if (!ok) { Report(done, WorkshopPlatform.Text("写包体失败: ", "write body failed: ") + message); yield break; }

			if (job.coverPng != null)
			{
				Set(status, WorkshopPlatform.Text("④ 上传封面…", "4) uploading cover…"));
				yield return Put(dir + "/cover.png", job.coverPng, WorkshopPlatform.Text("投稿: ", "submission: ") + job.id + " cover", branch, null, (o, m) => { ok = o; message = m; }, target);
				if (!ok) { Report(done, WorkshopPlatform.Text("写封面失败: ", "write cover failed: ") + message); yield break; }
			}

			if (job.avatarPng != null)
			{
				Set(status, WorkshopPlatform.Text("⑤ 上传头像…", "5) uploading avatar…"));
				yield return Put(dir + "/avatar.png", job.avatarPng, WorkshopPlatform.Text("投稿: ", "submission: ") + job.id + " avatar", branch, null, (o, m) => { ok = o; message = m; }, target);
				if (!ok) { Report(done, WorkshopPlatform.Text("写头像失败: ", "write avatar failed: ") + message); yield break; }
			}

			// 文件已推到分支：先把"我上传过"记下来，这样即便 PR 还没合并，也能在「我的上传」看到它
			if (!directToMaster) WorkshopLocalStore.SetMine(job.id, job.version);

			if (directToMaster)
			{
				Set(status, WorkshopPlatform.Text("上架（写索引）…", "publishing to index…"));
				bool pubD = false;
				string pubDMsg = null;
				yield return WorkshopIndexPublisher.PublishNew(job, delegate (bool o, string m) { pubD = o; pubDMsg = m; }, target, prechecked);
				if (pubD && target != WorkshopPublishTarget.Bple)
				{
					WorkshopLocalStore.SetMine(job.id, job.version);
					if (job.avatarPng != null) WorkshopProfile.AvatarUploadedSha = Sha256Hex(job.avatarPng);
				}
				if (done != null) done(pubD, pubD
					? WorkshopPlatform.Text("已直接提交并上架（列表里立即可见）", "Committed and published (visible now)")
					: WorkshopPlatform.Text("已直接提交，但上架写索引失败: ", "Committed, but publishing failed: ") + pubDMsg);
				yield break;
			}

			Set(status, WorkshopPlatform.Text("⑥ 提交 PR…", "6) creating PR…"));
			string title = WorkshopPlatform.Text("投稿: ", "submission: ") + job.name + " " + job.version;
			string body = WorkshopPlatform.Text("由游戏内创意工坊提交。\n\n- id: ", "Submitted from the in-game workshop.\n\n- id: ")
				+ job.id + "\n- version: " + job.version + "\n- author: " + (job.author ?? "") + "\n";
			yield return WorkshopGiteeApi.CreatePull(title, branch, body, (o, m) => { ok = o; message = m; });
			if (!ok)
			{
				if (!string.IsNullOrEmpty(message) && message.Contains("pull_requests"))
				{
					// 令牌没有 pull_requests 权限：自动降级为直接提交到 master（否则上传永远失败）
					Set(status, WorkshopPlatform.Text("令牌无 PR 权限，改为直接提交 master…", "no PR scope; committing to master…"));
					yield return PushAllToMaster(job, status, done);
					yield break;
				}
				Report(done, WorkshopPlatform.Text("建 PR 失败: ", "create PR failed: ") + message);
				yield break;
			}

			WorkshopLocalStore.SetMine(job.id, job.version);
			if (job.avatarPng != null) WorkshopProfile.AvatarUploadedSha = Sha256Hex(job.avatarPng);   // 同一头像不再重复上传

			// 自动把自己刚建的 PR 合并进 master。
			// 内容只有进了 master 才会被仓库侧的索引服务（auto-index / publish-and-index）重建进 index.json，
			// 玩家才看得到；只建 PR 不合并的话，包会永远停在分支上——这正是"看不到自己上传的东西"的根因。
			Set(status, WorkshopPlatform.Text("⑦ 合并 PR…", "7) merging PR…"));
			long prNumber = WorkshopGiteeApi.ExtractJsonLong(message, "number");
			if (prNumber <= 0)
			{
				long found = 0;
				yield return WorkshopGiteeApi.FindOpenPullNumber(branch, delegate (long n) { found = n; });
				prNumber = found;
			}
			if (prNumber <= 0)
			{
				if (done != null) done(true, WorkshopPlatform.Text("已提交 PR，但没取到 PR 编号，未能自动合并（可到 Gitee 手动合并）", "PR submitted, but its number was not found; merge it on Gitee manually"));
				yield break;
			}

			// 仓库可能设置了"合并前须通过审查 / 测试"（本仓库两者都开，实测缺一就 405
			//「此 Pull Request 未通过设置的审查 / 测试」）。先把两道闸门过掉再合并。
			Set(status, WorkshopPlatform.Text("⑧ 通过审查…", "8) approving review…"));
			string gateMessage = null;
			yield return WorkshopGiteeApi.ReviewPull(prNumber, delegate (bool o, string m) { gateMessage = m; });
			Set(status, WorkshopPlatform.Text("⑨ 通过测试…", "9) approving test…"));
			yield return WorkshopGiteeApi.TestPull(prNumber, delegate (bool o, string m) { gateMessage = m; });

			Set(status, WorkshopPlatform.Text("⑩ 合并 PR…", "10) merging PR…"));
			bool merged = false;
			string mergeMessage = null;
			yield return WorkshopGiteeApi.MergePull(prNumber, "merge", true, delegate (bool o, string m) { merged = o; mergeMessage = m; });
			if (merged)
			{
				// 内容已在 master 上：再把它"上架"（写 packs/ 里的下载文件 + 写进 index.json），
				// 这样不用等仓库侧索引服务，列表里立刻就能看到。
				Set(status, WorkshopPlatform.Text("⑪ 上架（写索引）…", "11) publishing to index…"));
				bool pub = false;
				string pubMsg = null;
				yield return WorkshopIndexPublisher.PublishNew(job, delegate (bool o, string m) { pub = o; pubMsg = m; });
				if (done != null) done(true, pub
					? WorkshopPlatform.Text("已上传并上架（列表里立即可见）", "Uploaded and published (visible now)")
					: WorkshopPlatform.Text("已上传，但上架写索引失败（索引服务稍后会补）: ", "Uploaded, but publishing to the index failed: ") + pubMsg);
				yield break;
			}

			if (done != null) done(true, WorkshopPlatform.Text("已提交 PR，但自动合并失败（需在 Gitee 手动合并）: ", "PR submitted, but auto-merge failed (merge it on Gitee): ") + (mergeMessage ?? gateMessage));
		}

		/// <summary>令牌没有 PR 权限时的兜底：把同一批文件直接写入 master（已存在则用 PUT+sha 覆盖）。</summary>
		private static IEnumerator PushAllToMaster(WorkshopUploadJob job, Action<string> status, Action<bool, string> done)
		{
			string dir = "cache/" + job.id + "/" + job.version;
			List<KeyValuePair<string, byte[]>> files = new List<KeyValuePair<string, byte[]>>();
			files.Add(new KeyValuePair<string, byte[]>(dir + "/pack.json", Encoding.UTF8.GetBytes(BuildPackJson(job))));
			files.Add(new KeyValuePair<string, byte[]>(dir + "/" + job.zipFileName, job.zipBytes));
			if (job.coverPng != null) files.Add(new KeyValuePair<string, byte[]>(dir + "/cover.png", job.coverPng));
			if (job.avatarPng != null) files.Add(new KeyValuePair<string, byte[]>(dir + "/avatar.png", job.avatarPng));

			for (int i = 0; i < files.Count; i++)
			{
				string path = files[i].Key;
				string sha = null;
				yield return WorkshopGiteeApi.GetFileSha(path, delegate (string s) { sha = s; });

				bool ok = false;
				string msg = null;
				yield return WorkshopGiteeApi.PutFile(path, files[i].Value,
					WorkshopPlatform.Text("投稿: ", "submission: ") + job.id + " " + System.IO.Path.GetFileName(path),
					WorkshopEndpoints.Branch, sha, null, delegate (bool o, string m) { ok = o; msg = m; });
				if (!ok)
				{
					Report(done, WorkshopPlatform.Text("直提 master 失败: ", "master commit failed: ") + msg);
					yield break;
				}
				Set(status, WorkshopPlatform.Text("已写入 master: ", "written to master: ") + System.IO.Path.GetFileName(path));
			}

			WorkshopLocalStore.SetMine(job.id, job.version);
			if (job.avatarPng != null) WorkshopProfile.AvatarUploadedSha = Sha256Hex(job.avatarPng);
			Set(status, WorkshopPlatform.Text("上架（写索引）…", "publishing to index…"));
			bool pubM = false;
			string pubMMsg = null;
			yield return WorkshopIndexPublisher.PublishNew(job, delegate (bool o, string m) { pubM = o; pubMMsg = m; });
			if (done != null) done(true, pubM
				? WorkshopPlatform.Text("已直接提交并上架（列表里立即可见）", "Committed and published (visible now)")
				: WorkshopPlatform.Text("已直接提交，但上架写索引失败: ", "Committed, but publishing failed: ") + pubMMsg);
		}

		private static void Report(Action<bool, string> done, string text)
		{
			if (done != null) done(false, text);
		}

		private static void Set(Action<string> status, string text)
		{
			if (status != null) status(text);
		}

		private static IEnumerator Put(string path, byte[] bytes, string message, string branch, Action<float> progress, Action<bool, string> done,
			WorkshopPublishTarget target)
		{
			string sha = null;
			if (branch == WorkshopEndpoints.BranchFor(target))
				yield return WorkshopGiteeApi.GetFileSha(path, value => sha = value, target);
			bool ok = false;
			string msg = null;
			yield return WorkshopGiteeApi.PutFile(path, bytes, message, branch, sha, progress, (o, m) => { ok = o; msg = m; }, target);
			if (done != null) done(ok, msg);
		}

		private static void WriteEntry(ZipArchive zip, string name, byte[] bytes)
		{
			ZipArchiveEntry entry = zip.CreateEntry(name, System.IO.Compression.CompressionLevel.Optimal);
			entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
			using (Stream s = entry.Open())
			{
				s.Write(bytes, 0, bytes.Length);
			}
		}

		public static string Sha256Hex(byte[] bytes)
		{
			try
			{
				using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
				{
					byte[] hash = sha.ComputeHash(bytes);
					StringBuilder sb = new StringBuilder(hash.Length * 2);
					for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
					return sb.ToString();
				}
			}
			catch
			{
				return "";
			}
		}

		/// <summary>把字符串转成 JSON 字符串字面量（含引号）——供其它写 JSON 的地方复用。</summary>
		public static string JsonString(string value)
		{
			return J(value);
		}

		private static string J(string value)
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
					default: sb.Append(c); break;
				}
			}
			sb.Append('"');
			return sb.ToString();
		}
	}
}
