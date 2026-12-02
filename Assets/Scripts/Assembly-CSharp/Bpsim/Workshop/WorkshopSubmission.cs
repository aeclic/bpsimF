using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using Cysharp.Threading.Tasks;
using Newtonsoft.Json;
using UnityEngine;

namespace Bpsim.Workshop
{
	internal static class WorkshopSubmission
	{
		internal const int AttachmentLimit = 20 * 1024 * 1024;

		internal static async UniTask<bool> OpenAsync(WorkshopUploadJob job)
		{
			if (!WorkshopPublisher.IsValidId(job.id) || !WorkshopPublisher.IsValidVersion(job.version)
				|| string.IsNullOrWhiteSpace(job.name) || string.IsNullOrWhiteSpace(job.author))
				throw new InvalidDataException("请填写作品名称、作者和有效版本号。");
			if (job.zipBytes == null || job.zipBytes.Length > AttachmentLimit)
				throw new InvalidDataException("投稿包的上限为 20 MB。");

			var pack = new WorkshopPack
			{
				id = job.id, version = job.version, name = job.name.Trim(), author = job.author.Trim(),
				summary = job.summary, contentType = job.contentType, bpVersion = job.bpVersion,
				devId = WorkshopProfile.DevId,
				save = job.contentType == "save" ? new WorkshopSaveInfo { level = job.saveLevel, version = job.saveVersion } : null
			};
			byte[] submission;
			using (var buffer = new MemoryStream())
			{
				using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
				{
					Add(zip, "pack.json", Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(pack)));
					Add(zip, "content.zip", job.zipBytes);
					if (job.coverPng != null) Add(zip, "cover.png", job.coverPng);
					if (job.avatarPng != null) Add(zip, "avatar.png", job.avatarPng);
				}
				submission = buffer.ToArray();
			}

			if (submission.Length > AttachmentLimit) throw new InvalidDataException("含封面的投稿包超过 20 MB。");
			string fileName = "bpsim-workshop-" + job.id + "-" + job.version + ".zip";
			if (!await FileAPI.SaveArchive(fileName, submission, share: false)) return false;
			string body = "<!-- bpsim-workshop-submission -->\n\n请将刚保存的投稿 ZIP 拖到这里，然后提交 Issue。\n";
			Application.OpenURL(WorkshopEndpoints.GitHubIssueUrl + "?title="
				+ Uri.EscapeDataString("工坊投稿 · " + pack.name) + "&body=" + Uri.EscapeDataString(body));
			return true;
		}

		private static void Add(ZipArchive zip, string name, byte[] bytes)
		{
			using var entry = zip.CreateEntry(name, System.IO.Compression.CompressionLevel.Fastest).Open();
			entry.Write(bytes, 0, bytes.Length);
		}
	}
}
