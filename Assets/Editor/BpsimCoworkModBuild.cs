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
	/// 构建外置 <c>Mods/BpsimCowork</c> Mod DLL 与分发 ZIP 包（与 <see cref="BpsimAgentModBuild"/> 同构）。
	/// 产物包含 <c>Mod.xml</c>、<c>BpsimCowork_v100.dll</c>、<c>README.md</c> 以及 <c>Web/</c> 全部静态资源。
	/// </summary>
	public static class BpsimCoworkModBuild
	{
		[MenuItem("Tools/BPSim/Mods/Build BpsimCowork Mod DLL")]
		public static void BuildModMenu()
		{
			string output = BuildMod();
			UnityEngine.Debug.Log("[BpsimCoworkModBuild] Built: " + output);
		}

		[MenuItem("Tools/BPSim/Mods/Build BpsimCowork Mod Package (.zip)")]
		public static void BuildPackageMenu()
		{
			string zip = BuildPackage();
			UnityEngine.Debug.Log("[BpsimCoworkModBuild] Packaged: " + zip);
		}

		[MenuItem("Tools/BPSim/Mods/Install BpsimCowork Mod Locally")]
		public static void InstallLocalMenu()
		{
			string dst = InstallLocally();
			UnityEngine.Debug.Log("[BpsimCoworkModBuild] Installed to: " + dst);
		}

		public static string BuildMod()
		{
			string project = Path.GetDirectoryName(Application.dataPath);
			string modDir = Path.Combine(project, "Mods", "BpsimCowork");
			string workDir = Path.Combine(project, "_codex_work", "bpsim-cowork-mod");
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
				if (process.ExitCode != 0) throw new InvalidOperationException("BpsimCowork Mod compilation failed:\n" + log);
			}

			// 立即通过 ModAssemblyScanner 验证静态安全扫描结果
			System.Reflection.Assembly loaded = System.Reflection.Assembly.Load(File.ReadAllBytes(output));
			ModScanResult scan = ModAssemblyScanner.Scan(loaded, strict: false);
			if (!scan.Passed)
			{
				throw new InvalidOperationException("BpsimCowork Mod failed ModAssemblyScanner: " + scan.Describe());
			}
			UnityEngine.Debug.Log("[BpsimCoworkModBuild] Built & scanned (" + scan.Describe() + "): " + output);
			return output;
		}

		public static string BuildPackage()
		{
			BuildMod();
			string project = Path.GetDirectoryName(Application.dataPath);
			string modDir = Path.Combine(project, "Mods", "BpsimCowork");
			XElement root = XDocument.Load(Path.Combine(modDir, "Mod.xml")).Root;
			string version = root.Element("Version").Value;
			string assemblyName = root.Element("Assemblies").Element("Assembly").Attribute("path").Value;

			string outDir = Path.Combine(project, "Builds", "Mods");
			Directory.CreateDirectory(outDir);
			string zipPath = Path.Combine(outDir, "BpsimCowork-" + version + ".zip");

			string[] topFiles = { "Mod.xml", assemblyName, "README.md" };
			using (FileStream fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write))
			using (ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Create))
			{
				foreach (string rel in topFiles)
				{
					string full = Path.Combine(modDir, rel);
					if (File.Exists(full))
					{
						zip.CreateEntryFromFile(full, "BpsimCowork/" + rel, System.IO.Compression.CompressionLevel.Optimal);
					}
				}
				string webDir = Path.Combine(modDir, "Web");
				if (Directory.Exists(webDir))
				{
					foreach (string file in Directory.GetFiles(webDir, "*", SearchOption.AllDirectories))
					{
						string rel = file.Substring(modDir.Length).TrimStart('\\', '/').Replace('\\', '/');
						zip.CreateEntryFromFile(file, "BpsimCowork/" + rel, System.IO.Compression.CompressionLevel.Optimal);
					}
				}
			}
			return zipPath;
		}

		public static string InstallLocally()
		{
			BuildMod();
			string project = Path.GetDirectoryName(Application.dataPath);
			string src = Path.Combine(project, "Mods", "BpsimCowork");
			string dst = Path.Combine(ModPaths.Root, "BpsimCowork");
			Directory.CreateDirectory(dst);

			XElement root = XDocument.Load(Path.Combine(src, "Mod.xml")).Root;
			string assemblyName = root.Element("Assemblies").Element("Assembly").Attribute("path").Value;
			string[] topFiles = { "Mod.xml", assemblyName, "README.md" };
			foreach (string rel in topFiles)
			{
				string from = Path.Combine(src, rel);
				if (File.Exists(from)) File.Copy(from, Path.Combine(dst, rel), true);
			}
			string srcWeb = Path.Combine(src, "Web");
			string dstWeb = Path.Combine(dst, "Web");
			if (Directory.Exists(srcWeb))
			{
				foreach (string file in Directory.GetFiles(srcWeb, "*", SearchOption.AllDirectories))
				{
					string rel = file.Substring(srcWeb.Length).TrimStart('\\', '/');
					string target = Path.Combine(dstWeb, rel);
					Directory.CreateDirectory(Path.GetDirectoryName(target));
					File.Copy(file, target, true);
				}
			}
			return dst;
		}
	}
}
#endif
