#if UNITY_EDITOR
using System;
using System.IO;
using Bpsim.QA;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Bpsim.EditorTools
{
	public static class PartButtonListQaEditor
	{
		private const string ScenePath = "Assets/Scenes/MainScene.unity";

		private const string RunningKey = "PartButtonListQA.Running";

		private const string DoneKey = "PartButtonListQA.Done";

		private const string StartedKey = "PartButtonListQA.Started";

		private const string StartKey = "PartButtonListQA.StartTime";

		private const double PlayModeTimeout = 180.0;

		private const double TotalTimeout = 300.0;

		public static void RunBatch()
		{
			SessionState.SetBool(DoneKey, false);
			SessionState.SetBool(StartedKey, false);
			SessionState.SetBool(RunningKey, true);
			SessionState.SetString(StartKey, EditorApplication.timeSinceStartup.ToString("R"));
			PlayerSettings.runInBackground = true;
			EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
			EditorApplication.EnterPlaymode();
		}

		[InitializeOnLoadMethod]
		private static void Rearm()
		{
			if (!Application.isBatchMode || !SessionState.GetBool(RunningKey, false) || SessionState.GetBool(DoneKey, false))
			{
				return;
			}
			EditorApplication.update -= Tick;
			EditorApplication.update += Tick;
		}

		private static void Tick()
		{
			if (SessionState.GetBool(DoneKey, false))
			{
				EditorApplication.update -= Tick;
				return;
			}
			double start = double.TryParse(SessionState.GetString(StartKey, "0"), out double parsed) ? parsed : EditorApplication.timeSinceStartup;
			double elapsed = EditorApplication.timeSinceStartup - start;
			if (elapsed > TotalTimeout)
			{
				Finish("timeout after " + (int)elapsed + "s", 2);
				return;
			}
			if (!EditorApplication.isPlaying)
			{
				if (elapsed > PlayModeTimeout)
				{
					Finish("play mode never started", 3);
				}
				return;
			}
			if (!SessionState.GetBool(StartedKey, false))
			{
				SessionState.SetBool(StartedKey, true);
				PartButtonListQA.Run();
				return;
			}
			string status = PartButtonListQA.Status();
			if (status.StartsWith("done:PASS"))
			{
				Finish(status, 0);
			}
			else if (status.StartsWith("done:FAIL"))
			{
				Finish(status, 1);
			}
		}

		private static void Finish(string status, int exitCode)
		{
			if (SessionState.GetBool(DoneKey, false))
			{
				return;
			}
			SessionState.SetBool(DoneKey, true);
			SessionState.SetBool(RunningKey, false);
			EditorApplication.update -= Tick;
			string logPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Logs", "bpsim-buttonlistqa.log"));
			try
			{
				Directory.CreateDirectory(Path.GetDirectoryName(logPath));
				File.WriteAllText(logPath, status + "\n");
			}
			catch (Exception exception)
			{
				Debug.LogWarning("[PartButtonListQA] 写报告失败: " + exception.Message);
			}
			Debug.Log("[PartButtonListQA] === batch finished (" + exitCode + ") ===\n" + status);
			EditorApplication.Exit(exitCode);
		}
	}
}
#endif
