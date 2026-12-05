using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bpsim.EditorTools
{
    /// <summary>
    /// Android build entry points for bpsim-main.
    ///
    /// Three project-level problems are addressed here:
    ///
    /// 1. "App will not open on Android": the previous release shipped with the Android graphics
    ///    API list left at its default (Vulkan first, then GLES3). On Android the player brings up
    ///    Vulkan and dies while the graphics device thread creates a descriptor update template
    ///    (SIGSEGV in the Vulkan encoder) before the first frame ever reaches the game. Forcing
    ///    OpenGL ES 3.x only removes that path entirely.
    ///
    /// 2. "Android packaging is far too slow": with URP "Strip Unused Post Processing Variants"
    ///    disabled (UniversalRenderPipelineGlobalSettings.m_StripUnusedPostProcessingVariants = 0)
    ///    the URP post shaders keep their whole variant space, so a single UberPost pass tries to
    ///    compile 92160 variants (plus FinalPost 2560 x2). Enabling the strip removes them because
    ///    the project renders with post-processing turned off (camera m_RenderPostProcessing = 0).
    ///    Dropping Vulkan additionally halves the number of shader variants that must be compiled.
    ///
    /// 3. "ARM64 packaging": ARM64 is only reachable through IL2CPP (this editor's Android Mono
    ///    variant ships armeabi-v7a only), and the Havok managed plugin describes three sequential
    ///    structs whose size follows the pointer width.  The ARMv7 player needs 12/16/32 bytes,
    ///    every LP64 target needs 16/32/48.  Only one assembly named Havok.Physics can live under
    ///    Assets, so the ABI is selected before the build by swapping that file, and the build then
    ///    verifies the layout matches the requested architecture instead of trusting the order.
    /// </summary>
    public static class AndroidBuild
    {
        const string ApkDir  = "Builds/Android";
        const string ApkV7a  = "bpsimF_android.apk";
        const string ApkArm64 = "bpsimF_android_arm64.apk";

        const string ManagedHavok     = "Assets/Plugins/Android/Havok.Physics.dll";
        const string Armv7HavokSource = "Tools/HavokAndroid/Armv7/Havok.Physics.dll";
        const string Arm64HavokSource = "Tools/HavokAndroid64/Havok.Physics.dll";

        // The two variants differ only in HpBlockStreamRange/HpLinkedRange/HpCsContactJacRange
        // (12/16/32 on ARMv7, 16/32/48 on every LP64 target).  Their SHA-256 identifies the ABI
        // without parsing metadata, so the build can prove which layout it is about to package.
        const string Armv7HavokSha256 = "C4CE3AADB5D1521B3D91D35D72E8755E3D2BE2DB64B456CFD547F5ED19459F2E";
        const string Arm64HavokSha256 = "E138E4FD284C165C066438EF85FE347932101DE98152EFB713F4FE167F089757";

        static string ProjectRoot => Path.GetFullPath(Path.Combine(Application.dataPath, ".."));

        [MenuItem("Tools/BPSim/Android/Apply Android Settings")]
        public static void ApplyAndroidSettings() => ApplyAndroidSettings(AndroidArchitecture.ARMv7);

        [MenuItem("Tools/BPSim/Android/Apply Android Settings (ARM64)")]
        public static void ApplyArm64AndroidSettings() => ApplyAndroidSettings(AndroidArchitecture.ARM64);

        public static void ApplyAndroidSettings(AndroidArchitecture architecture)
        {
            // --- Graphics API: OpenGL ES 3.x only (no Vulkan) ---
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.OpenGLES3 });

            // --- CPU architecture ---
            PlayerSettings.Android.targetArchitectures = architecture;

            // --- Scripting backend: ARM64 requires IL2CPP; ARMv7 stays on Mono (fast packaging) ---
            bool arm64 = (architecture & AndroidArchitecture.ARM64) != 0;
            PlayerSettings.SetScriptingBackend(BuildTargetGroup.Android,
                arm64 ? ScriptingImplementation.IL2CPP : ScriptingImplementation.Mono2x);

            if (arm64)
            {
                // The player reaches Havok through reflection (Assembly.Load("Havok.Physics") in
                // PlayerSelfTest / HavokBackendProbe) and the Havok assemblies ship as precompiled
                // DLLs, so keep the linker defensive: Low stripping plus the link.xml entries,
                // otherwise the AOT build trims the plugin types the self-test loads by name.
                PlayerSettings.SetManagedStrippingLevel(BuildTargetGroup.Android, ManagedStrippingLevel.Low);
                PlayerSettings.SetIl2CppCompilerConfiguration(BuildTargetGroup.Android,
                    Il2CppCompilerConfiguration.Release);
                PlayerSettings.SetIl2CppCodeGeneration(NamedBuildTarget.Android,
                    Il2CppCodeGeneration.OptimizeSpeed);
            }
            else
            {
                // ARMv7 Mono loads external Mod DLLs at runtime via Assembly.LoadFrom; keep stripping
                // disabled so neither Assembly-CSharp nor UnityEngine/DOTS APIs used by Mods are trimmed.
                PlayerSettings.SetManagedStrippingLevel(BuildTargetGroup.Android, ManagedStrippingLevel.Disabled);
                PlayerSettings.stripEngineCode = false;
            }

            PlayerSettings.Android.minSdkVersion    = AndroidSdkVersions.AndroidApiLevel22;
            // This editor's enum stops at API 32, but its Android toolchain supports installed API 33.
            PlayerSettings.Android.targetSdkVersion = (AndroidSdkVersions)33;
            PlayerSettings.Android.useAPKExpansionFiles = false;
            // IL2CPP cannot split a fat APK per ABI, and the ARM64 package must stay a single .apk.
            PlayerSettings.Android.buildApkPerCpuArchitecture = false;

            EditorUserBuildSettings.buildAppBundle = false; // plain .apk, not .aab
            EditorUserBuildSettings.development    = false;

            AssetDatabase.SaveAssets();
            UnityEngine.Debug.Log($"[AndroidBuild] gl {string.Join(",", PlayerSettings.GetGraphicsAPIs(BuildTarget.Android))} " +
                      $"arch {PlayerSettings.Android.targetArchitectures} backend {PlayerSettings.GetScriptingBackend(BuildTargetGroup.Android)}");
        }

        [MenuItem("Tools/BPSim/Android/Build APK")]
        public static void BuildMenu() => Build();

        /// <summary>Batch/menu entry: apply ARMv7 settings, select the ARMv7 plugin, build the APK.</summary>
        public static void Build() => Build(AndroidArchitecture.ARMv7);

        [MenuItem("Tools/BPSim/Android/Build APK (ARM64)")]
        public static void BuildArm64Menu() => Build(AndroidArchitecture.ARM64);

        /// <summary>Batch entry for the ARM64 package.</summary>
        public static void BuildArm64() => Build(AndroidArchitecture.ARM64);

        /// <summary>
        /// Batch entry for the ARM64 package from any active platform. SwitchActiveBuildTarget
        /// triggers the asset reimport and script recompile a platform change requires, so the
        /// build that follows already sees the Android player assemblies. A menu click cannot do
        /// this inside one call (Unity defers the switch across a domain reload), which is why the
        /// menu entry above still expects the platform to be switched first.
        /// </summary>
        public static void BuildArm64FromAnyPlatform()
        {
            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android)
            {
                if (!EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Android, BuildTarget.Android))
                    throw new BuildFailedException("Could not switch the active build target to Android.");
                UnityEngine.Debug.Log($"[AndroidBuild] active target is now {EditorUserBuildSettings.activeBuildTarget}");
            }
            try
            {
                Build(AndroidArchitecture.ARM64);
            }
            finally
            {
                RestoreStandaloneTarget();
            }
        }

        /// <summary>
        /// Leaves the editor on the desktop target an Android build was started from.  Without this
        /// the editor stays on Android, where the player is IL2CPP-shaped, and pressing Play in the
        /// editor then behaves differently from the usual desktop session.
        /// </summary>
        static void RestoreStandaloneTarget()
        {
            if (EditorUserBuildSettings.activeBuildTarget == BuildTarget.Android)
                EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Standalone, BuildTarget.StandaloneWindows64);
        }

        public static void Build(AndroidArchitecture architecture)
        {
            bool arm64 = (architecture & AndroidArchitecture.ARM64) != 0;
            // Mixed architectures are not supported: Havok needs exactly one managed layout.
            if (arm64 && (architecture & AndroidArchitecture.ARMv7) != 0)
                throw new BuildFailedException("Build ARMv7 and ARM64 as separate packages; the Havok managed layout differs.");

            ApplyAndroidSettings(architecture);
            if (!SelectHavokPlugin(arm64, out string pluginError))
                throw new BuildFailedException(pluginError);

            BeeEnvironment.CollapseCaseDuplicates();
            AssetDatabase.Refresh();

            var scenes = new List<string>();
            foreach (var s in EditorBuildSettings.scenes)
                if (s.enabled) scenes.Add(s.path);
            if (scenes.Count == 0) scenes.Add("Assets/Scenes/MainScene.unity");

            Directory.CreateDirectory(Path.Combine(ProjectRoot, ApkDir));
            string outPath = Path.Combine(ApkDir, arm64 ? ApkArm64 : ApkV7a).Replace('\\', '/');
            EditorUserBuildSettings.SetBuildLocation(BuildTarget.Android, Path.Combine(ProjectRoot, outPath));

            var sw = Stopwatch.StartNew();
            BuildReport report;
            using (new AndroidBuildEnvironment.SdkNetworkTimeout())
            {
                report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes           = scenes.ToArray(),
                    locationPathName = outPath,
                    target           = BuildTarget.Android,
                    targetGroup      = BuildTargetGroup.Android,
                    options          = BuildOptions.None,
                });
            }
            sw.Stop();

            var r = report.summary;
            UnityEngine.Debug.Log($"[AndroidBuild] arch={architecture} result={r.result} size={r.totalSize} bytes " +
                      $"time={sw.Elapsed.TotalSeconds:F1}s steps={r.totalErrors} errors/{r.totalWarnings} warnings -> {outPath}");

            if (Application.isBatchMode)
                EditorApplication.Exit(r.result == BuildResult.Succeeded ? 0 : 1);
        }

        /// <summary>
        /// Puts the Havok.Physics assembly that matches <paramref name="arm64"/> under Assets.
        /// Returns false (with a reason) when the file on disk already has the wrong layout and
        /// the replacement could not be prepared, so the build never silently ships a mismatched ABI.
        /// </summary>
        static bool SelectHavokPlugin(bool arm64, out string error)
        {
            error = null;
            string root = ProjectRoot;
            string target = Path.Combine(root, ManagedHavok);
            string source = Path.Combine(root, arm64 ? Arm64HavokSource : Armv7HavokSource);
            string expectedSha = arm64 ? Arm64HavokSha256 : Armv7HavokSha256;

            if (!File.Exists(target))
            {
                error = $"Missing Havok managed plugin: {ManagedHavok}";
                return false;
            }
            if (!File.Exists(source))
            {
                error = $"Missing {(arm64 ? "ARM64" : "ARMv7")} Havok managed plugin: " +
                        $"{(arm64 ? Arm64HavokSource : Armv7HavokSource)}. " +
                        "Regenerate it with Tools/BuildHavokManagedArm64.ps1 (ARM64) or Tools/PatchHavokManagedAndroid.ps1 (ARMv7).";
                return false;
            }

            if (Sha256(source) != expectedSha)
            {
                error = $"{(arm64 ? Arm64HavokSource : Armv7HavokSource)} is not the expected {(arm64 ? "ARM64" : "ARMv7")} assembly. " +
                        "Regenerate it before building.";
                return false;
            }

            if (Sha256(target) != expectedSha)
            {
                File.Copy(source, target, overwrite: true);
                UnityEngine.Debug.Log($"[AndroidBuild] Havok.Physics.dll switched to the {(arm64 ? "ARM64 (LP64)" : "ARMv7")} layout");
                AssetDatabase.ImportAsset(ManagedHavok, ImportAssetOptions.ForceUpdate);
            }

            if (Sha256(target) != expectedSha)
            {
                error = $"{ManagedHavok} does not hold the {(arm64 ? "ARM64 (16/32/48)" : "ARMv7 (12/16/32)")} layout after import.";
                return false;
            }
            return true;
        }

        static string Sha256(string path)
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            using var stream = File.OpenRead(path);
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", string.Empty);
        }
    }

    /// <summary>
    /// Guardrail preventing Managed Code Stripping from silently trimming UnityEngine/DOTS/Assembly-CSharp
    /// APIs on Mono builds (Android ARMv7 and desktop Standalone), which causes external runtime-loaded Mod
    /// DLLs to fail with MissingMethodException / TypeLoadException.
    /// </summary>
    internal sealed class MonoModStrippingGuard : IPreprocessBuildWithReport, IPostprocessBuildWithReport
    {
        public int callbackOrder => -100;

        // Minimum unstripped sizes (bytes) well below full Unity 2022.2 Mono DLLs (~1331KB / 145KB / 179KB / 737KB)
        // and well above Low-stripped sizes (~601KB / 14KB / 80KB / 73KB).
        static readonly (string fileName, long minBytes)[] RequiredUnstrippedModules =
        {
            ("UnityEngine.CoreModule.dll", 900 * 1024),
            ("UnityEngine.ParticleSystemModule.dll", 80 * 1024),
            ("UnityEngine.IMGUIModule.dll", 120 * 1024),
            ("Unity.Mathematics.dll", 300 * 1024),
        };

        public void OnPreprocessBuild(BuildReport report)
        {
            BuildTargetGroup group = report.summary.platformGroup;
            if (PlayerSettings.GetScriptingBackend(group) != ScriptingImplementation.Mono2x)
                return;

            ManagedStrippingLevel level = PlayerSettings.GetManagedStrippingLevel(group);
            if (level != ManagedStrippingLevel.Disabled)
            {
                UnityEngine.Debug.LogWarning(
                    $"[MonoModStrippingGuard] {group} Mono build had ManagedStrippingLevel={level}; " +
                    "forcing Disabled so external Mod DLLs keep full UnityEngine/DOTS/Assembly-CSharp APIs.");
                PlayerSettings.SetManagedStrippingLevel(group, ManagedStrippingLevel.Disabled);
            }
            if (PlayerSettings.stripEngineCode)
            {
                UnityEngine.Debug.LogWarning(
                    $"[MonoModStrippingGuard] {group} Mono build had stripEngineCode=true; forcing false.");
                PlayerSettings.stripEngineCode = false;
            }
        }

        public void OnPostprocessBuild(BuildReport report)
        {
            BuildTargetGroup group = report.summary.platformGroup;
            if (PlayerSettings.GetScriptingBackend(group) != ScriptingImplementation.Mono2x)
                return;

            string output = report.summary.outputPath;
            if (string.IsNullOrEmpty(output))
                return;

            if (report.summary.platform == BuildTarget.Android &&
                string.Equals(Path.GetExtension(output), ".apk", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(output))
            {
                VerifyApkManagedModules(output);
            }
            else if (report.summary.platform == BuildTarget.StandaloneWindows64 ||
                     report.summary.platform == BuildTarget.StandaloneWindows)
            {
                string dir = Path.GetDirectoryName(output);
                string baseName = Path.GetFileNameWithoutExtension(output);
                string managedDir = Path.Combine(dir ?? string.Empty, baseName + "_Data", "Managed");
                if (Directory.Exists(managedDir))
                    VerifyDirectoryManagedModules(managedDir);
            }
        }

        static void VerifyApkManagedModules(string apkPath)
        {
            using var stream = File.OpenRead(apkPath);
            using var apk = new ZipArchive(stream, ZipArchiveMode.Read);
            // Only enforce if the APK actually ships Mono Managed assemblies.
            if (apk.GetEntry("assets/bin/Data/Managed/Assembly-CSharp.dll") == null)
                return;

            var violations = new List<string>();
            foreach (var (fileName, minBytes) in RequiredUnstrippedModules)
            {
                ZipArchiveEntry entry = apk.GetEntry("assets/bin/Data/Managed/" + fileName);
                if (entry == null)
                    violations.Add($"{fileName} (missing)");
                else if (entry.Length < minBytes)
                    violations.Add($"{fileName} ({entry.Length / 1024}KB < {minBytes / 1024}KB)");
            }
            if (violations.Count > 0)
            {
                throw new BuildFailedException(
                    $"Mono APK {apkPath} appears to have stripped Managed assemblies ({string.Join(", ", violations)}). " +
                    "External Mod DLLs require ManagedStrippingLevel.Disabled.");
            }
        }

        static void VerifyDirectoryManagedModules(string managedDir)
        {
            var violations = new List<string>();
            foreach (var (fileName, minBytes) in RequiredUnstrippedModules)
            {
                string path = Path.Combine(managedDir, fileName);
                if (!File.Exists(path))
                    violations.Add($"{fileName} (missing)");
                else
                {
                    long len = new FileInfo(path).Length;
                    if (len < minBytes)
                        violations.Add($"{fileName} ({len / 1024}KB < {minBytes / 1024}KB)");
                }
            }
            if (violations.Count > 0)
            {
                throw new BuildFailedException(
                    $"Mono player {managedDir} appears to have stripped Managed assemblies ({string.Join(", ", violations)}). " +
                    "External Mod DLLs require ManagedStrippingLevel.Disabled.");
            }
        }
    }
}
