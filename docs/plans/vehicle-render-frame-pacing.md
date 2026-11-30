gate: passed | mode=改造后做 | oracle=复用原版存档的 SpinPerfProbe 与 Unity CPU Profiler | criteria=比较相同车辆的独立运行、物理步、帧时和 GC，并跑建造与模拟输入回归 | round=1 | status=done | date=2026-11-29

# 载具渲染与帧时间

- 复用 BRG 的 CPU 暂存区，继续使用原有的页与材质排序。依据 F_BRG_STAGING_20261129。
- 模拟界面的触发检测只在按下边缘检查 UI，统计文字只在显示数据变动时更新。依据 F_SIM_UI_WORK_20261129。
- 先用 Windows Unity、`savefile/履带测试` 和 `savefile/不败荣光` 做无输入重放。对照慢帧与物理步、GC 的时间尺度，并记录设备与输入边界。
- 用户确认存档为 `savefile/履带测试`。启用实车的两个驱动轮并在平坦地面采集 32 秒。根据 F_TRACK_DEFER_CONTACTS_20261129，在需要普通轮胎接触时收集碰撞事件。
- 隔离切换 `PhysicsStep.MultiThreaded` 后复测物理长尾。根据 F_TRACK_HAVOK_WAIT_20261129，仅为至多 32 个部件的 Havok 履带载具使用已测的串行路径。

## Windows Editor 实车结果

用 Coplay `execute_code` 运行 `_codex_work/qa/track-frame-replay.cs` 可在本机以原存档重放。输入 SHA-256 为 `5BA5F6E8D31A90C22DE5D43F8FF6BAE9F0EAF3DF236D72DA423BC8B3AEF42868`。每轮重新载入，在平坦地面启用两个驱动轮并采样 32 秒，统计跳过采样边界的前两帧。渲染后端为 D3D11。

| 配置 | 独立运行 | 整帧 p95 | 整帧最大值 | 物理系统组最大值 | 最低半秒平均 FPS |
| --- | ---: | ---: | ---: | ---: | ---: |
| 并行，延后收集前 | 2 | 17.85–17.90 ms | 25.19–33.69 ms | 20.96–30.93 ms | 57.60–58.13 |
| 并行，已延后收集 | 1 | 17.93 ms | 37.75 ms | 34.92 ms | 57.14 |
| 诊断，临时关闭并行 | 1 | 18.43 ms | 24.75 ms | 2.64 ms | 58.89 |
| 最终 | 2 | 17.67–17.87 ms | 25.22–26.80 ms | 1.78–2.69 ms | 58.89–58.97 |

日志分别为 `Logs/track-driven-candidate-{a,b}.tsv`、`Logs/track-driven-final-a.tsv`、`Logs/track-driven-single-broadphase.tsv` 和 `Logs/track-driven-shipped-{a,b}.tsv`。两轮最终平均为 60.00 FPS，稳态未记录到 GC 收集或超过 33.33 ms 的帧。统计覆盖 Windows Editor 帧时和 CPU 标记。Android 真机触屏与 GLES3 帧时待测。

`Logs/vehicle-performance-final-qa.log` 记录 101 项建造检查通过。原履带在 Unity Physics、Havok 和 Anvil 中均通过，普通轮胎、黏性轮和机炮回归通过。
