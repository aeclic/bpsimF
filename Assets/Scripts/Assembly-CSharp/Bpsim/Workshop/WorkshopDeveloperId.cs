using System;
using System.Security.Cryptography;
using System.Text;

namespace Bpsim.Workshop
{
	/// <summary>
	/// 开发者 ID：sha256(开发者密码) 的**前 6 个十六进制字符**转成十进制数字串。
	/// 用途：①投稿时随包发布 → 别人可用这个数字搜索，快速定位某开发者发布过的全部内容；
	/// ②与密码绑定，密码不同 ID 就不同，可用来**区分/防假冒**（对方不知道你的密码就发不出同样的 ID）。
	/// 注意：这是「标识」不是「签名」——同一密码才得到同一 ID；只做识别与检索，不构成加密证明。
	/// </summary>
	public static class WorkshopDeveloperId
	{
		/// <summary>6 位十六进制片段（小写，供人肉核对）。</summary>
		public static string HexFragment(string password)
		{
			// 与删除密码同一套规范化：粘贴/手输的不可见差异（结尾换行、零宽字符）不应该改变 ID
			password = WorkshopDeleteAuth.Normalize(password);
			if (string.IsNullOrEmpty(password)) return "";
			using (SHA256 sha = SHA256.Create())
			{
				byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(password));
				StringBuilder sb = new StringBuilder(hash.Length * 2);
				for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
				return sb.ToString().Substring(0, 6);
			}
		}

		/// <summary>十进制数字串（ID）。空密码返回空串。</summary>
		public static string FromPassword(string password)
		{
			string hex = HexFragment(password);
			if (string.IsNullOrEmpty(hex)) return "";
			uint value = Convert.ToUInt32(hex, 16);
			return value.ToString();
		}

		/// <summary>十进制 ID 是否合法（0..16777215 的数字串）。</summary>
		public static bool IsValidId(string devId)
		{
			if (string.IsNullOrEmpty(devId) || devId.Length > 8) return false;
			uint value;
			if (!uint.TryParse(devId, out value)) return false;
			return value <= 0xFFFFFFu;
		}
	}
}
