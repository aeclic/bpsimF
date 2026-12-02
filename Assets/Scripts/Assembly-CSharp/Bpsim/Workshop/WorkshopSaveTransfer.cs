using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Bpsim.Parts;
using Bpsim.UI;

namespace Bpsim.Workshop
{
	internal static class WorkshopSaveTransfer
	{
		private const long MaxSaveBytes = 64L * 1024 * 1024;
		private const long MaxIconBytes = 2L * 1024 * 1024;
		private const int MaxIcons = 128;
		private static readonly Regex IconName = new Regex(@"^ic_[0-9a-f]{8}\.png$", RegexOptions.IgnoreCase);
		private static readonly Regex IconHi = new Regex(@"@btnIcH[:=]\s*(\d+)");
		private static readonly Regex IconLo = new Regex(@"@btnIcL[:=]\s*(\d+)");
		private static string IconDirectory => Path.Combine(WorkshopPlatform.SettingsPath, "PartButtonIcons");

		internal sealed class Payload
		{
			internal string Name;
			internal byte[] Bytes;
			internal readonly Dictionary<string, byte[]> Icons = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
		}

		internal static string SafeName(string value)
		{
			string name = string.Concat((value ?? "").Select(c => Path.GetInvalidFileNameChars().Contains(c)
				|| c < 32 || "<>:\"/\\|?*".IndexOf(c) >= 0 ? '_' : c));
			name = name.Trim(' ', '.');
			return name.Length == 0 ? "Bpsim-Scene" : name.Substring(0, Math.Min(name.Length, 100));
		}

		internal static void WriteCurrent(Stream stream, SchematicsFormat format = SchematicsFormat.Json)
		{
			PartManager manager = PartManager.Instance;
			if (manager == null || !manager.HasActiveScene()) throw new InvalidOperationException("没有可导出的场景。");
			manager.SaveScene(stream, manager.ActiveScene.SceneID, format);
		}

		internal static byte[] ExportCurrent(string name)
		{
			using var save = new MemoryStream();
			using var package = new MemoryStream();
			WriteCurrent(save);
			using (var zip = new ZipArchive(package, ZipArchiveMode.Create, leaveOpen: true))
			{
				string fileName = SafeName(name);
				WriteEntry(zip, "bpsim/" + fileName + ".json", save.ToArray());
				using var compatible = new MemoryStream();
				WriteCurrent(compatible, SchematicsFormat.Csv);
				byte[] compatibleBytes = compatible.ToArray();
				WriteEntry(zip, "save/" + fileName, compatibleBytes);
				AppendIcons(zip, compatibleBytes);
				WriteEntry(zip, "readme.txt", Encoding.UTF8.GetBytes("BPSim 存档\n在游戏的加载存档窗口选择「导入存档」。"));
			}
			return package.ToArray();
		}

		internal static void Import(string path, string stagedIcons = null)
		{
			var payload = Read(path);
			if (stagedIcons != null && Directory.Exists(stagedIcons))
			{
				foreach (string icon in Directory.EnumerateFiles(stagedIcons).Take(MaxIcons))
				{
					string iconName = Path.GetFileName(icon);
					if (IconName.IsMatch(iconName) && new FileInfo(icon).Length <= MaxIconBytes)
						payload.Icons[iconName] = File.ReadAllBytes(icon);
				}
			}
			string directory = WorkshopPlatform.SaveDirectory;
			Directory.CreateDirectory(directory);
			string name = SafeName(payload.Name);
			string extension = Path.GetExtension(name);
			string stem = Path.GetFileNameWithoutExtension(name);
			string target = Path.Combine(directory, name);
			for (int suffix = 2; File.Exists(target) || Directory.Exists(target); suffix++)
				target = Path.Combine(directory, stem + " (" + suffix + ")" + extension);
			bool created = false;
			try
			{
				using (var stream = new FileStream(target, FileMode.CreateNew, FileAccess.Write))
				{
					created = true;
					stream.Write(payload.Bytes, 0, payload.Bytes.Length);
				}
				StoreIcons(payload, IconDirectory);
				SceneLoader.LoadSaveFile(target, SchematicsFormat.Auto);
			}
			catch
			{
				if (created) File.Delete(target);
				throw;
			}
		}

		internal static bool IsArchive(string path)
		{
			using var stream = File.OpenRead(path);
			return IsArchive(stream);
		}

		private static bool IsArchive(Stream stream)
		{
			if (stream.ReadByte() != 'P' || stream.ReadByte() != 'K') return false;
			int type = stream.ReadByte();
			int marker = stream.ReadByte();
			return (type == 3 && marker == 4) || (type == 5 && marker == 6);
		}

		internal static Payload Read(string path, string preferredName = null)
		{
			using var stream = File.OpenRead(path);
			if (stream.Length == 0 || stream.Length > MaxSaveBytes) throw new InvalidDataException("存档文件大小无效。");
			bool zipFile = IsArchive(stream);
			stream.Position = 0;
			var result = new Payload { Name = Path.GetFileName(path) };
			if (!zipFile)
			{
				result.Bytes = WorkshopStorage.ReadSaveBytesForUpload(path) ?? File.ReadAllBytes(path);
				if (!IsSave(result.Bytes)) throw new InvalidDataException("无法识别存档格式。");
				return result;
			}
			using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
			var candidates = new List<(ZipArchiveEntry entry, string name, int priority)>();
			foreach (ZipArchiveEntry entry in zip.Entries)
			{
				string relative = entry.FullName.Replace('\\', '/');
				string name = Path.GetFileName(relative);
				if (name.Length == 0 || entry.Length == 0) continue;
				if (IconName.IsMatch(name))
				{
					if (result.Icons.Count < MaxIcons && entry.Length <= MaxIconBytes)
						result.Icons[name] = ReadEntry(entry);
					continue;
				}
				string extension = Path.GetExtension(name).ToLowerInvariant();
				bool inSave = relative.StartsWith("save/", StringComparison.OrdinalIgnoreCase)
					|| relative.IndexOf("/save/", StringComparison.OrdinalIgnoreCase) >= 0;
				if (entry.Length > MaxSaveBytes || name.Equals("package.json", StringComparison.OrdinalIgnoreCase)
					|| name.Equals("pack.json", StringComparison.OrdinalIgnoreCase) || name.StartsWith("readme", StringComparison.OrdinalIgnoreCase)
					|| extension is ".png" or ".jpg" or ".jpeg" or ".webp" or ".params") continue;
				int priority = relative.StartsWith("bpsim/", StringComparison.OrdinalIgnoreCase) && extension == ".json" ? 16
					: inSave ? 4 : extension is ".contraption" or ".csv" or ".xml" or ".bytes" ? 2 : 1;
				if (!string.IsNullOrEmpty(preferredName) && (string.Equals(name, preferredName, StringComparison.OrdinalIgnoreCase)
					|| string.Equals(Path.GetFileNameWithoutExtension(name), preferredName, StringComparison.OrdinalIgnoreCase)))
					priority += 8;
				candidates.Add((entry, name, priority));
			}
			foreach (var candidate in candidates.OrderByDescending(x => x.priority).ThenByDescending(x => x.entry.Length))
			{
				byte[] data = ReadEntry(candidate.entry);
				ZipArchiveEntry sidecar = zip.GetEntry(candidate.entry.FullName + ".params");
				if (sidecar != null && sidecar.Length > 0 && sidecar.Length <= MaxSaveBytes)
					data = WorkshopStorage.MergeSidecar(data, ReadEntry(sidecar));
				if (!IsSave(data)) continue;
				result.Name = candidate.name;
				result.Bytes = data;
				return result;
			}
			throw new InvalidDataException("压缩包里没有可识别的存档。");
		}

		private static bool IsSave(byte[] data)
		{
			using var stream = new MemoryStream(data, writable: false);
			SchematicsFormat format = Schematics.DetectFormat(stream);
			if (format == SchematicsFormat.None) return false;
			try
			{
				if (format == SchematicsFormat.Json)
				{
					using var reader = new Newtonsoft.Json.JsonTextReader(new StreamReader(stream, Encoding.UTF8, true, 1024, true));
					if (Newtonsoft.Json.Linq.JObject.Load(reader).GetValue("Units", StringComparison.OrdinalIgnoreCase)
						is not Newtonsoft.Json.Linq.JArray) return false;
				}
				stream.Position = 0;
				Schematics save = Schematics.CreateLoader(format).Read(stream);
				return save != null && (format != SchematicsFormat.BpirCsv || save.Units.Count > 0);
			}
			catch (Exception) { return false; }
		}

		internal static void StoreIcons(Payload payload, string directory)
		{
			if (payload.Icons.Count == 0) return;
			Directory.CreateDirectory(directory);
			foreach (var icon in payload.Icons)
			{
				if (icon.Value.Length >= 8 && icon.Value[0] == 137 && icon.Value[1] == 80 && icon.Value[2] == 78 && icon.Value[3] == 71)
					File.WriteAllBytes(Path.Combine(directory, icon.Key.ToLowerInvariant()), icon.Value);
			}
		}

		internal static void AppendIcons(ZipArchive zip, byte[] saveBytes)
		{
			var names = new HashSet<string>();
			foreach (string line in Encoding.UTF8.GetString(saveBytes).Split('\n'))
			{
				Match hi = IconHi.Match(line);
				Match lo = IconLo.Match(line);
				if (!hi.Success || !lo.Success || !int.TryParse(hi.Groups[1].Value, out int high)
					|| !int.TryParse(lo.Groups[1].Value, out int low)) continue;
				uint hash = ((uint)high << 16) | ((uint)low & 0xffff);
				string name = "ic_" + hash.ToString("x8") + ".png";
				if (!names.Add(name)) continue;
				string path = Path.Combine(IconDirectory, name);
				if (!File.Exists(path)) path = Path.Combine(WorkshopPlatform.LegacyDataPath, "Settings", "PartButtonIcons", name);
				if (File.Exists(path) && new FileInfo(path).Length <= MaxIconBytes)
					WriteEntry(zip, "icons/" + name, File.ReadAllBytes(path));
			}
		}

		private static byte[] ReadEntry(ZipArchiveEntry entry)
		{
			using var input = entry.Open();
			using var output = new MemoryStream();
			input.CopyTo(output);
			return output.ToArray();
		}

		private static void WriteEntry(ZipArchive zip, string name, byte[] bytes)
		{
			ZipArchiveEntry entry = zip.CreateEntry(name, CompressionLevel.Optimal);
			entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
			using var stream = entry.Open();
			stream.Write(bytes, 0, bytes.Length);
		}
	}
}
