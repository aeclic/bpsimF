using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace Bpsim.Workshop
{
	/// <summary>
	/// 工坊上传令牌：优先读本机覆盖文件（存在且非空时），否则回退到内置 Sim 工坊令牌（GitHub / Gitee）。
	/// BPLE 工坊无内置令牌，仍从本机文件读取。
	/// </summary>
	internal static class WorkshopToken
	{
		private const string BuiltInKey = "bpsim-workshop-builtin-v1";

		private const string BuiltInSimGitHubPurpose = "sim-github-token";
		private const string BuiltInSimGitHubCipher = "VD40Xr8b3iI1K73ojaLrz5DxO1igEaFFw3sy4iaFx3l/0TxzII7rhcO6YM1PoRDm9hgxc1DWwLfz3XVu0NTDwNorBWYmLz+xqtYw+WbsniEzpOtzMQ3r1p64hlom";
		private const string BuiltInSimGitHubSha8 = "0079d42b";

		private const string BuiltInSimGiteePurpose = "sim-gitee-token";
		private const string BuiltInSimGiteeCipher = "UN3Ust0S42wMOgok4E8GPI6aUY5DP1KMTk9+b8ecYWE=";
		private const string BuiltInSimGiteeSha8 = "6d8a54f6";

		private static string s_builtInSimGitHub;
		private static string s_builtInSimGitee;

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
			string local = ReadLocalToken(target);
			if (!string.IsNullOrEmpty(local)) return local;
			return BuiltInToken(target);
		}

		internal static string BuiltInToken(WorkshopPublishTarget target) => target switch
		{
			WorkshopPublishTarget.SimGitHub => s_builtInSimGitHub ??= DecodeBuiltIn(BuiltInSimGitHubCipher, BuiltInSimGitHubPurpose, BuiltInSimGitHubSha8),
			WorkshopPublishTarget.Bpsim => s_builtInSimGitee ??= DecodeBuiltIn(BuiltInSimGiteeCipher, BuiltInSimGiteePurpose, BuiltInSimGiteeSha8),
			_ => string.Empty
		};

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

		private static string ReadLocalToken(WorkshopPublishTarget target)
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
			catch (UnauthorizedAccessException e)
			{
				Debug.LogWarning("[Workshop] 无法读取本机上传令牌：" + e.Message);
				return string.Empty;
			}
		}

		private static string DecodeBuiltIn(string cipherBase64, string purpose, string expectedSha8)
		{
			try
			{
				byte[] cipher = Convert.FromBase64String(cipherBase64);
				byte[] plain = new byte[cipher.Length];
				byte[] key = Encoding.UTF8.GetBytes(BuiltInKey);
				using (HMACSHA256 hmac = new HMACSHA256(key))
				{
					int pos = 0;
					int blockIndex = 0;
					while (pos < cipher.Length)
					{
						byte[] block = hmac.ComputeHash(Encoding.UTF8.GetBytes(purpose + ":" + blockIndex));
						int take = Math.Min(block.Length, cipher.Length - pos);
						for (int i = 0; i < take; i++)
						{
							plain[pos + i] = (byte)(cipher[pos + i] ^ block[i]);
						}
						pos += take;
						blockIndex++;
					}
				}

				string actualSha8 = Sha8(plain);
				if (!string.Equals(actualSha8, expectedSha8, StringComparison.OrdinalIgnoreCase))
				{
					Debug.LogError("[Workshop] 内置上传令牌自检失败（" + purpose + "）：期望 " + expectedSha8 + "，实际 " + actualSha8);
					return string.Empty;
				}
				return Encoding.UTF8.GetString(plain);
			}
			catch (Exception e)
			{
				Debug.LogError("[Workshop] 内置上传令牌解码失败（" + purpose + "）：" + e.Message);
				return string.Empty;
			}
		}

		private static string Sha8(byte[] bytes)
		{
			using (SHA256 sha = SHA256.Create())
			{
				byte[] hash = sha.ComputeHash(bytes);
				StringBuilder sb = new StringBuilder(8);
				for (int i = 0; i < 4; i++) sb.Append(hash[i].ToString("x2"));
				return sb.ToString();
			}
		}
	}
}
