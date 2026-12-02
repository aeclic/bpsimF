using System;
using System.IO;
using UnityEngine;

namespace Bpsim.Workshop
{
	internal static class WorkshopToken
	{
		internal static string OverridePath => Path.Combine(WorkshopPlatform.SettingsPath, "SimGiteeWorkshopToken.txt");

		private static string TokenPath(WorkshopPublishTarget target) => target switch
		{
			WorkshopPublishTarget.Bple => Path.Combine(WorkshopPlatform.SettingsPath, "BpleWorkshopToken.txt"),
			WorkshopPublishTarget.SimGitHub => Path.Combine(WorkshopPlatform.SettingsPath, "SimGitHubWorkshopToken.txt"),
			_ => OverridePath
		};

		internal static bool HasToken(WorkshopPublishTarget target) => GiteeAccessToken(target).Length != 0;

		internal static string GiteeAccessToken(WorkshopPublishTarget target = WorkshopPublishTarget.Bpsim)
		{
			try
			{
				string path = TokenPath(target);
				return File.Exists(path) ? File.ReadAllText(path).Trim() : string.Empty;
			}
			catch (IOException e)
			{
				Debug.LogWarning("[Workshop] 无法读取本机上传令牌：" + e.Message);
				return string.Empty;
			}
		}

		internal static void Save(string token, WorkshopPublishTarget target = WorkshopPublishTarget.Bpsim)
		{
			string path = TokenPath(target);
			if (string.IsNullOrWhiteSpace(token))
			{
				if (File.Exists(path)) File.Delete(path);
				return;
			}
			Directory.CreateDirectory(WorkshopPlatform.SettingsPath);
			File.WriteAllText(path, token.Trim());
		}
	}
}
