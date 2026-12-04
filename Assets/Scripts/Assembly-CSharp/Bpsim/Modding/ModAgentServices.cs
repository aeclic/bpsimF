using System;
using System.Collections.Generic;
using System.Globalization;
using Bpsim.Levels;
using Bpsim.Parts;
using Bpsim.UI;
using Unity.Entities;
using UnityEngine;

namespace Bpsim.Modding
{
	/// <summary>
	/// 关卡目录摘要（稳定公开契约，供外置 Agent Mod 跨版本使用）。
	/// </summary>
	public sealed class ModAgentLevelInfo
	{
		public string Scene;
		public string Title;
		public string Episode;
		public bool HasContraption;
	}

	/// <summary>
	/// 命令行 / 环境变量 / Android Intent 启动参数覆盖（供外置 Agent Mod 读取，避免 Mod 直接接触 Process 或 JNI）。
	/// </summary>
	public sealed class ModAgentLaunchOverrides
	{
		public bool ForceEnable;
		public int Port;
		public bool? AllowLan;
		public string AuthToken;
	}

	/// <summary>
	/// 宿主向外部 Agent/MCP Mod 暴露的极薄稳定公开门面（包装少量 <c>internal</c> 引擎能力），
	/// 使外置 Mod 无需反射钩子即可跨游戏版本稳定工作。
	/// </summary>
	public static class ModAgentServices
	{
		public const int ApiVersion = 1;

		public static int GetCurrentProcessId()
		{
			try { return System.Diagnostics.Process.GetCurrentProcess().Id; }
			catch { return 0; }
		}

		public static IReadOnlyDictionary<int, PartScene> GetScenes()
		{
			PartManager pm = PartManager.Instance;
			return pm != null ? pm.Scenes : null;
		}

		public static Entity FindPartPrefab(PartTypeInfo info)
		{
			PartManager pm = PartManager.Instance;
			if (pm == null || pm.EntitySpawner == null) return Entity.Null;
			return pm.EntitySpawner.FindPrefab(info);
		}

		public static EntityManager GetPartEntityManager()
		{
			PartManager pm = PartManager.Instance;
			if (pm == null || pm.System == null) return default(EntityManager);
			return pm.System.EntityManager;
		}

		public static float GetSimulationSpeed()
		{
			PartManager pm = PartManager.Instance;
			return pm != null ? pm.SimulationSpeed : 1f;
		}

		public static float SetSimulationSpeed(float speed)
		{
			PartManager pm = PartManager.Instance;
			if (pm == null) return 1f;
			pm.SimulationSpeed = speed;
			return pm.SimulationSpeed;
		}

		public static void StopSimulation()
		{
			PartManager pm = PartManager.Instance;
			if (pm == null || !pm.IsSimulating) return;
			if (SimulationInterface.Instance != null)
			{
				SimulationInterface.Instance.EndSimulation();
			}
			else
			{
				pm.EndSimulation();
			}
		}

		public static void SyncSandboxGround(bool flatGround)
		{
			SandboxMap.Sync(flatGround);
		}

		public static bool TrySetPartJetSettings(EntityManager em, Entity part, PartTypeInfo info, float? force, float? angle)
		{
			if (!PartJetSettings.Supports(info) || !em.Exists(part)) return false;
			PartJetSettings current = PartJetSettings.Read(em, part, info);
			float jf = force ?? current.RequestedForce;
			float ja = angle ?? current.AngleDegrees;
			PartJetSettings.Apply(em, part, PartJetSettings.Clamp(info, jf, ja));
			return true;
		}

		public static bool TrySetPartRemoteCells(PartScene scene, Entity part, string remoteCells)
		{
			if (scene == null) return false;
			if (string.IsNullOrWhiteSpace(remoteCells))
			{
				return PartRemoteConnection.TrySet(in scene.Unmanaged, part, false, default);
			}
			var parsed = PartRemoteConnection.Parse(remoteCells);
			return PartRemoteConnection.TrySet(in scene.Unmanaged, part, true, in parsed);
		}

		public static byte[] CaptureScreenshotPng(int width, int height)
		{
			SceneCamera cam = SceneCamera.Instance;
			if (cam == null || cam.Camera == null) throw new InvalidOperationException("SceneCamera is not available.");
			int w = Mathf.Clamp(width, 128, 2560);
			int h = Mathf.Clamp(height, 128, 1440);
			Texture2D tex = Screenshot.Capture(cam.Camera, w, h);
			try
			{
				return tex.EncodeToPNG();
			}
			finally
			{
				UnityEngine.Object.Destroy(tex);
			}
		}

		// ---- 关卡门面 ----

		public static bool IsLevelCatalogAvailable => LevelCatalog.IsAvailable;

		public static ModAgentLevelInfo GetActiveLevel()
		{
			LevelManager lm = LevelManager.Instance;
			if (lm == null || !lm.HasLevel || lm.Entry == null) return null;
			return new ModAgentLevelInfo
			{
				Scene = lm.Entry.scene,
				Title = lm.Entry.title,
				Episode = lm.Entry.episode,
				HasContraption = !string.IsNullOrEmpty(lm.Entry.contraption)
			};
		}

		public static List<ModAgentLevelInfo> ListLevels(string search = null)
		{
			List<ModAgentLevelInfo> result = new List<ModAgentLevelInfo>();
			if (!LevelCatalog.IsAvailable || LevelCatalog.Levels == null) return result;
			List<LevelEntryJson> levels = LevelCatalog.Levels;
			for (int i = 0; i < levels.Count; i++)
			{
				LevelEntryJson e = levels[i];
				if (!string.IsNullOrEmpty(search)
					&& (e.scene == null || e.scene.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0)
					&& (e.title == null || e.title.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0)
					&& (e.episode == null || e.episode.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0))
				{
					continue;
				}
				result.Add(new ModAgentLevelInfo
				{
					Scene = e.scene,
					Title = e.title,
					Episode = e.episode,
					HasContraption = !string.IsNullOrEmpty(e.contraption)
				});
			}
			return result;
		}

		public static bool TryLoadLevel(string sceneId, out ModAgentLevelInfo loaded, out string error)
		{
			loaded = null;
			error = null;
			LevelManager lm = LevelManager.Instance;
			if (lm == null) { error = "LevelManager is not available."; return false; }
			LevelEntryJson entry = LevelCatalog.FindLevel(sceneId);
			if (entry == null) { error = "Level not found: " + sceneId; return false; }
			StopSimulation();
			if (!lm.Load(entry, out error)) return false;
			loaded = new ModAgentLevelInfo
			{
				Scene = entry.scene,
				Title = entry.title,
				Episode = entry.episode,
				HasContraption = !string.IsNullOrEmpty(entry.contraption)
			};
			return true;
		}

		public static bool TryUnloadLevel()
		{
			LevelManager lm = LevelManager.Instance;
			if (lm == null) return false;
			StopSimulation();
			lm.Unload();
			return true;
		}

		// ---- 启动参数 / 环境变量 / Android Intent 读取 ----

		public static ModAgentLaunchOverrides ReadLaunchOverrides()
		{
			ModAgentLaunchOverrides o = new ModAgentLaunchOverrides();
			try
			{
				if (IsTruthy(Environment.GetEnvironmentVariable("BPSIM_AGENT_BRIDGE"))) o.ForceEnable = true;
				if (int.TryParse(Environment.GetEnvironmentVariable("BPSIM_AGENT_PORT"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int ep)
					&& ep >= 1024 && ep <= 65535)
				{
					o.Port = ep;
				}
				string envLan = Environment.GetEnvironmentVariable("BPSIM_AGENT_LAN");
				if (!string.IsNullOrEmpty(envLan)) o.AllowLan = IsTruthy(envLan);
				string envTok = Environment.GetEnvironmentVariable("BPSIM_AGENT_TOKEN");
				if (!string.IsNullOrWhiteSpace(envTok)) o.AuthToken = envTok.Trim();
			}
			catch (Exception) { }

			try
			{
				string[] args = Environment.GetCommandLineArgs();
				for (int i = 0; i < args.Length; i++)
				{
					string a = args[i];
					if (string.Equals(a, "--agent-bridge", StringComparison.OrdinalIgnoreCase)) o.ForceEnable = true;
					else if (string.Equals(a, "--agent-lan", StringComparison.OrdinalIgnoreCase)) o.AllowLan = true;
					else if (string.Equals(a, "--agent-port", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
					{
						if (int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int p) && p >= 1024 && p <= 65535)
						{
							o.Port = p;
						}
					}
					else if (string.Equals(a, "--agent-token", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
					{
						o.AuthToken = args[++i];
					}
				}
			}
			catch (Exception) { }

#if UNITY_ANDROID && !UNITY_EDITOR
			try
			{
				using (AndroidJavaClass unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
				using (AndroidJavaObject activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity"))
				using (AndroidJavaObject intent = activity?.Call<AndroidJavaObject>("getIntent"))
				{
					if (intent != null)
					{
						if (intent.Call<bool>("getBooleanExtra", "bpsim_agent_bridge", false)) o.ForceEnable = true;
						int intentPort = intent.Call<int>("getIntExtra", "bpsim_agent_port", 0);
						if (intentPort >= 1024 && intentPort <= 65535) o.Port = intentPort;
						if (intent.Call<bool>("hasExtra", "bpsim_agent_lan"))
						{
							o.AllowLan = intent.Call<bool>("getBooleanExtra", "bpsim_agent_lan", false);
						}
						string intentToken = intent.Call<string>("getStringExtra", "bpsim_agent_token");
						if (!string.IsNullOrWhiteSpace(intentToken)) o.AuthToken = intentToken.Trim();
					}
				}
			}
			catch (Exception) { }
#endif
			return o;
		}

		private static bool IsTruthy(string v)
		{
			if (string.IsNullOrWhiteSpace(v)) return false;
			string s = v.Trim().ToLowerInvariant();
			return s == "1" || s == "true" || s == "yes" || s == "on";
		}
	}
}
