# Android ARM64 打包

ARM64 包与现有的 ARMv7 包并存，两者是**两个独立的 APK**，不能混在一个包里打。

## 为什么必须单独出包

| 约束 | 事实 |
| --- | --- |
| 脚本后端 | 这台编辑器（2022.2.23f1c1）的 Android **Mono 变体只有 `armeabi-v7a`**（`PlaybackEngines/AndroidPlayer/Variations/mono/Release/Libs/armeabi-v7a`），没有 arm64 目录。所以 ARM64 只能走 **IL2CPP**。 |
| Havok 托管布局 | `Havok.Physics.dll` 里 `HpBlockStreamRange` / `HpLinkedRange` / `HpCsContactJacRange` 三个顺序结构体的尺寸随指针宽度变化：ARMv7 = **12/16/32**，所有 LP64 目标（桌面 x86_64 与 Android ARM64）= **16/32/48**。同一个 `Havok.Physics.dll` 名字只能存在一份，两种布局无法共存于一个包。 |
| 原生库 | `libHavokNative.so` 按 ABI 分目录。ARM64 用 `libs/arm64-v8a/`，ARMv7 用 `libs/armeabi-v7a/`，文件名大小写必须精确为 `libHavokNative.so`。 |

## 产物与入口

| | ARMv7（原有） | ARM64（新增） |
| --- | --- | --- |
| 产物 | `Builds/Android/bpsimF_android.apk` | `Builds/Android/bpsimF_android_arm64.apk` |
| 后端 | Mono2x | IL2CPP（Release / OptimizeSpeed） |
| 菜单 | `Tools/BPSim/Android/Build APK` | `Tools/BPSim/Android/Build APK (ARM64)` |
| 批处理入口 | `Bpsim.EditorTools.AndroidBuild.Build` | `Bpsim.EditorTools.AndroidBuild.BuildArm64` |
| 托管 Havok | `Tools/HavokAndroid/Armv7/Havok.Physics.dll`（12/16/32） | `Tools/HavokAndroid64/Havok.Physics.dll`（16/32/48） |
| 原生 Havok | `Assets/Plugins/Android/libs/armeabi-v7a/libHavokNative.so` | `Assets/Plugins/Android/libs/arm64-v8a/libHavokNative.so` |

ARM64 原生产物来源：`BPUltra.apk` 的 `lib/arm64-v8a/libHavokNative.so`（10,173,048 字节，
SHA-256 `CCF8144E…70422E0`）。已确认：

- `e_machine = 183`（EM_AARCH64），ELF64；
- 原生版本串与 ARMv7 那份完全一致：`revision '1d0062e9643b46014b47eb6b5cb6f20e7a635d3b'`；
- 授权门禁已解开 —— `HP_CheckCompatibility` 正常实现，`UnityPluginLoad` 里
  `mov w0,#1` 后把 `s_Unlocked`（va `0x5CACC0`）写 1，与 Windows / ARMv7 补丁等价。

## 命令

```bat
:: 菜单
::   Tools/BPSim/Android/Build APK (ARM64)

:: 批处理（需要独占工程，编辑器不能开着同一个工程）
Tools\unity-batch.bat -executeMethod Bpsim.EditorTools.AndroidBuild.BuildArm64

:: 安装
adb install -r Builds\Android\bpsimF_android_arm64.apk
```

打包脚本会自动做三件事，任何一步不满足都直接抛 `BuildFailedException` 而不产出错误 ABI 的包：

1. `PlayerSettings.Android.targetArchitectures = ARM64`，脚本后端切 **IL2CPP**，
   托管剥离 `Low`、IL2CPP `Release` + `OptimizeSpeed`；
2. 把 `Tools/HavokAndroid64/Havok.Physics.dll` 复制到 `Assets/Plugins/Android/Havok.Physics.dll`
   （若哈希已是 ARM64 版则不动），再校验落盘哈希；
3. 构建后由 `AndroidHavokBuild.OnPostprocessBuild` 打开 APK，确认
   `lib/arm64-v8a/libunity.so` 存在时 `lib/arm64-v8a/libHavokNative.so` 也必须存在。

切回 ARMv7 打包（`Build` / `Build APK`）会自动把托管 DLL 换回 12/16/32 版本，两边来回切不会串布局。

## 重新生成托管 DLL

```powershell
# ARM64（16/32/48）：从 LP64 源复制并断言布局
Tools\BuildHavokManagedArm64.ps1 -UnityEditorDirectory 'D:\folder\2022.2.23f1\Editor'

# ARMv7（12/16/32）：由桌面 DLL 改写 ClassSize
Tools\PatchHavokManagedAndroid.ps1 -UnityEditorDirectory 'D:\folder\2022.2.23f1\Editor'
```

两个脚本都会校验输入哈希；Havok 原始 DLL 一换（哈希变）就停下，要求重新核对布局。

## ARM64 包的能力差异

| 能力 | ARMv7 (Mono) | ARM64 (IL2CPP) | 说明 |
| --- | --- | --- | --- |
| Havok 物理 | 可用 | 可用 | 托管布局 + 原生库都已按 ABI 对齐 |
| Anvil / box3d 物理 | 不可用 | 不可用 | 工程里 box3d 只有 Windows `x86_64/box3d.dll`，Android 包本来就不带。`AnvilWorld.IsAvailable` 现在为 false 时 `AnvilStepSystem` 不接管，帧照常由 Havok 推进 |
| 纯内容 Mod（XML + HTML/CSS/JS） | 可用 | 可用 | 走 Vuplex，不涉及托管程序集 |
| 代码 Mod（`Assembly.LoadFrom`） | 可用 | **不可用** | IL2CPP 无运行时代码生成；`ModLoader.SupportsRuntimeAssemblies` 为 false 时给出明确原因，而不是深处抛 `TypeLoadException` |
| 源码 Mod（`Code/*.cs` 运行时编译） | 可用 | **不可用** | 依赖 CodeDom，IL2CPP 运行时不存在 |

`Assets/link.xml` 里已把 `Havok.Physics` / `Havok.Physics.Hybrid` 整程序集保留，
因为 `PlayerSelfTest`、`HavokBackendProbe`、`AnvilParityQA` 用
`Assembly.Load("Havok.Physics")` + `GetType("Havok.Physics.Plugin")` 按名字查原生版本串，
AOT 下不保留会被剥掉。

## 已知阻塞（实测，2026-12-03）

链路已全部就绪并实测到 IL2CPP 转换阶段，但**当前工程还打不出 ARM64 包**，卡在一个与本功能无关、
但 IL2CPP 无法绕过的问题上：

```
Error: IL2CPP error
System.ArgumentException: Unresolved method reference :
  System.Void Unity.Collections.LowLevel.Unsafe.NativeArrayUnsafeUtility::SetAtomicSafetyHandle(...)
```

实测过程：`-executeMethod Bpsim.EditorTools.AndroidBuild.BuildArm64FromAnyPlatform`
（唯一能从任意平台切到 Android 再打包的入口）→ 平台切换成功 → `arch ARM64 backend IL2CPP` →
IL2CPP 转换 66.8 s → `result=Failed`。

**根因**：`NativeArrayUnsafeUtility.SetAtomicSafetyHandle` 由 `UnityEngine.CoreModule` 提供
（编辑器版 `UnityEngine.CoreModule.dll` 里有这个方法）。工程的 URP 运行库是放在
`Assets/Plugins/Unity.RenderPipelines.Universal.Runtime.dll` 的**反编译播放器版**，
`UnityEngine.Rendering.Universal.BuddyAllocator.GetNativeArray` 与
`UnityEngine.Rendering.Universal.PinnedArray\`1::.ctor` 直接引用了这个方法。
用 Cecil 验证过：该引用在这些 DLL 里真实存在，而 IL2CPP 的元数据解析器无法把它绑定到
CoreModule 的实现上（播放器版 DLL 的引用签名与编辑器程序集的公开面不一致）。

Mono 后端不做 AOT，这个引用只是普通的 JIT 调用，所以 ARMv7 包一直是好的。

**两条可行路线**（都需要先恢复 URP 的正规来源）：

1. **换成官方 URP 包**：`Packages/manifest.json` 目前**没有**任何 `com.unity.render-pipelines.*`
   条目，URP 全靠 `Assets/Plugins` 里那几份反编译 DLL。把 URP 以包的形式加回来
   （`com.unity.render-pipelines.universal` 对应版本），删掉 `Assets/Plugins` 里
   `Unity.RenderPipelines.*` 这几个预制 DLL，让它们由包源码按目标平台编译即可。
   这是唯一能让 URP 在 IL2CPP 下正常 AOT 的正路。
2. **剔除该代码路径**：如果确定运行时不会走到 `BuddyAllocator` / `PinnedArray`（GPU 遮挡剔除、
   `UseRenderGraph` 相关路径），可以在 IL2CPP 下用 `--additionalIl2CppArgs` 或对这两个类型做
   裁剪；但这属于对反编译程序的局部打补丁，稳定性不如路线 1。

在解决之前，`BuildArm64` / `BuildArm64FromAnyPlatform` 会在 IL2CPP 转换阶段失败，
**不会产出错误的包**（构建结果 Failed，不会留下可用 APK）。

## 自检

装好 ARM64 包后跑同一套 `PlayerSelfTest`（见 `docs/plans/android-havok-simulation.md`）：

```powershell
$serial = 'emulator-5556'; $package = 'com.bprc.bpsimF'
adb -s $serial shell am force-stop $package
adb -s $serial shell am start -W -n "$package/com.unity3d.player.UnityPlayerActivity" --es unity "-bpsimSelfTest"
```

通过条件与 ARMv7 一致：第二步 `simSingleton=HavokPhysics step=HavokPhysics`、
`maxDrop > 1 m`、停止后 `IsSimulating=False`、零错误、无致命信号。
`boot: havokNative=…` 那行应打印原生 revision 串 —— 打印 `EXCEPTION` 或授权文案说明
原生库没被加载或没解锁。
