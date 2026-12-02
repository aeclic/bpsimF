using System;
using System.IO;
using Newtonsoft.Json;
using UnityEngine;

namespace Bpsim.Workshop
{
	[Serializable]
	public class WorkshopProfileData
	{
		public string name;
		public string avatarPath;          // 内部目录里的头像（本机缓存）
		public string shortcutPassword;    // 本地快捷密码（明文只存本机，不上传）
		public string devPassword;         // 开发者密码（只存本机，不上传）
		public string devId;               // 由开发者密码派生的十进制 ID（会随包发布）
		public string avatarUploadedSha;   // 上一次已上传头像的 sha256（相同则不再重复上传）
	}

	/// <summary>
	/// 本机「我是谁」：开发者名 / 头像 / 快捷密码 / 开发者 ID。
	/// 头像会被**复制进应用内部目录**（Workshop/avatar.png），因此原图删了也不影响，且能长期复用。
	/// </summary>
	public static class WorkshopProfile
	{
		private static WorkshopProfileData s_data;
		private static Texture2D s_avatar;
		private static string s_avatarFrom;

		private static string Path
		{
			get { return System.IO.Path.Combine(WorkshopPaths.SettingsDir, "WorkshopProfile.json"); }
		}

		/// <summary>内部目录中的头像标准路径。</summary>
		public static string InternalAvatarPath
		{
			get { return System.IO.Path.Combine(WorkshopPaths.Root, "avatar.png"); }
		}

		public static WorkshopProfileData Data
		{
			get
			{
				if (s_data == null) Load();
				return s_data;
			}
		}

		public static string Name
		{
			get { return Data.name ?? ""; }
			set { Data.name = value ?? ""; Save(); }
		}

		public static string ShortcutPassword
		{
			get { return Data.shortcutPassword ?? ""; }
			// 规范化后再存：粘贴带来的结尾换行/零宽字符不该让"同一个密码"变成另一个
			set { Data.shortcutPassword = WorkshopDeleteAuth.Normalize(value); Save(); }
		}

		public static string DevPassword
		{
			get { return Data.devPassword ?? ""; }
			set
			{
				Data.devPassword = WorkshopDeleteAuth.Normalize(value);
				Data.devId = WorkshopDeveloperId.FromPassword(Data.devPassword);
				Save();
			}
		}

		/// <summary>十进制开发者 ID（未设置密码时为空串）。</summary>
		public static string DevId
		{
			get
			{
				if (!string.IsNullOrEmpty(Data.devId)) return Data.devId;
				Data.devId = WorkshopDeveloperId.FromPassword(Data.devPassword ?? "");
				return Data.devId;
			}
		}

		public static string AvatarPath
		{
			get { return Data.avatarPath ?? ""; }
			set { Data.avatarPath = value ?? ""; s_avatar = null; s_avatarFrom = null; Save(); }
		}

		public static string AvatarUploadedSha
		{
			get { return Data.avatarUploadedSha ?? ""; }
			set { Data.avatarUploadedSha = value ?? ""; Save(); }
		}

		/// <summary>把一张本地图片复制进内部目录作为头像（成功返回内部路径）。</summary>
		public static string SetAvatarFromFile(string sourcePath)
		{
			if (string.IsNullOrEmpty(sourcePath) || !File.Exists(sourcePath)) return null;
			try
			{
				Directory.CreateDirectory(WorkshopPaths.Root);
				string target = InternalAvatarPath;
				File.Copy(sourcePath, target, true);
				AvatarPath = target;
				Data.avatarUploadedSha = "";   // 头像变了 → 下次投稿需要重新上传
				Save();
				return target;
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Workshop] 保存头像失败: " + e.Message);
				return null;
			}
		}

		public static void Load()
		{
			s_data = new WorkshopProfileData();
			try
			{
				string path = Path;
				if (File.Exists(path))
				{
					WorkshopProfileData loaded = Newtonsoft.Json.JsonConvert.DeserializeObject<WorkshopProfileData>(File.ReadAllText(path));
					if (loaded != null) s_data = loaded;
				}
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Workshop] 读取档案失败: " + e.Message);
			}
		}

		public static void Save()
		{
			try
			{
				string path = Path;
				string dir = System.IO.Path.GetDirectoryName(path);
				if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
				File.WriteAllText(path, Newtonsoft.Json.JsonConvert.SerializeObject(s_data ?? new WorkshopProfileData()));
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Workshop] 保存档案失败: " + e.Message);
			}
		}

		public static Texture2D GetAvatarTexture()
		{
			string path = AvatarPath;
			if (string.IsNullOrEmpty(path)) return null;
			if (s_avatar != null && s_avatarFrom == path) return s_avatar;
			try
			{
				if (!File.Exists(path)) return null;
				byte[] bytes = File.ReadAllBytes(path);
				Texture2D tex = new Texture2D(2, 2);
				if (!tex.LoadImage(bytes)) { UnityEngine.Object.Destroy(tex); return null; }
				s_avatar = tex;
				s_avatarFrom = path;
				return s_avatar;
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Workshop] 读取头像失败: " + e.Message);
				return null;
			}
		}
	}
}
