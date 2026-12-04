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
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

namespace Bpsim.EditorTools
{
	/// <summary>
	/// 构建外置 <c>Mods/BpsimAgent</c> Mod DLL 与分发 ZIP 包（与 <see cref="LevelEditorModBuild"/> 同构）。
	/// 生成的 DLL 独立于游戏本体，可直接放入 PC 与 Android 发行版的 <c>Mods/BpsimAgent/</c> 目录或上传工坊。
	/// </summary>
	public static class BpsimAgentModBuild
	{
		[MenuItem("Tools/BPSim/Mods/Build BpsimAgent Mod DLL")]
		public static void BuildModMenu()
		{
			string output = BuildMod();
			UnityEngine.Debug.Log("[BpsimAgentModBuild] Built: " + output);
		}

		[MenuItem("Tools/BPSim/Mods/Build BpsimAgent Mod Package (.zip)")]
		public static void BuildPackageMenu()
		{
			string zip = BuildPackage();
			UnityEngine.Debug.Log("[BpsimAgentModBuild] Packaged: " + zip);
		}

		[MenuItem("Tools/BPSim/Mods/Install BpsimAgent Mod Locally")]
		public static void InstallLocalMenu()
		{
			string dst = InstallLocally();
			UnityEngine.Debug.Log("[BpsimAgentModBuild] Installed to: " + dst);
		}

		public static string BuildMod()
		{
			string project = Path.GetDirectoryName(Application.dataPath);
			string modDir = Path.Combine(project, "Mods", "BpsimAgent");
			string workDir = Path.Combine(project, "_codex_work", "bpsim-agent-mod");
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
				if (process.ExitCode != 0) throw new InvalidOperationException("BpsimAgent Mod compilation failed:\n" + log);
			}

			// 立即通过 ModAssemblyScanner 验证静态安全扫描结果
			System.Reflection.Assembly loaded = System.Reflection.Assembly.Load(File.ReadAllBytes(output));
			ModScanResult scan = ModAssemblyScanner.Scan(loaded, strict: false);
			if (!scan.Passed)
			{
				throw new InvalidOperationException("BpsimAgent Mod failed ModAssemblyScanner: " + scan.Describe());
			}
			UnityEngine.Debug.Log("[BpsimAgentModBuild] Built & scanned (" + scan.Describe() + "): " + output);
			return output;
		}

		public static string BuildPackage()
		{
			BuildMod();
			string project = Path.GetDirectoryName(Application.dataPath);
			string modDir = Path.Combine(project, "Mods", "BpsimAgent");
			XElement root = XDocument.Load(Path.Combine(modDir, "Mod.xml")).Root;
			string version = root.Element("Version").Value;
			string assemblyName = root.Element("Assemblies").Element("Assembly").Attribute("path").Value;

			string outDir = Path.Combine(project, "Builds", "Mods");
			Directory.CreateDirectory(outDir);
			string zipPath = Path.Combine(outDir, "BpsimAgent-" + version + ".zip");

			string[] includeFiles = { "Mod.xml", assemblyName, "README.md" };
			using (FileStream fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write))
			using (ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Create))
			{
				foreach (string rel in includeFiles)
				{
					string full = Path.Combine(modDir, rel);
					if (File.Exists(full))
					{
						zip.CreateEntryFromFile(full, "BpsimAgent/" + rel, System.IO.Compression.CompressionLevel.Optimal);
					}
				}
			}
			return zipPath;
		}

		public static string InstallLocally()
		{
			BuildMod();
			string project = Path.GetDirectoryName(Application.dataPath);
			string src = Path.Combine(project, "Mods", "BpsimAgent");
			string dst = Path.Combine(ModPaths.Root, "BpsimAgent");
			Directory.CreateDirectory(dst);

			XElement root = XDocument.Load(Path.Combine(src, "Mod.xml")).Root;
			string assemblyName = root.Element("Assemblies").Element("Assembly").Attribute("path").Value;
			string[] files = { "Mod.xml", assemblyName, "README.md" };
			foreach (string rel in files)
			{
				string from = Path.Combine(src, rel);
				if (File.Exists(from)) File.Copy(from, Path.Combine(dst, rel), true);
			}
			return dst;
		}
	}
}
#endif
