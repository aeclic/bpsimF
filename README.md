<p align=center><img width="600" src="README-assets/simF_logo.png"></p>
<h1 align="center">Bad Piggies fan-made game: BPLE's simulator, F version</h1>
<p align="center">Chinese version / 中文版: <a href="./README.ch_ZN.md">README.ch_ZN.md</a></p>

> [!WARNING]
> **This project was developed and tested almost entirely with AI assistance.**
>
> It is a secondary development of the decompiled BPSIM 2022.2.7 project. Reference projects include besiege, bple, bpir, bpss, bprc and others. After that, the AI kept stitching code blocks together on its own, and testing is incomplete.

> [!NOTE]
> This repository has **no affiliation** with Rovio Entertainment or Bad Piggies, and is not endorsed by them. Names such as "捣蛋猪" and "BP" are used only for technical identification; the repository owner holds no related trademarks. The output DLL/CS file names keep the original names purely for convenience of communication.

## Introduction

BpsimF is a fan-made simulator of *Bad Piggies* that aims to recreate the BPLE building experience in Unity: gridless free assembly, levels organized by chapter, and a physics sandbox where "piles of parts don't lag".

Unlike the usual "one part, one GameObject" approach, parts here are ECS entities. Rendering uses a custom BatchRendererGroup + DOTS Instancing pipeline. Physics uses Unity.Physics, a patched Havok runtime, and a Unity 2022 port of Box3D. As a result, a vehicle with 20,000 parts still runs at interactive frame rates (see [Performance](#performance)).

The current version is `0.1.0`, a **playable work-in-progress build**: building, level select, simulation, mods, and the Windows / Android packaging pipelines all work. Gameplay details are still being filled in against BPLE / BPIR / BPSS. Downloadable Windows / Android builds are on [Releases](https://github.com/aeclic/bpsimF/releases).

![Build screen: 7992 parts, 145 FPS](README-assets/demo1.png)

*Screenshot from an early version: 7992 parts / 9089 joints. Source: [systemd-archived/bpsim](https://github.com/systemd-archived/bpsim)*

## Tech stack

| Area | Solution |
|------|----------|
| Engine | Unity `2022.2.23f1c1` (Unity China version) |
| Architecture | DOTS / ECS: Entities `1.0.0-pre.44`, Collections `2.1.0-pre.11`, Burst `1.8.4`, Mathematics `1.2.6` |
| Physics | Unity.Physics `1.0.0-pre.44` + Havok.Physics (locally patched runtime) + Box3D (AnvilPhysics) |
| Rendering | URP `14.0.7`; parts are batch-instanced with BatchRendererGroup; UI uses uGUI + TextMeshPro |
| Input | Input System `1.7.0` (keyboard/mouse + touch) |
| Mod panels | Vuplex WebView (HTML/CSS/JS panels) |
| Serialization / async | Newtonsoft.Json / UniTask |
| Mods | Built-in Mod system (Besiege-style `Mod.xml` manifest + GUID + entry-point hooks), **does not depend on BepInEx** |

`Packages/` contains **embedded** (`file:` / `source: embedded`) DOTS, URP and Burst packages, plus a placeholder Havok package whose only job is to define `HAVOK_PHYSICS_EXISTS`. The real Havok runtime is `Havok.Physics.dll` and `x86_64/HavokNative.dll` in `Assets/Plugins/`.

## Features and completion

| Module | Status | Notes |
|--------|--------|-------|
| Gridless building | ✅ | Place, drag, rotate, scale, delete, undo; grid snapping can be turned off |
| Layers | ✅ | Layers 1–16, per-layer grid maps, cross-layer overlap, layers 2..N weld to layer 1 |
| QuickBuild | ✅ | Tap to rotate, long-press to drag, auto-align (`InteractionSettings.QuickBuild`, on by default) |
| Parts | ✅ 49 PartTypes | Frame / beam / wheel / motor / spring / TNT / balloon / propeller / jet engine / suction gun / pig / skin parts, etc. |
| Levels | ✅ 274 levels | Loaded by BPLE index; terrain is extruded from 2D triangles into thick prisms; last level and save are restored automatically |
| Level select | ✅ | BPLE-style square number tiles, 8 columns per chapter |
| Physics | ✅ | Unity.Physics + Havok; optional MegaStructure (whole-vehicle rigid body) |
| Mods | ✅ | `Mod.xml` manifest, web panels, managed plugins, static assembly scanning, GUID save binding, workshop install |
| Android | ✅ | Mono2x + ARMv7 + GLES3, minSdk 22, can build APK |
| Gameplay goals / level mechanisms | 🚧 | sandbox, race, story chapters still being added |
| Multiplayer | ❌ | None |

## Performance

Measured on the dev machine (details in [`BPSIM_MEGA_STRUCTURE.md`](docs/BPSIM_MEGA_STRUCTURE.md)):

| Test vehicle | Parts | Before | After | Notes |
|--------------|------:|-------:|------:|-------|
| 天使座 (Angel) | 20,405 | 238.4 ms/step | **33.4 ms/step** | 180,832 constraints; StartSimulation 898 → 483 ms |
| 天使座 (spinning, ω=32) | 20,405 | 358.1 ms/step | **31.8 ms/step** | After fixing self-collisions caused by AABB inflation |
| 不败荣光 (Undefeated Glory) | 1,648 | 6.30 ms/step | **3.80 ms/step** | StartSimulation 86.0 → 65.8 ms |

Key techniques:

- **MegaStructure**: merges the whole vehicle into one rigid body with a compound collider. Parts are attached only visually and detach when impact speed exceeds `MegaStructureBreakSpeed`. Pairwise constraints between parts are no longer built (total joints drop from 180,832 to one per vehicle).
- **JobChunk mirroring / driving**, and ray culling using per-vehicle category bits (especially noticeable with a vehicle that has 1,161 wheels).
- Targeted fixes for same-vehicle self-collisions caused by AABB inflation at high spin speed, jitter at low time-scale multipliers, and quadratic overhead in the build behavior layer.

Known limits: at 20,000 parts the compound BVH build takes about 211 ms; physics island splitting is not implemented; `MegaPartDamage` is not yet enabled; there are no per-part rigid bodies under MegaStructure.

Re-test entry point: `perf/` contains `run.sh` / `build.sh` / `launch_editor.py`, which call `Bpsim.QA.SpinPerfProbe.Run` through the editor HTTP bridge and parse the `Editor.log` output. `天使座`, `不败荣光` and `bpsim1号机` are test-vehicle CSVs in the repository root.

## Directory structure

```
Assets/
├─ Scenes/MainScene.unity          The only build entry (Game.unity is a backup, BrandSplash is editor preview only)
├─ Scripts/Assembly-CSharp/Bpsim/
│  ├─ Parts/                       Part definitions, simulation systems, skins (Simulation / Gameplay / Skin)
│  ├─ UI/                          Build HUD, toolbar, layer panel, property panel, level select…
│  ├─ Rendering/                   BatchRendererGroup part rendering, Sprite / materials
│  ├─ Levels/                      Level index, import, session
│  ├─ Mods/ + Modding/             Mod loading (Mod.xml / scanner / entry hooks), panels, workshop
│  ├─ QA/                          Runtime probes and self-tests
│  ├─ Templates/ Physics/ Background/ Collections/ Serialization/…
├─ Editor/Bpsim/                   Windows / Android build scripts
├─ Editor/DshBridge/               Editor HTTP bridge (for automation / testing, default 127.0.0.1:8791)
├─ Plugins/                        Havok, DOTS player assemblies, third-party DLLs
├─ StreamingAssets/                Levels / Mods / WebPanels — excluded by .gitignore, not distributed with the repo
├─ Vuplex/                         WebView
└─ Resources/ Texture2D/ Material/ Shader/…
Packages/                          Embedded DOTS / URP / Burst packages and the Havok placeholder package
Tools/                             Binary patches, brand baking, unity-batch.bat
Mods/                              Moved to a separate repo aeclic/badpiggies-editor-sim-mod (see "Mods repository")
perf/                              Performance test scripts, vehicle CSVs, sampling logs
Brand/                             Brand wordmark / icon / splash assets
README-assets/                     README screenshots
*.md                               Topic-specific development notes (see "Documentation map")
```

There are about 350 `.cs` files under `Assets/Scripts/Assembly-CSharp/Bpsim/`: Parts 149, UI 52, QA 22, Templates 19, Rendering 15, Mods 13, Levels 8…

## Quick start

### Environment

- Unity **2022.2.23f1c1** (Unity China version, matching `ProjectSettings/ProjectVersion.txt`); other versions are untested.
- Windows 10/11 x64. Android builds additionally need Unity's Android module plus JDK / SDK / NDK.
- In the repository, `*.dll`, `*.so`, `*.png` and similar files use **Git LFS**: run `git lfs install` before cloning, otherwise you get LFS pointer files.
- On first open, Unity resolves the embedded packages in `Packages/`; no network access to pull registry versions is needed.

### Run

1. Open the repository root (not `Assets/`) with Unity Hub.
2. Open `Assets/Scenes/MainScene.unity` and press Play. Only this one scene is included in builds.
3. Keyboard/mouse and touch input are adapted uniformly by `Assets/Scripts/BpsimCompat/BpsimInputModule.cs` (the project uses a precompiled `UnityEngine.UI.dll`, so the Input System's own UI module can't be attached directly).

> **Data preparation (important)**
>
> The whole `Assets/StreamingAssets/` directory is excluded by `.gitignore` (`/[Aa]ssets/StreamingAssets/`), so the repository on GitHub contains **source code only**. It does not include the 274 levels' data, the built-in Mods, or the WebPanels. After cloning, the main scene still opens, but the Console shows `[BpsimLevels] StreamingAssets/BpsimLevels is missing; the level importer stays disabled. Run Tools/BPSim/export_levels.py --write.`; the level importer is disabled and level select is empty. (The export script mentioned in that message is also not in the repository; see "Known limitations".)
>
> You need to prepare `Assets/StreamingAssets/BpsimLevels/` yourself (`index.json`, `levels/`, `contraptions/`, `textures/`, `prefabs.json`), plus `Assets/StreamingAssets/Mods/` and `Assets/StreamingAssets/WebPanels/`. The field comments in `LevelBootstrap` and `LevelCatalog` serve as the format documentation.

### Build (Windows)

`Assets/Editor/Bpsim/WindowsPlayerBuild.cs` has no menu item; it only provides batch / bridge entry points:

```bat
set UNITY_EXE=C:\Program Files\Unity\Hub\Editor\2022.2.23f1c1\Editor\Unity.exe
Tools\unity-batch.bat -executeMethod Bpsim.EditorTools.WindowsPlayerBuild.BuildDefault
```

The default output is `Builds/HavokTest/bpsim.exe`; add `-outDir <directory>` to choose another location. `Tools/unity-batch.bat` first clears proxy environment variables that exist in duplicate with different casing (having both `NO_PROXY` and `no_proxy` makes Bee fail with `BuildProgram exited with code -532462766`), and writes its log to `Logs/unity-batch.log`.

Inside the editor you can also use DshBridge (default `http://127.0.0.1:8791/api`, starts automatically when the project opens; `DSH_BRIDGE_PORT` overrides the port):

```json
{"method":"invoke_static","params":{"type":"Bpsim.EditorTools.WindowsPlayerBuild","method":"Build","args":["Builds/HavokTest"]}}
```

### Build (Android)

Use the menu items `Tools/BPSim/Android/Apply Android Settings` and `Tools/BPSim/Android/Build APK`, or the batch command:

```bat
Tools\unity-batch.bat -executeMethod Bpsim.EditorTools.AndroidBuild.Build
```

Output is `Builds/Android/bpsimF_android.apk` (about 82 MB). The script forces **GLES3 (Vulkan not enabled)**, **ARMv7**, **Mono2x**, `minSdk 22`, and a regular APK (not AAB). It also strips URP post-processing variants to avoid compiling more than 90,000 shader variants at once.

#### ARM64 build

Use the menu `Tools/BPSim/Android/Build APK (ARM64)`, or the batch command:

```bat
Tools\unity-batch.bat -executeMethod Bpsim.EditorTools.AndroidBuild.BuildArm64
```

Output is `Builds/Android/bpsimF_android_arm64.apk`. ARM64 can only use **IL2CPP** (this editor's Android Mono variant only has `armeabi-v7a`), and Havok's managed struct layout differs from ARMv7 (16/32/48 vs. 12/16/32), so the two ABIs must be built separately. The build script automatically swaps `Assets/Plugins/Android/Havok.Physics.dll` and verifies the on-disk hash against the `lib/arm64-v8a/libHavokNative.so` inside the APK.

> [!WARNING]
>**The IL2CPP conversion currently fails at URP**: `Assets/Plugins/Unity.RenderPipelines.*.dll` are decompiled player versions, and `NativeArrayUnsafeUtility::SetAtomicSafetyHandle`, referenced by `BuddyAllocator.GetNativeArray`, can't be resolved by IL2CPP. URP needs to be replaced with the official packages first (the manifest currently has no `com.unity.render-pipelines.*`). See [`docs/BPSIM_ANDROID_ARM64.md`](docs/BPSIM_ANDROID_ARM64.md) for details.

### Patches you may need after opening the project

The binaries committed to the repository are **already patched**; you only need to re-run these after updating Unity packages, replacing DLLs, or re-importing the original packages. The scripts are idempotent and can be run repeatedly:

| Script | Purpose |
|--------|---------|
| `Tools/PatchHavokNative.py` | Patches two checks in `HavokNative.dll` (`HP_CheckCompatibility` returns 1 directly, `UnityPluginLoad` skips the vtable check) |
| `Tools/PatchHavokNativeAndroid.py` | Applies the same patches to the Android `libHavokNative.so` (length unchanged; the file name must match the case of `DllImport("HavokNative")`, otherwise it won't load on Android) |
| `Tools/PatchUrpCoreUtils.py` | Changes URP `CoreUtils::Destroy` to use `DestroyImmediate` in edit mode (`--verify-only` / `--restore`) |
| `Tools/PatchBurstILPPWarning.py` | Marks "BPSIM PATCH" in `BurstCompiler.cs` to suppress the "not a known Burst entry point" error from precompiled third-party plugins |

`Assets/Editor/BpsimEditorBootstrap.cs` turns off `JobsUtility.JobDebuggerEnabled` when the editor loads. The DOTS / Entities / Physics / Havok assemblies in `Assets/Plugins/` come from release player builds, and their container types have no embedded `AtomicSafetyHandle`, so enabling the debugger instead reports "uses the [NativeContainer] but has no AtomicSafetyHandle embedded".

## Mod development

This project's Mod system **does not depend on BepInEx** (the old BepInEx channel has been removed; see [`BEPINEX_MODDING.md`](docs/BEPINEX_MODDING.md)). A Mod is simply a directory under `persistentDataPath/Mods/<any directory>/` (on Windows: `%USERPROFILE%\AppData\LocalLow\bprc\bpsimF\Mods\`) containing a `Mod.xml`, plus `panel.html/css/js` and/or managed DLLs depending on the type.

- Manifest: `Mod.xml` (the old `manifest.json` is still supported), with an `<ID>` GUID. Saves recognize only the GUID, so renaming the folder doesn't invalidate saves.
- Content-only pack: declare only `<Resources><Panel …/></Resources>`; it is loaded by Vuplex and is draggable.
- Code pack: `<EntryPoint type="…" />` + `<Assemblies><Assembly path="…" /></Assemblies>`, with the entry class inheriting `Bpsim.Modding.ModEntryPoint`. If you omit `<Assemblies>` and put `.cs` files in `Code/`, the host compiles them at runtime (CodeDom).
- Adding parts: `ModParts.TryAddVariant(PartType.MetalFrame, 12, 9001, "直角三角框", out error)` clones a base part under a new index, and it then appears in the selector's variant list.
- A static assembly scan runs before loading: anything referencing `Steamworks` / `Mono.Cecil` / Roslyn, using `PInvoke`, or touching `System.Reflection.Emit` and the like is rejected outright.

In game, press **F10** (or "Open Mod Manager" in settings) to open the list. There are three built-in samples: `example-addon/` (`Mod.xml`, panel only), `netease-music/` (old `manifest.json`, verifies compatibility), and `bpir-frame-shapes/` (a **source-code Mod** that registers three deformed-frame variants, used to test the whole pipeline in practice). For the full field list, `Modding.xml` configuration, hook list, scanning rules and migration notes, see [`BPSIM_MODDING.md`](docs/BPSIM_MODDING.md).

`Mods/FrameShapes/` still holds the source of the old **BepInEx 5.4.23.2** plugin ("bp-rebooted ECS frame shapes"), but `FrameShapesBuildPostprocessor` and the BepInEx glue layer have been deleted, so no build step deploys it any more. To use it, rewrite it as a normal Mod package based on `ModEntryPoint`. The source now lives in `Mods/FrameShapes/` of the separate repository `aeclic/badpiggies-editor-sim-mod`.

## Mods repository

Two Mods (the level editor and the bp-rebooted frame shapes), along with the vendored Rust editor and water assets, have been split into the separate repository [`aeclic/badpiggies-editor-sim-mod`](https://github.com/aeclic/badpiggies-editor-sim-mod) (a fork of upstream `LambdaEd1th/badpiggies-editor`, keeping the same **AGPL-3.0-or-later** license). `Mods/LevelEditor/`, `Mods/LevelEditor/ThirdParty/` and `Mods/FrameShapes/` are now maintained only in that repository and are no longer tracked here. The generators in `Tools/LevelEditor/` stay here because they need this project's Unity editor to run.

The build process is unchanged; only the paths now come from that repository. `LevelEditorModBuild.BuildMod()` compiles `Mods/LevelEditor/Code/*.cs` with `mcs.exe` into `BpsimLevelEditor.dll`, and `BuildWaterAssets()` copies `Shaders/`, `Textures/` and `Web/bpsim/ultimate-water/` into `Assets/Editor/LevelEditorModAssets/` and packs them into `Mods/LevelEditor/Assets/water-windows.bundle`. Both output directories remain in `.gitignore` because they can be rebuilt. To use them, clone the separate repository as this project's `Mods/`: most generators resolve paths as `Path(__file__).parents[2] / "Mods" / "LevelEditor"` (`sync_editor.py` and `extract_ultimate_water.py` additionally accept `--project`), and `LevelEditorModBuild` also hard-codes `Mods/LevelEditor`.

## Known limitations

- **A very high proportion is AI-generated.** In many places the logic and UI "run" but have not been through full regression. When you hit a problem, check the corresponding `BPSIM_*.md` development note first; it usually records the root cause and trade-offs at the time.
- **Level data is not in the repository** (see "Data preparation"). `Tools/BPSim/export_levels.py` and `Tools/BPSim/StripNativeContainerForEditor.ps1`, referenced in comments in `LevelBootstrap` / `BpsimEditorBootstrap`, are also **not in this repository** (these scripts were not distributed with it). Read those paths as "historical leftovers".
- **Android has only been verified with 32-bit ARMv7 + GLES3 + Mono**; ARM64, IL2CPP and Vulkan have had no regression testing. Differences between GLES3 drivers on low-end devices may still cause texture or touch problems.
- **Performance numbers are single-machine measurements** and don't represent all hardware. MegaStructure has a known BVH build stall on large vehicles and the "no per-part rigid bodies" trade-off.
- **Editor hot reload is not guaranteed**: after changing code, `AssetDatabase.Refresh` sometimes doesn't trigger recompilation (and never does in Play Mode). After changes, reopen manually or compile through `unity-batch.bat`.
- `WindowsPlayerBuild` has no menu item and can only be invoked via batch or DshBridge. `DshBridge` defaults to port `8791` (`DSH_BRIDGE_PORT` overrides it), and the `perf/` scripts are written for this port.
- The `sc-*.png` files in the root are level screenshots from development, and `KNSMZ_Save.js` is unrelated to this project; neither takes part in the build.

## Documentation map

The `*.md` files in the repository root are topic notes left over from development, grouped by subject:

**Building and UI**

- [`BPSIM_GRIDLESS_FREETRANSFORM.md`](docs/BPSIM_GRIDLESS_FREETRANSFORM.md): ECS port of gridless building and free transform; `PartFreeTransform`, the 11-column CSV, and the XML fields `gridlessX/gridlessY/fineAngle/partScale*`.
- [`BPSIM_QUICKBUILD_INTERACTION.md`](docs/BPSIM_QUICKBUILD_INTERACTION.md): implementation and limits of tap-to-rotate / long-press-to-drag / auto-align.
- [`BPSIM_LAYERS_CONNECTIONS.md`](docs/BPSIM_LAYERS_CONNECTIONS.md): layers 1–16, per-layer grids, cross-layer overlap, and welding to layer 1.
- [`BPSIM_BUILD_PAGE_LAYOUT.md`](docs/BPSIM_BUILD_PAGE_LAYOUT.md): bottom scene tabs and the 92-high layer strip inside the part list.
- [`BPSIM_BUILD_UI_REPAIR.md`](docs/BPSIM_BUILD_UI_REPAIR.md): fixes for build-UI input pass-through and the property panel.
- [`BUILD_TOOLBAR.md`](docs/BUILD_TOOLBAR.md): top build toolbar (modeled on the main BPRC project).
- [`BPSIM_LEVEL_MENU_TILES.md`](docs/BPSIM_LEVEL_MENU_TILES.md): BPLE-style square number level-select tiles (`#70C030` fill / `#3A542C` outline, 108 px, 8 columns).
- [`DEBUG_CONSOLE_PORT.md`](docs/DEBUG_CONSOLE_PORT.md): porting the Debug console from BPRC 2026.3.2.

**Simulation and performance**

- [`BPSIM_MEGA_STRUCTURE.md`](docs/BPSIM_MEGA_STRUCTURE.md): whole-vehicle rigid-bodying, break thresholds, 20k-part data and known limits.
- [`BPSIM_GAMEPLAY_PERF_FIX.md`](docs/BPSIM_GAMEPLAY_PERF_FIX.md): quadratic overhead in the behavior layer for large saves.
- [`BPSIM_SPIN_PERF_FIX.md`](docs/BPSIM_SPIN_PERF_FIX.md): same-vehicle self-collision caused by AABB inflation at high spin speed.
- [`BPSIM_TIME_SCALE_SMOOTHING.md`](docs/BPSIM_TIME_SCALE_SMOOTHING.md): jitter and smoothing at low time-acceleration multipliers.
- [`BPSIM_IMPACT_CFX_ASSESSMENT.md`](docs/BPSIM_IMPACT_CFX_ASSESSMENT.md): evaluation of Impact CFX v1.5.6: it only improves visuals, with no physics or performance gain, so the conclusion is not to adopt it.

**Physics and reverse engineering**

- [`BPSIM_HAVOK_PORT.md`](docs/BPSIM_HAVOK_PORT.md): Havok plugin decompilation, check patches, and integration process.
- [`BPSIM_BSOD_ANALYSIS.md`](docs/BPSIM_BSOD_ANALYSIS.md): blue-screen investigation; confirmed and fixed a real GPU defect where `SceneRenderSystem` locked/unlocked the same 1 MB `GraphicsBuffer` 6 times per frame.

**Parts and gameplay**

- [`BPSIM_PART_FUNCTIONALITY_AUDIT.md`](docs/BPSIM_PART_FUNCTIONALITY_AUDIT.md): part functionality audit; `Bpsim.QA.PartGameplayQA.Run("all")` passes 45/45.
- [`BPSIM_OTHER_PARTS_AUDIT.md`](docs/BPSIM_OTHER_PARTS_AUDIT.md): comparison of BPSS 901-17's remaining parts and variants.
- [`BPSIM_TNT_PORT.md`](docs/BPSIM_TNT_PORT.md): TNT and its variant skins.
- [`SODA_LAUNCH_PORT.md`](docs/SODA_LAUNCH_PORT.md): soda / rocket thrust.
- [`BPSIM_MANUAL_GUN_PORT.md`](docs/BPSIM_MANUAL_GUN_PORT.md): manual turret for the yellow alien suction gun.
- [`BPSIM_FUEL_SKIN_PORT.md`](docs/BPSIM_FUEL_SKIN_PORT.md): fuel tank merged into the JetEngine skin; `FuelBox` / `FuelTube` removed.

**Levels, branding and platforms**

- [`BPSIM_LEVEL_IMPORT_FIXES.md`](docs/BPSIM_LEVEL_IMPORT_FIXES.md): three fixes: terrain collision, textures, and auto-restoring the last level.
- [`BPSIM_BRAND_SPLASH.md`](docs/BPSIM_BRAND_SPLASH.md): trade-offs of switching the opening brand page to the native Unity Splash.
- [`BPSIM_ANDROID_BUILD_FIX.md`](docs/BPSIM_ANDROID_BUILD_FIX.md): Android not launching and builds being too slow.
- [`BPSIM_ANDROID_TOUCH_FIX.md`](docs/BPSIM_ANDROID_TOUCH_FIX.md): Android touch adaptation.
- [`BPSIM_ANDROID_PART_TEXTURE_FIX.md`](docs/BPSIM_ANDROID_PART_TEXTURE_FIX.md): missing part textures on Android.
- [`BPSIM_BUILD_CRASH_FIX.md`](docs/BPSIM_BUILD_CRASH_FIX.md): build crash caused by `m_DefaultShaderChunkSizeInMB: 0`.
- [`BPSIM_SHADER_FIXES.md`](docs/BPSIM_SHADER_FIXES.md): three root causes of shader errors in player builds.
- [`BPSIM_CONSOLE_WARNINGS_FIX.md`](docs/BPSIM_CONSOLE_WARNINGS_FIX.md): cleanup of yellow/red console warnings.
- [`BPSIM_UPX_PACK.md`](docs/BPSIM_UPX_PACK.md): UPX compression measurements and conclusions.

**Mods and other**

- [`BPSIM_MODDING.md`](docs/BPSIM_MODDING.md): **Mod system specification**: `Mod.xml` fields, `Modding.xml` configuration, `ModEntryPoint` hooks, static scan rules, GUID and save binding, migration and known limits.
- [`BEPINEX_MODDING.md`](docs/BEPINEX_MODDING.md): notes on the removal of the BepInEx channel and migration guidance (the old document is deprecated).
- [`UI_APPROACH_COMPARISON.md`](docs/UI_APPROACH_COMPARISON.md): comparison of the RPG Maker U2U Demo and BPSim UI approaches.

**Collaboration conventions**

- [`.agents/skills/premise-gate/SKILL.md`](.agents/skills/premise-gate/SKILL.md): premise-gate: when sources are untrustworthy (decompiled output, legacy binaries, undocumented SDKs), first judge whether the task can start now, and only then decide how to write and record it. Every piece of code must end up in one of four places: ledger / plan / instrument / trash.
  [`references/claims.md`](.agents/skills/premise-gate/references/claims.md) defines how to write the ledger, [`references/instruments.md`](.agents/skills/premise-gate/references/instruments.md) is the instrument self-verification checklist, [`references/lessons.md`](.agents/skills/premise-gate/references/lessons.md) is the case library, [`references/difficulty.md`](.agents/skills/premise-gate/references/difficulty.md) defines how to pick tasks, and [`scripts/append-only-check.sh`](.agents/skills/premise-gate/scripts/append-only-check.sh) enforces that the ledger only grows.
- [`bpsim_weekly.txt`](docs/bpsim_weekly.txt): technical tests and weekly reports for 2023.0.1 / 0.2 (ECS rendering, Havok, loading 100,000 iron frames in under 100 ms, Android locked at 60 fps).
- [`Brand/README.md`](Brand/README.md): design notes for the bpsimF wordmark (a little pig carved into the letter b, sea and amber).

## License

Code and documentation written by this project's author are released under **CC0 1.0 Universal**; see [`LICENSE.txt`](LICENSE.txt) (which includes an unofficial Chinese reference translation; the English original prevails). You may freely use, modify and redistribute them, including commercially, without attribution.

CC0 covers only what the author created. It **does not change** the rights status of third-party content in the repository, nor does it mean the author has the right to license it:

| Content | Location | Rights / license |
|---------|----------|------------------|
| Bad Piggies name, levels, art, audio | Level data (not in repo) | © Rovio Entertainment; this project is an unofficial fan work |
| Besiege art | UGUI part, user interface | © Spiderling Studios; this project is an unofficial fan work |
| Havok Physics | `Assets/Plugins/Havok.Physics.dll`, `x86_64/HavokNative.dll`, Android `.so` | Proprietary to Havok / Microsoft; included here for technical research only |
| Vuplex WebView | `Assets/Vuplex/` | Commercial license |
| Unity packages, DOTS, URP, TextMeshPro | `Packages/`, `Assets/Plugins/` | Unity Companion License (plus several MIT dependencies) |
| BepInEx 5.4.x | Now deprecated; `Mods/FrameShapes/Runtime/` in the separate Mods repo | LGPL-2.1 |
| UniTask, Newtonsoft.Json, IngameDebugConsole, etc. | `Assets/Plugins/` | Their own MIT / open-source licenses; see upstream repos |
| ShaderRipper, besiege, Bad Piggies Leading Edge, Bad Piggies Innovation Rebuild, Bad Piggies Starry Sea, Bad Piggies Rover Combination | Reference projects | Used only for ideas and interface comparison. |
| Bad Piggies Editor (Rust/WASM level editor) | `Mods/LevelEditor/` in the separate Mods repo | AGPL-3.0-or-later; see that repo's `THIRD-PARTY-LICENSES/` |

> [!CAUTION]
> **CC0 does not mean "the whole package is commercially usable"**: the third-party components above remain bound by their own licenses. Also, `Assets/StreamingAssets/` not being in the repo means the repo does not contain BPLE's original levels and art. To run locally, use a copy of the game you legally own, and take responsibility yourself.

## Acknowledgements

- Decompilation starting point: **BPSim 2022.2.7**; gameplay and implementation references: **Besiege**, **BPLE**, **BPIR**, **BPSS**, **BPRC**.
- Tools and dependencies: Unity DOTS, Havok, BepInEx, Vuplex, UniTask, Newtonsoft.Json, IngameDebugConsole, ShaderRipper.
- And all the code that the AI repeatedly refactored, deleted, and picked back up.

Once more: this project started from a single sentence, and all output (source code, tools, documentation) is what happened to survive of AI hallucination, with no human review backing it. Please lower your expectations before reading further.
