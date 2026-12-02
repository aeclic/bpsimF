using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

namespace Bpsim.Workshop
{
	/// <summary>
	/// 下载包体：候选地址 = url → mirrors[]，逐个尝试；写 .part → 校验 sha256 → 原子改名。
	/// 落盘目录 = Downloads/（**绝不能是 Addons/**）。
	/// </summary>
	public static class WorkshopDownloader
	{
		public static string FinalPath(WorkshopPack p)
		{
			return Path.Combine(WorkshopPaths.DownloadsDir, WorkshopSaveTransfer.SafeName(p.id)
				+ "-" + WorkshopSaveTransfer.SafeName(p.version) + ".zip");
		}

		public static IEnumerator Download(WorkshopPack p, Action<string> onOk, Action<string> onErr)
		{
			WorkshopPaths.EnsureDirs();

			if (p == null)
			{
				if (onErr != null) onErr(WorkshopPlatform.Text("空包", "empty pack"));
				yield break;
			}
			if (string.IsNullOrEmpty(p.sha256))
			{
				// 契约硬性要求：没有可信哈希的包不允许安装（完整性保证不降级）
				if (onErr != null) onErr(WorkshopPlatform.Text("缺少 sha256，拒绝安装", "missing sha256; install refused"));
				yield break;
			}

			List<string> candidates = new List<string>();
			if (!string.IsNullOrEmpty(p.url)) candidates.Add(p.url);
			if (p.mirrors != null)
			{
				for (int i = 0; i < p.mirrors.Count; i++)
				{
					if (!string.IsNullOrEmpty(p.mirrors[i])) candidates.Add(p.mirrors[i]);
				}
			}
			for (int i = candidates.Count - 1; i >= 0; i--)
			{
				string url = candidates[i];
				if (!url.StartsWith(WorkshopEndpoints.GitHubDefaultRoot + "packs/", StringComparison.Ordinal)) continue;
				string name = url.Substring((WorkshopEndpoints.GitHubDefaultRoot + "packs/").Length);
				if (name.IndexOfAny(new[] { '/', '\\', '?', '#' }) >= 0) continue;
				candidates.Insert(0, "https://api.github.com/repos/" + WorkshopEndpoints.Owner + "/" + WorkshopEndpoints.Repo
					+ "/contents/packs/" + name + "?ref=main");
			}
			if (candidates.Count == 0)
			{
				if (onErr != null) onErr(WorkshopPlatform.Text("没有下载地址", "no download url"));
				yield break;
			}

			string finalPath = FinalPath(p);
			string partPath = finalPath + ".part";
			List<string> errors = new List<string>();

			for (int i = 0; i < candidates.Count; i++)
			{
				string url = candidates[i];
				try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }

				using (UnityWebRequest req = UnityWebRequest.Get(url))
				{
					req.timeout = 120;
					if (url.StartsWith("https://api.github.com/repos/" + WorkshopEndpoints.Owner + "/" + WorkshopEndpoints.Repo
						+ "/contents/packs/", StringComparison.Ordinal))
					{
						req.SetRequestHeader("Accept", "application/vnd.github.raw+json");
						req.SetRequestHeader("User-Agent", "Sim-Workshop");
					}
					req.downloadHandler = new DownloadHandlerFile(partPath);
					yield return req.SendWebRequest();
					if (req.result != UnityWebRequest.Result.Success)
					{
						errors.Add(url + " → " + req.error);
						continue;
					}
				}

				string actual;
				try { actual = Sha256File(partPath); }
				catch (Exception e) { errors.Add(url + " → " + WorkshopPlatform.Text("哈希计算失败 ", "hash failed ") + e.Message); continue; }

				if (!string.Equals(actual, p.sha256, StringComparison.OrdinalIgnoreCase))
				{
					errors.Add(url + " → sha256 " + WorkshopPlatform.Text("不符", "mismatch"));
					try { File.Delete(partPath); } catch { }
					continue;
				}

				try
				{
					if (File.Exists(finalPath)) File.Delete(finalPath);
					File.Move(partPath, finalPath);
				}
				catch (Exception e)
				{
					if (onErr != null) onErr(WorkshopPlatform.Text("落盘失败: ", "save failed: ") + e.Message);
					yield break;
				}

				if (onOk != null) onOk(finalPath);
				yield break;
			}

			if (onErr != null) onErr(string.Join("\n", errors.ToArray()));
		}

		public static string Sha256File(string path)
		{
			using (FileStream fs = File.OpenRead(path))
			using (SHA256 sha = SHA256.Create())
			{
				byte[] hash = sha.ComputeHash(fs);
				StringBuilder sb = new StringBuilder(hash.Length * 2);
				for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
				return sb.ToString();
			}
		}

		public static bool VerifyFile(WorkshopPack p, string path)
		{
			try
			{
				if (p == null || string.IsNullOrEmpty(p.sha256) || !File.Exists(path)) return false;
				return string.Equals(Sha256File(path), p.sha256, StringComparison.OrdinalIgnoreCase);
			}
			catch
			{
				return false;
			}
		}
	}
}
