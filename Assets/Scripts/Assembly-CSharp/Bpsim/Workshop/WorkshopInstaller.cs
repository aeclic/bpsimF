using System;
using System.IO;
using Bpsim.Mods;
using Bpsim.Parts;

namespace Bpsim.Workshop
{
	public static class WorkshopInstaller
	{
		public static void Install(WorkshopPack pack, string zipPath, Action<bool, string> done)
		{
			if (pack.IsSave) StageSave(pack, zipPath, done);
			else InstallAsAddon(pack, zipPath, done);
		}

		public static void InstallAsAddon(WorkshopPack pack, string zipPath, Action<bool, string> done)
		{
			Run(done, () =>
			{
				Verify(pack, zipPath);
				ModPackage mod = ModManager.Ensure().InstallZip(zipPath);
				WorkshopLocalStore.SetInstalled(pack.id, pack.version, pack.sha256, zipPath, "addon");
				WorkshopAddonIds.Set(pack.id, mod.Id);
				return "已安装 " + mod.Id;
			});
		}

		public static void InstallAsSave(WorkshopPack pack, string zipPath, Action<bool, string> done)
		{
			StageSave(pack, zipPath, (ok, message) =>
			{
				if (ok) ImportStaged(pack.id, done);
				else done(false, message);
			});
		}

		private static void StageSave(WorkshopPack pack, string zipPath, Action<bool, string> done)
		{
			Run(done, () =>
			{
				Verify(pack, zipPath);
				var payload = WorkshopSaveTransfer.Read(zipPath, pack.save?.level);
				string folder = Path.Combine(WorkshopPaths.StagedDir, Path.GetFileNameWithoutExtension(WorkshopDownloader.FinalPath(pack)));
				Directory.CreateDirectory(folder);
				string target = Path.Combine(folder, WorkshopSaveTransfer.SafeName(payload.Name));
				File.WriteAllBytes(target, payload.Bytes);
				WorkshopSaveTransfer.StoreIcons(payload, Path.Combine(folder, "icons"));
				WorkshopLocalStore.SetStaged(pack.id, pack.version, payload.Name, CurrentVersionType(), target);
				WorkshopLocalStore.SetInstalled(pack.id, pack.version, pack.sha256, target, "save");
				return "已暂存 " + payload.Name;
			});
		}

		public static void ImportStaged(string id, Action<bool, string> done)
		{
			Run(done, () =>
			{
				var staged = WorkshopLocalStore.GetStaged(id);
				if (staged == null || !File.Exists(staged.path)) throw new FileNotFoundException("找不到暂存存档，请重新下载。");
				WorkshopSaveTransfer.Import(staged.path, Path.Combine(Path.GetDirectoryName(staged.path), "icons"));
				return "已加载 " + staged.level;
			});
		}

		internal static void UninstallAddon(string id)
		{
			ModManager.Ensure().Uninstall(WorkshopAddonIds.Get(id));
			WorkshopAddonIds.Remove(id);
		}

		public static void Uninstall(WorkshopPack pack, Action<bool, string> done)
		{
			Run(done, () =>
			{
				if (pack.IsAddon || WorkshopLocalStore.GetInstalled(pack.id)?.contentType == "addon")
					UninstallAddon(pack.id);
				WorkshopLocalStore.RemoveInstalled(pack.id);
				return "已卸载 " + pack.name;
			});
		}

		private static void Verify(WorkshopPack pack, string path)
		{
			if (pack == null || string.IsNullOrEmpty(pack.sha256)
				|| !string.Equals(pack.sha256, WorkshopDownloader.Sha256File(path), StringComparison.OrdinalIgnoreCase))
				throw new InvalidDataException("工坊文件的 SHA-256 校验失败。");
		}

		private static void Run(Action<bool, string> done, Func<string> action)
		{
			string message;
			try { message = action(); }
			catch (Exception e) { done(false, e.Message); return; }
			done(true, message);
		}

		public static int CurrentVersionType() => WorkshopPlatform.VersionType;
		public static string CurrentLevelName() => PartManager.Instance?.ActiveScene?.SceneName;
		public static string ResolveSavePath(int version, string level) =>
			Path.Combine(WorkshopStorage.SaveDirectory(version), WorkshopSaveTransfer.SafeName(level) + ".json");

		public static bool SaveCurrentContraptionToDisk()
		{
			string name = CurrentLevelName();
			if (string.IsNullOrEmpty(name)) return false;
			WorkshopPaths.EnsureDirs();
			string path = Path.Combine(WorkshopPaths.TmpDir, "upload-" + Guid.NewGuid().ToString("N") + ".json");
			Directory.CreateDirectory(WorkshopPlatform.SaveDirectory);
			try
			{
				using (var stream = File.Create(path)) WorkshopSaveTransfer.WriteCurrent(stream);
				string target = ResolveSavePath(CurrentVersionType(), name);
				if (File.Exists(target)) File.Replace(path, target, target + ".bak");
				else File.Move(path, target);
				return true;
			}
			catch (Exception e)
			{
				UnityEngine.Debug.LogWarning(e.Message);
				return false;
			}
			finally { if (File.Exists(path)) File.Delete(path); }
		}
	}

	internal static class WorkshopAddonIds
	{
		private static string Key(string id) => "WorkshopAddonId." + id;
		internal static string Get(string id) => UnityEngine.PlayerPrefs.GetString(Key(id), id);
		internal static void Set(string id, string modId) => UnityEngine.PlayerPrefs.SetString(Key(id), modId);
		internal static void Remove(string id) => UnityEngine.PlayerPrefs.DeleteKey(Key(id));
	}
}
