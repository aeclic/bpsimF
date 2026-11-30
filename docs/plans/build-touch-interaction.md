# 建造触控与同格拖动

gate: passed | mode=直接做 | oracle=BPLE 2022.1.9 已编译程序集与本项目部件网格 | criteria=Bpsim.QA.QuickBuildInteractionQA | round=1 | status=done | date=2026-11-28

- 拾取同格部件时优先框内件。验收点包括原格保留外框、独立落格、兼容空框落点、无效落点保留实体和网格以及菜单接管当前工具。依据：F_BUILD_DRAG_20261128。
- 部件菜单拖动显示跟手图标和可放置状态。双指接管画布时取消未完成的单指操作。
- Unity Play Mode 通过 72 项场景与 UI 检查，依据 `F_BUILD_DRAG_QA_20261128`。Android 真机手势待验证。

## 2026-11-29 同格替换与逐件删除

gate: passed | mode=直接做 | oracle=BPLE 已编译程序集、BPUltra.apk ARM64 和 bpsimf 场景网格 | criteria=Bpsim.QA.QuickBuildInteractionQA.Run() | round=2 | status=done | date=2026-11-29

- 松手时按目标格替换，拖动途中只更新预览。不能落位时恢复拖动预览。依据 `F_BUILD_REPLACE_20261129`。
- 右键点按依次删除内件和外框，拖过新格时每格删一件。依据 `F_BUILD_ERASE_20261129`。
- Unity Play Mode 通过 90 项断言，包括从部件栏拖放替换、移出画布时恢复原位，以及一次手势对应一次撤销。依据 `F_BUILD_GRID_QA_20261129`。

### BPLE 与 bpsimf 的建造输入差异

| 交互 | BPLE 2022.1.9 | bpsimf |
| --- | --- | --- |
| 点按有内件的框 | 选中另一种兼容内件时，允许在松手时替换。 | 快速建造点按会旋转或镜像已有内件。可以拖放替换，或用开启覆盖的放置笔刷。 |
| 触屏长按和连放 | 对应设置启用时，停住约 0.4 秒触发删除，持续移动可连放，在控件上停住可取消选择。 | 单指轻点松手放置。已有部件长按后原地松手打开属性。连续绘制走放置或擦除工具，双指接管画布。 |
| 拖动触发和预览 | 鼠标阈值为 1 像素，触屏依 HUD 模式为 10 或 20 像素。非 HD 触屏预览向上偏移。 | 阈值以 1080 像素高画面为基准，鼠标 8 像素、触屏 12 像素，带 0.5 倍下限。画布内预览跟随指针，菜单拖动图标用透明度标记落点是否合法。 |
| 无效落点 | 普通拖动释放时放置检查失败会丢弃已经取起的部件，主动取消走单独的归位入口。 | 无效释放恢复源位。从画布拖回部件栏会删除。BPUltra 的 `CancelDrag` 有重新挂回原格的调用。 |
| 大件选取和占位 | 拖动时可按大件的占格重定向拾取。落位会按大件范围清理冲突，并区分金猪与绳或弹簧等情况。 | 拾取按实际显示形状与自由变换命中。这里只处理目标格里的替换，落位检查仍会拒绝多格占用冲突。 |
| 关卡限制 | 建造格掩码、固定部件和部件库存参与放置判定。 | 当前快速建造入口按活动图层与占格判定。图层、框选笔刷、无网格变换和整车工具有各自的入口。 |
| 右键连续删除 | 有逐件移除逻辑。鼠标移离按下位置后，持续按住可能继续调用删除。 | 使用 BPUltra 的换格条件。同一格停留或小幅移动时保留外框。 |

BPLE 对照点为 `ConstructionUI.HandleDragging`、`ChangeCoordinatesToSelectBigPart`、`SetPartAt`、`Contraption.RemovePartAt`、`LevelManager.CanPlacePartAtGridCell` 及 `INSettingsB.json`。BPUltra 对照点为 ARM64 `PartConstructionController.Step`、`Pick`、`EraseAt`、`CancelDrag` 和 `PlaceDragged`。判据是方法调用、按键分支和格子实体数量。两次独立 APK 指令导出逐字节一致。触屏手感、原版动态反馈和真机帧输入待实测。

## 2026-11-29 网格内连续跟手

gate: passed | mode=直接做 | oracle=BPUltra ARM64 SetPreview 调用与项目内相机坐标及占格回读 | criteria=Bpsim.QA.QuickBuildInteractionQA.Run() | round=3 | status=done | date=2026-11-29

- 快速建造和单件平移预览保持按下时的抓取点，移动半格以内也更新位置。松手后按目标格放置。依据 F_BUILD_CONTINUOUS_PREVIEW_20261129。
- Windows Play Mode 回归通过 101 项。鼠标和触屏指针用例覆盖偏心拾取、同格持续移动、替换、取消和单步撤销。Android 真机触屏待验证。日志见 `Logs/vehicle-performance-final-qa.log`。
