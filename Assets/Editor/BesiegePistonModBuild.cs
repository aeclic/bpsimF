#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Bpsim.Mods;
using Bpsim.QA;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Bpsim.EditorTools
{
	/// <summary>
	/// 构建外置 <c>Mods/BesiegePiston</c> 活塞范例 Mod DLL、ZIP 分发包与本地安装。
	/// </summary>
	public static class BesiegePistonModBuild
	{
		private const string ModFolderName = "BesiegePiston";

		[MenuItem("Tools/BPSim/Mods/Build BesiegePiston Mod DLL")]
		public static void BuildModMenu()
		{
			string output = BuildMod();
			UnityEngine.Debug.Log("[BesiegePistonModBuild] Built: " + output);
		}

		[MenuItem("Tools/BPSim/Mods/Build BesiegePiston Mod Package (.zip)")]
		public static void BuildPackageMenu()
		{
			string zip = BuildPackage();
			UnityEngine.Debug.Log("[BesiegePistonModBuild] Packaged: " + zip);
		}

		[MenuItem("Tools/BPSim/Mods/Install BesiegePiston Mod Locally")]
		public static void InstallLocalMenu()
		{
			string dst = InstallLocally();
			UnityEngine.Debug.Log("[BesiegePistonModBuild] Installed to: " + dst);
		}

		public static string BuildMod()
		{
			string project = Path.GetDirectoryName(Application.dataPath);
			string modDir = Path.Combine(project, "Mods", ModFolderName);
			string workDir = Path.Combine(project, "_codex_work", "besiege-piston-mod");
			Directory.CreateDirectory(workDir);

			XElement root = XDocument.Load(Path.Combine(modDir, "Mod.xml")).Root;
			string assemblyName = root.Element("Assemblies").Element("Assembly").Attribute("path").Value;
			string output = Path.Combine(modDir, assemblyName);

			UnityEditor.Compilation.Assembly host = CompilationPipeline.GetAssemblies(AssembliesType.Player)
				.First(a => a.name == "Assembly-CSharp");
			List<string> references = host.compiledAssemblyReferences
				.Concat(host.assemblyReferences.Select(a => a.outputPath))
				.Append(host.outputPath)
				.Select(p => Path.IsPathRooted(p) ? p : Path.Combine(project, p))
				.Where(File.Exists)
				.Distinct(StringComparer.OrdinalIgnoreCase)
				.ToList();

			string response = Path.Combine(workDir, "mod-compile.rsp");
			Func<string, string> quote = p => "\"" + Path.GetFullPath(p).Replace('\\', '/') + "\"";
			StringBuilder options = new StringBuilder("-target:library\n-langversion:latest\n-nostdlib+\n-noconfig\n");
			options.AppendLine("-out:" + quote(output));
			foreach (string reference in references) options.AppendLine("-r:" + quote(reference));
			foreach (string source in Directory.GetFiles(Path.Combine(modDir, "Code"), "*.cs")) options.AppendLine(quote(source));
			File.WriteAllText(response, options.ToString(), new UTF8Encoding(false));

			string runtime = Path.Combine(EditorApplication.applicationContentsPath, "MonoBleedingEdge");
			string mono = Path.Combine(runtime, "bin", "mono.exe");
			string compiler = Path.Combine(runtime, "lib", "mono", "4.5", "mcs.exe");
			if (!File.Exists(mono) || !File.Exists(compiler))
			{
				throw new FileNotFoundException("Unity Mono Mod compiler is missing: " + compiler);
			}

			using (Process process = new Process())
			{
				process.StartInfo = new ProcessStartInfo
				{
					FileName = mono,
					Arguments = quote(compiler) + " @" + quote(response),
					WorkingDirectory = project,
					UseShellExecute = false,
					CreateNoWindow = true,
					WindowStyle = ProcessWindowStyle.Hidden,
					RedirectStandardOutput = true,
					RedirectStandardError = true
				};
				process.Start();
				var stdout = process.StandardOutput.ReadToEndAsync();
				var stderr = process.StandardError.ReadToEndAsync();
				if (!process.WaitForExit(60000)) { process.Kill(); throw new TimeoutException("Mod compilation exceeded 60 seconds."); }
				string log = stdout.Result + stderr.Result;
				File.WriteAllText(Path.Combine(workDir, "mod-compile.log"), log, new UTF8Encoding(false));
				if (process.ExitCode != 0) throw new InvalidOperationException("BesiegePiston Mod compilation failed:\n" + log);
			}

			System.Reflection.Assembly loaded = System.Reflection.Assembly.Load(File.ReadAllBytes(output));
			ModScanResult scan = ModAssemblyScanner.Scan(loaded, strict: false);
			if (!scan.Passed)
			{
				throw new InvalidOperationException("BesiegePiston Mod failed ModAssemblyScanner: " + scan.Describe());
			}
			UnityEngine.Debug.Log("[BesiegePistonModBuild] Built & scanned (" + scan.Describe() + "): " + output);
			return output;
		}

		public static string BuildPackage()
		{
			BuildMod();
			string project = Path.GetDirectoryName(Application.dataPath);
			string modDir = Path.Combine(project, "Mods", ModFolderName);
			XElement root = XDocument.Load(Path.Combine(modDir, "Mod.xml")).Root;
			string version = root.Element("Version").Value;
			string assemblyName = root.Element("Assemblies").Element("Assembly").Attribute("path").Value;

			string outDir = Path.Combine(project, "Builds", "Mods");
			Directory.CreateDirectory(outDir);
			string zipPath = Path.Combine(outDir, ModFolderName + "-" + version + ".zip");

			string[] includeFiles =
			{
				"Mod.xml",
				assemblyName,
				"README.md",
				"Atlas/piston_atlas.png",
				"Atlas/piston_skins.txt",
				"Atlas/piston_icons.txt",
				"Audio/piston_extend.wav",
				"Audio/piston_retract.wav",
				"Audio/piston_stop.wav"
			};
			using (FileStream fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write))
			using (ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Create))
			{
				foreach (string rel in includeFiles)
				{
					string full = Path.Combine(modDir, rel.Replace('/', Path.DirectorySeparatorChar));
					if (File.Exists(full))
					{
						zip.CreateEntryFromFile(full, ModFolderName + "/" + rel, System.IO.Compression.CompressionLevel.Optimal);
					}
				}
			}
			return zipPath;
		}

		public static string InstallLocally()
		{
			BuildMod();
			string project = Path.GetDirectoryName(Application.dataPath);
			string src = Path.Combine(project, "Mods", ModFolderName);
			string dst = Path.Combine(ModPaths.Root, ModFolderName);
			Directory.CreateDirectory(dst);

			XElement root = XDocument.Load(Path.Combine(src, "Mod.xml")).Root;
			string assemblyName = root.Element("Assemblies").Element("Assembly").Attribute("path").Value;
			string[] files =
			{
				"Mod.xml",
				assemblyName,
				"README.md",
				"Atlas/piston_atlas.png",
				"Atlas/piston_skins.txt",
				"Atlas/piston_icons.txt",
				"Audio/piston_extend.wav",
				"Audio/piston_retract.wav",
				"Audio/piston_stop.wav"
			};
			foreach (string rel in files)
			{
				string from = Path.Combine(src, rel.Replace('/', Path.DirectorySeparatorChar));
				string to = Path.Combine(dst, rel.Replace('/', Path.DirectorySeparatorChar));
				if (File.Exists(from))
				{
					Directory.CreateDirectory(Path.GetDirectoryName(to));
					File.Copy(from, to, true);
				}
			}
			return dst;
		}

		// ───────────────────────── Batchmode PlayMode QA ─────────────────────────

		private const string QaScenePath = "Assets/Scenes/MainScene.unity";
		private const string QaRunningKey = "ModPistonAndGateQA.Running";
		private const string QaDoneKey = "ModPistonAndGateQA.Done";
		private const string QaStartedKey = "ModPistonAndGateQA.Started";
		private const string QaStartKey = "ModPistonAndGateQA.StartTime";

		public static void RunBatchQa()
		{
			BuildPackage();
			SessionState.SetBool(QaDoneKey, false);
			SessionState.SetBool(QaStartedKey, false);
			SessionState.SetBool(QaRunningKey, true);
			SessionState.SetString(QaStartKey, EditorApplication.timeSinceStartup.ToString("R"));
			PlayerSettings.runInBackground = true;
			EditorSceneManager.OpenScene(QaScenePath, OpenSceneMode.Single);
			EditorApplication.EnterPlaymode();
		}

		[InitializeOnLoadMethod]
		private static void RearmBatchQa()
		{
			if (!Application.isBatchMode || !SessionState.GetBool(QaRunningKey, false) || SessionState.GetBool(QaDoneKey, false))
			{
				return;
			}
			EditorApplication.update -= TickBatchQa;
			EditorApplication.update += TickBatchQa;
		}

		private static void TickBatchQa()
		{
			if (SessionState.GetBool(QaDoneKey, false))
			{
				EditorApplication.update -= TickBatchQa;
				return;
			}
			double start = double.TryParse(SessionState.GetString(QaStartKey, "0"), out double parsed) ? parsed : EditorApplication.timeSinceStartup;
			double elapsed = EditorApplication.timeSinceStartup - start;
			if (elapsed > 240.0)
			{
				FinishBatchQa("TIMEOUT after " + (int)elapsed + "s", 2);
				return;
			}
			if (!EditorApplication.isPlaying)
			{
				if (elapsed > 120.0) FinishBatchQa("PlayMode never started", 3);
				return;
			}
			if (!SessionState.GetBool(QaStartedKey, false))
			{
				SessionState.SetBool(QaStartedKey, true);
				ModPistonAndGateQA.Run();
				return;
			}
			if (ModPistonAndGateQA.IsDone)
			{
				int code = ModPistonAndGateQA.FailureCount == 0 ? 0 : 1;
				FinishBatchQa(ModPistonAndGateQA.Status(), code);
			}
		}

		private static void FinishBatchQa(string summary, int exitCode)
		{
			SessionState.SetBool(QaDoneKey, true);
			SessionState.SetBool(QaRunningKey, false);
			EditorApplication.update -= TickBatchQa;
			UnityEngine.Debug.Log("[BesiegePistonModBuild.QA] exit=" + exitCode + "\n" + summary);
			EditorApplication.Exit(exitCode);
		}
	}
}
#endif
