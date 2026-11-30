gate: partial | mode=改造后做 | oracle=bpir 履带/轮子驱动规则 + Unity ECS Play Mode | criteria=PartGameplayQA.Run("trackloop") 与 PartGameplayQA.Run("wheeldrive") | round=3 | status=Unity/Havok 已修，Anvil 待修 | date=2026-11-29

- 驱动力切向取轮缘方向 `ẑ × r`，不是接触法线的 `n × ẑ`。依据 F_TRACK_DRIVE_TANGENT_20261128。
- 咬合驱动用**无滑移耦合**：按约化质量把链节切向速度拉到胎面速度 `ω×r`，而不是只分摊电机力。依据 F_TRACK_NOSLIP_20261129。
- 加载存档默认进入超平坦空白场景并选中它。依据 F_SAVE_LOAD_FLAT_GROUND_20261128。

## 第 4 轮：BPIR 对应材质与履带驱动

gate: passed | mode=改造后做 | oracle=本地 bpir-master 的材质、预制件和 HingePlate.Awake | criteria=trackloop、wheeldrive、材质清单逐项比较 | round=4 | status=done | date=2026-11-29

- 材质按 BPIR 预制件逐碰撞体核对。BPIR 的 `Part_Rope_06_SET` 和 `Part_Rope_08_SET` 对应本项目的 Rope#5 和 Rope#7。旧存档由 Rope#4 围成的履带同样使用实际碰撞体检测接触。
- `trackloop` 使用同一个闭环存档验证三个后端的带速、轮速与链环完整性。`wheeldrive` 防止单链节和普通轮的牵引回归。
- 胎面独立于刚性连接的轮子刚体旋转。轮胎与同层链节之间用触点切向速度求冲量，两边施加等大反向的线冲量。铰链板的材质组合使用通用 ECS 转换，轮胎的低摩擦组合可以生效。
- 隔离工程的报告位于 `Logs/bpir-track-qa/Logs`。原存档的 Havok 两次行驶 5.83–5.89 m，两个轮子的触点平均滑移分别为 0.08 m/s 和 0.05 m/s。将测试副本中 16 块 Rope#4 交替换成 Rope#5 和 Rope#7 后，三个后端同样通过。判据覆盖最后一秒内逐轮的触点滑移、链节数量、最大半径与横向位移。
- `python Logs/bpir-track-qa/material_probe.py` 比较 BPIR 同名预制件中的 321 个可配对碰撞体，五项材质参数均一致。隔离工程 `BpirTrackProbe.Run` 还检查 10 份材质在 Unity 中的共享材质引用及 ECS 动摩擦和弹性系数。
- 用四份 BPIR 格式存档运行 `Bpsim.EditorTools.BpirImportQaEditor.RunBatch`，137 项通过，包含铰链板的碰撞体、连接和生成行为检查。

## 第 5 轮：胎面静摩擦与滚动同步

gate: passed | mode=改造后做 | oracle=原闭环存档与混装履带闭环 | criteria=trackloop 的峰值触点滑移和滚动位移、wheeldrive | round=5 | status=done | date=2026-11-29

- 联立求解同一胎面上的静摩擦冲量。胎面速度取轮子名义半径处的速度，避免厚链节伸入碰撞外形时获得不同的带速。每个物理步根据接触侧同一链节上的标记点结算轮子的滚动量，画面与链节使用同一插值时钟。
- 两种闭环在三个后端均通过。原存档 Havok 的峰值触点滑移由 0.3153 m/s 降至日志精度内的 0.0000 m/s，贴合点的步间峰值滚动误差由约 52 mm 降至日志精度内的 0.00 mm。`wheeldrive` 和 `stickywheel` 通过。报告位于 `Logs/bpir-track-static-qa`。

## 打滑：Unity Physics 与 Havok 已解决

`trackloop`（超平坦地面 + 真实重力 + 真实存档）稳态滑移率：

| 后端 | 带速 | 轮面 ω·R | 平均滑移 | 滑移率 | 结果 |
|---|---|---|---|---|---|
| UnityPhysics | 12.07 m/s | 12.00 m/s | 0.07 m/s | 0.6% | PASS |
| HavokPhysics | 11.44 m/s | 12.00 m/s | 0.56 m/s | 4.7% | PASS |
| AnvilPhysics | 3.65 m/s | 12.00 m/s | 8.35 m/s | 70% | FAIL |

修复前是 22 / 4.7 m/s（滑移率 ~79%），三种后端全部打滑。

## AnvilPhysics 仍未解决

Anvil 的轮面速度能到 12.00 m/s（说明电机在转、我的角速度钳制生效），但链节只被带到 3.65 m/s。已定位到时序原因：`AnvilStepSystem` 是 `[UpdateInGroup(typeof(PhysicsSystemGroup))][UpdateAfter(typeof(PhysicsSimulationGroup))][UpdateBefore(typeof(ExportPhysicsWorld))]`（`Packages/com.unity.physics/Unity.Physics/Anvil/AnvilStepSystem.cs:25-27`），而 `WheelSystem` 在 `PartSimulationSystemGroup` 里写 `PhysicsVelocity`。Anvil 在自己的步进里重新求解时把我写进去的速度覆盖掉了。

**不是参数问题**，调 `TrackGripCoupling` 或加步长归一化都试过并回滚（后者让 Unity/Havok 一起退步到 4.95/5.31 m/s）。要修得把耦合挪进 Anvil 的步进里，或者改走 Anvil 的约束接口。这是后端集成层面的改动，需要单独一轮。

## 三个判据口径的坑（测量错，不是物理错）

- `Wheel.SpinSpeed` 不能当胎面速度：它在接触分支里被写成链节的**相对**滑移速度。
- 轮子**质心**线速度也不是胎面速度：纯滚动时接触点相对地面瞬时静止。
- 闭环履带不能按「所有链节同向」判定：上下两半本来就反向，要用环角速度。

## 工具链教训

`collect compile_status` 会返回 0 错误，但真实错误只出现在 `%LOCALAPPDATA%\Unity\Editor\Editor.log`。这一轮因此浪费了多次「编译干净」的假信号（实际有 `NativeArray.Count` 编译错误）。**判断编译结果要看 Editor.log 里的 `error CS`，并核对 `Library/ScriptAssemblies/Assembly-CSharp.dll` 的 LastWriteTime 是否晚于源文件。**另外每次重编译后域重载会让 `PartManager.IsReady` 变 false，必须重进一次 Play Mode。
