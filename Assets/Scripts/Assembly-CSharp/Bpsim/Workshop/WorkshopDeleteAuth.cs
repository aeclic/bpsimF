using System;
using System.Security.Cryptography;
using System.Text;

namespace Bpsim.Workshop
{
	/// <summary>
	/// 删除密码：PBKDF2-HMAC-SHA256 派生 + 恒时比较；本地「快捷密码」命中即免输入。
	/// 说明：这是**防手滑/防随意删**的软门槛，不是安全边界（客户端可被改）。
	/// 手写 PBKDF2 是为了不依赖特定 .NET 版本是否提供带 HashAlgorithmName 的 Rfc2898DeriveBytes。
	/// </summary>
	public static class WorkshopDeleteAuth
	{
		public const int DefaultIterations = 100000;
		public const int SaltBytes = 16;
		public const int KeyBytes = 32;

		/// <summary>用明文密码生成一份可存进 pack.json 的删除凭据。</summary>
		public static WorkshopDeleteCred Create(string password)
		{
			password = Normalize(password);
			byte[] salt = new byte[SaltBytes];
			using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
			{
				rng.GetBytes(salt);
			}

			WorkshopDeleteCred cred = new WorkshopDeleteCred();
			cred.algo = "pbkdf2-sha256";
			cred.iterations = DefaultIterations;
			cred.salt = ToHex(salt);
			cred.hash = ToHex(Pbkdf2Sha256(password, salt, DefaultIterations, KeyBytes));
			return cred;
		}

		/// <summary>
		/// 规范化密码（**生成凭据时用的唯一形式**）：
		/// ① 去掉控制字符（\r \n \t）、所有空白（半角/全角空格、NBSP）与零宽/BOM 字符
		///    —— 剪贴板粘贴常带结尾换行/空格，键盘输入没有；
		/// ② **全角 ASCII 折成半角** —— 中文输入法在"全角"模式下键盘打出的 ａｓ２４４，
		///    与半角的 as244 字节完全不同，但它们是"同一个密码"。
		/// 生成与校验都走这里，"粘贴/手输、全角/半角"不再产生两种结果。
		/// </summary>
		public static string Normalize(string password)
		{
			return FoldWidth(StripInvisible(password));
		}

		/// <summary>去掉控制字符 / 所有空白 / BOM / 零宽字符（不改字符宽度）。</summary>
		public static string StripInvisible(string password)
		{
			if (string.IsNullOrEmpty(password)) return string.Empty;
			StringBuilder sb = new StringBuilder(password.Length);
			for (int i = 0; i < password.Length; i++)
			{
				char c = password[i];
				if (char.IsControl(c)) continue;
				if (char.IsWhiteSpace(c)) continue;
				if (c == '\uFEFF' || c == '\u200B' || c == '\u200C' || c == '\u200D' || c == '\u2060') continue;
				sb.Append(c);
			}
			return sb.ToString();
		}

		/// <summary>全角 ASCII（U+FF01..U+FF5E）与全角空格 U+3000 → 半角。</summary>
		public static string FoldWidth(string s)
		{
			if (string.IsNullOrEmpty(s)) return string.Empty;
			StringBuilder sb = new StringBuilder(s.Length);
			for (int i = 0; i < s.Length; i++)
			{
				char c = s[i];
				if (c >= '\uFF01' && c <= '\uFF5E') c = (char)(c - 0xFEE0);
				else if (c == '\u3000') c = ' ';
				sb.Append(c);
			}
			return sb.ToString();
		}

		/// <summary>半角 ASCII → 全角（只用于兼容"历史凭据当初是用全角输入的"）。</summary>
		private static string ExpandWidth(string s)
		{
			if (string.IsNullOrEmpty(s)) return string.Empty;
			StringBuilder sb = new StringBuilder(s.Length);
			for (int i = 0; i < s.Length; i++)
			{
				char c = s[i];
				if (c >= '!' && c <= '~') c = (char)(c + 0xFEE0);
				sb.Append(c);
			}
			return sb.ToString();
		}

		/// <summary>校验时依次尝试的等价写法（规范化后的 + 全角写法）。</summary>
		private static string[] VerifyCandidates(string password)
		{
			string folded = Normalize(password);
			string expanded = ExpandWidth(StripInvisible(password));
			if (string.Equals(folded, expanded, StringComparison.Ordinal)) return new string[] { folded };
			return new string[] { folded, expanded };
		}

		/// <summary>校验明文密码是否与凭据匹配（恒时比较）。</summary>
		public static bool Verify(string password, WorkshopDeleteCred cred)
		{
			if (cred == null || string.IsNullOrEmpty(cred.salt) || string.IsNullOrEmpty(cred.hash))
			{
				return false;
			}

			try
			{
				byte[] salt = FromHex(cred.salt);
				byte[] expected = FromHex(cred.hash);
				int iterations = cred.iterations > 0 ? cred.iterations : DefaultIterations;
				int length = expected.Length > 0 ? expected.Length : KeyBytes;

				// 两种等价写法都试：这样"当初用全角录入的旧凭据"也能用半角输入通过。
				string[] candidates = VerifyCandidates(password);
				for (int i = 0; i < candidates.Length; i++)
				{
					byte[] actual = Pbkdf2Sha256(candidates[i], salt, iterations, length);
					if (FixedTimeEquals(actual, expected)) return true;
				}
				return false;
			}
			catch
			{
				return false;
			}
		}

		/// <summary>该包是否受密码保护。</summary>
		public static bool IsProtected(WorkshopPack pack)
		{
			return pack != null && pack.delete != null && !string.IsNullOrEmpty(pack.delete.hash);
		}

		/// <summary>本地快捷密码是否可以通过（无需用户输入）。</summary>
		public static bool TryShortcut(string id, WorkshopDeleteCred target)
		{
			WorkshopShortcutEntry shortcut = WorkshopLocalStore.GetShortcut(id);
			if (shortcut == null || target == null) return false;
			if (!string.Equals(shortcut.salt, target.salt, StringComparison.OrdinalIgnoreCase)) return false;
			if (!string.Equals(shortcut.hash, target.hash, StringComparison.OrdinalIgnoreCase)) return false;
			return true;
		}

		// ===== 算法 =====

		public static byte[] Pbkdf2Sha256(string password, byte[] salt, int iterations, int length)
		{
			if (iterations < 1) iterations = 1;
			if (length < 1) length = KeyBytes;

			using (HMACSHA256 hmac = new HMACSHA256(Encoding.UTF8.GetBytes(password ?? string.Empty)))
			{
				int hashLength = hmac.HashSize / 8;
				int blocks = (length + hashLength - 1) / hashLength;
				byte[] output = new byte[blocks * hashLength];

				for (int block = 1; block <= blocks; block++)
				{
					byte[] saltWithIndex = new byte[salt.Length + 4];
					Buffer.BlockCopy(salt, 0, saltWithIndex, 0, salt.Length);
					saltWithIndex[salt.Length] = (byte)(block >> 24);
					saltWithIndex[salt.Length + 1] = (byte)(block >> 16);
					saltWithIndex[salt.Length + 2] = (byte)(block >> 8);
					saltWithIndex[salt.Length + 3] = (byte)block;

					byte[] u = hmac.ComputeHash(saltWithIndex);
					byte[] t = (byte[])u.Clone();
					for (int i = 1; i < iterations; i++)
					{
						u = hmac.ComputeHash(u);
						for (int k = 0; k < t.Length; k++) t[k] ^= u[k];
					}

					Buffer.BlockCopy(t, 0, output, (block - 1) * hashLength, hashLength);
				}

				byte[] result = new byte[length];
				Buffer.BlockCopy(output, 0, result, 0, length);
				return result;
			}
		}

		public static string ToHex(byte[] bytes)
		{
			StringBuilder sb = new StringBuilder(bytes.Length * 2);
			for (int i = 0; i < bytes.Length; i++) sb.Append(bytes[i].ToString("x2"));
			return sb.ToString();
		}

		public static byte[] FromHex(string hex)
		{
			if (string.IsNullOrEmpty(hex)) return new byte[0];
			if ((hex.Length & 1) != 0) throw new FormatException("十六进制长度必须为偶数");
			byte[] bytes = new byte[hex.Length / 2];
			for (int i = 0; i < bytes.Length; i++)
			{
				bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
			}
			return bytes;
		}

		private static bool FixedTimeEquals(byte[] a, byte[] b)
		{
			if (a == null || b == null || a.Length != b.Length) return false;
			int diff = 0;
			for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
			return diff == 0;
		}
	}
}
