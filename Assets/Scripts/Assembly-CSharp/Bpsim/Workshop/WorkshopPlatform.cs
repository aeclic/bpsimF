using System;
using System.IO;
using Bpsim.Mods;
using UnityEngine;

namespace Bpsim.Workshop
{
	internal static class WorkshopPlatform
	{
		internal const int VersionType = 4;
		internal static string DataPath => Application.persistentDataPath;
		internal static string SettingsPath => Path.Combine(WorkshopPaths.Root, "settings");
		internal static string SaveDirectory => Path.Combine(DataPath, "Saves");
		internal static string AddonPath => ModPaths.Root;
		internal static string LegacyDataPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "新创Unity");
		internal static string Text(string chinese, string english) => chinese;

		internal static string VersionSuffix(int version) => version switch
		{
			1 => "O", 2 => "A", 3 => "B", 4 => "BPSim", 5 => "C", _ => string.Empty
		};

		internal static async void PickFile(string title, string filter, Action<string> done, bool keepForSubmission = false)
		{
			try
			{
				using FileSelection selection = await FileAPI.OpenFile(null);
#if UNITY_ANDROID && !UNITY_EDITOR
				if (selection != null && keepForSubmission)
				{
					WorkshopPaths.EnsureDirs();
					string staged = Path.Combine(WorkshopPaths.TmpDir, Guid.NewGuid().ToString("N") + "-" + Path.GetFileName(selection.Path));
					File.Copy(selection.Path, staged);
					done(staged);
					return;
				}
#endif
				done(selection?.Path);
			}
			catch (Exception e)
			{
				ModManager.Ensure().Toast(title + " · " + e.Message);
			}
		}
	}
}
