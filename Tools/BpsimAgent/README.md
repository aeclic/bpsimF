# BPSim Release Agent Bridge (MCP + CLI)

面向 **BPSim 发行版（PC Windows/Linux/macOS + Android APK）** 与 **Unity Play Mode** 的 AI Agent 控制插件，融合了：

- **BuildArena-2.0**：部件目录查询、批量/精准载具建造、物理模拟闭环、定时控制动作与遥测时间线采样（`run_simulation_probe`）、操作历史回放（`replay`）、视觉截图（`capture_screenshot`）。
- **bpir-master 指令系统**：统一设置指令中心（`list_settings` / `get_setting` / `set_setting`）、矩形/间隔铺设、替换/复制/整车平移旋转、中英文文本命令脚本执行（`run_command` / `POST /api/cmd`）。
- **DebugConsole 深度集成**：独立轻量级日志/报错环形缓冲（即使不开启可视化 DebugConsole UI 也能零 UI 开销捕获全部 Log/Warning/Error/Exception 堆栈），并可直接开关控制台 UI、列举/执行 `[ConsoleMethod]` 命令、扫描/启停/重载 Mod。

---

## 1. 在发行版中安装并启用 BpsimAgent 外置 Mod

本工具配套的外置 Mod 位于 `Mods/BpsimAgent/`（可通过 Unity 菜单 `Tools → BPSim → Mods → Build BpsimAgent Mod Package (.zip)` 独立构建 `Builds/Mods/BpsimAgent-1.0.0.zip`，无需重新打包游戏本体即可独立更新）。

### 安装步骤（PC & Android 通用）
1. 将 `BpsimAgent/`（包含 `Mod.xml` 与 `BpsimAgent_v100.dll`）放入发行版的 `Mods/` 目录，或直接在游戏内 `设置 → Mod → 打开 Mod 管理器` 导入 ZIP 包。
2. 在 **Mod 管理器** 中启用 **AI Agent 桥接 (MCP/CLI)**（默认 `autoStart=true`，启用即监听 `http://127.0.0.1:27182`；禁用 Mod 即完全停止、零开销）。
3. 在本 Mod 的 **设置面板** 中可随时调整：
   - `监听端口`（默认 `27182`）
   - `允许局域网接入 (需令牌)`（跨设备无线调用时开启，强制 Bearer Token）
   - `访问令牌`（留空自动生成），并可通过快捷按钮 **`复制 Agent 连接信息`** 一键复制 URL 与令牌。

### 其他启停/覆盖方式
- **游戏内 DebugConsole 命令**：`agent.start` / `agent.status` / `agent.token` / `agent.stop` / `bp "<指令>"`。
- **PC 命令行覆盖**：`bpsimF.exe --agent-bridge --agent-port 27182 [--agent-lan --agent-token xxx]`
- **环境变量覆盖**：`BPSIM_AGENT_BRIDGE=1`、`BPSIM_AGENT_PORT=27182`、`BPSIM_AGENT_LAN=1`、`BPSIM_AGENT_TOKEN=...`
- **Android Intent Extra（ADB 自动化启动）**：
  ```bash
  adb shell am start -n <package>/com.unity3d.player.UnityPlayerActivity \
    --ez bpsim_agent_bridge true --ei bpsim_agent_port 27182
  ```

---

## 2. 四种 Agent 接入拓扑（PC & Android 全支持）

### A. PC Agent → PC 发行版
- **直连 Streamable HTTP MCP**（推荐，无需额外进程）：
  ```toml
  # Codex (.codex/config.toml)
  [mcp_servers.bpsim]
  url = "http://127.0.0.1:27182/mcp"
  ```
  ```json
  // Claude Code / Cursor / Antigravity mcp.json
  {
    "mcpServers": {
      "bpsim": {
        "url": "http://127.0.0.1:27182/mcp"
      }
    }
  }
  ```
- **Stdio MCP 代理**（适用于仅支持 stdio 的 MCP 客户端）：
  ```json
  {
    "mcpServers": {
      "bpsim": {
        "command": "python3",
        "args": ["Tools/BpsimAgent/bpsim_agent.py", "mcp"]
      }
    }
  }
  ```
- **CLI 调用**：
  ```powershell
  Tools\BpsimAgent\bpsim-agent.bat status
  Tools\BpsimAgent\bpsim-agent.bat errors
  ```

### B. Android 端本机 Agent（Termux / 安卓 Agent App）→ Android 发行版
在手机或模拟器开启游戏的 `启用 AI Agent 桥接` 后，本机 `127.0.0.1:27182` 即可直接访问（回环默认免令牌，避免 Android Scoped Storage 读取文件受限）：
- **MCP Streamable HTTP 客户端**：直接配置 `http://127.0.0.1:27182/mcp`
- **Termux CLI（纯 Python 标准库，无需 pip 安装）**：
  ```bash
  chmod +x bpsim-agent.sh
  ./bpsim-agent.sh status
  ./bpsim-agent.sh errors
  ./bpsim-agent.sh cmd "scene.new Test true; part.fill -1 1 3 1 WoodenFrame; part.place 0 1 Pig; sim.start"
  ```
- **纯 curl（无 Python 环境也可调用）**：
  ```bash
  curl -s http://127.0.0.1:27182/api/errors
  curl -s http://127.0.0.1:27182/api/cmd -d '{"command":"mod.list"}'
  curl -s http://127.0.0.1:27182/api/call -d '{"tool":"place_part","arguments":{"x":0,"y":1,"partType":"WoodenFrame"}}'
  ```

### C. PC Agent → Android 发行版（USB ADB 推荐，最安全）
```powershell
# 1. 一键端口转发（无需开启局域网）
Tools\BpsimAgent\bpsim-agent.bat adb-forward --port 27182

# 2. 之后 PC 上所有 MCP / CLI 命令直接连接 http://127.0.0.1:27182 即可操控手机里的游戏！
Tools\BpsimAgent\bpsim-agent.bat status
Tools\BpsimAgent\bpsim-agent.bat errors
```

### D. 跨设备局域网（Android Agent ↔ PC 发行版 / PC Agent ↔ 手机 Wi-Fi）
1. 在游戏内开启 `启用 AI Agent 桥接` 与 `Agent 允许局域网接入 (需令牌)`，点击 `复制 Agent 连接信息` 获取 IP 与 Bearer Token。
2. 客户端传入 `--url http://<设备IP>:27182 --token <令牌>`（或 HTTP 头 `Authorization: Bearer <令牌>`）。

---

## 3. 典型场景示例

### 场景 1：AI 调试与开发 Mod
```bash
# 查看运行时路径与所有已加载 Mod / 静态扫描报错
bpsim-agent paths
bpsim-agent mods
bpsim-agent mod-info my.mod.id

# 查看控制台 Error / Exception 与完整堆栈
bpsim-agent errors --limit 30

# 清空日志并重载源码 Mod / 内容包，再次检查报错
bpsim-agent clear-logs
bpsim-agent mod-reload my.mod.id
bpsim-agent errors

# 检查场景节点与 ECS World
bpsim-agent hierarchy --search Mod
```

### 场景 2：AI 建造载具 + 物理闭环测试（BuildArena-2.0 工作流）
```bash
# 1. 查询部件目录与物理参数
bpsim-agent catalog --search Wheel

# 2. 一键回放操作历史（新建场景 -> 批量建造小车 -> 镜头居中 -> 2.5秒驱动轮闭环遥测）
bpsim-agent replay Tools/BpsimAgent/examples/starter_car_history.json

# 3. 截取视觉画面供多模态模型审视
bpsim-agent screenshot --out car.png

# 4. 导出载具蓝图
bpsim-agent export --format Json --out my_car.json
```

### 场景 3：bpir-master 风格文本指令批处理
```bash
bpsim-agent cmd "
  set GravityY -9.81;
  set InfiniteConnectionStrength true;
  scene.new RocketTest true;
  part.fill -1 1 3 1 MetalFrame;
  part.place 0 1 Pig;
  part.place -2 1 RedRocket 0 0;
  cam.frame
"
```

---

## 4. 内置 MCP 工具一览

| 分类 | 工具 |
| --- | --- |
| **状态与控制台** | `get_game_status`, `get_console_logs`, `get_console_errors`, `clear_console_logs`, `console_ui`, `list_console_commands`, `run_console_command`, `run_command` |
| **部件目录** | `list_part_catalog`, `get_part_info` |
| **场景与建造** | `list_scenes`, `new_scene`, `select_scene`, `get_scene_summary`, `list_scene_parts`, `place_part`, `place_parts_batch`, `place_parts_rect`, `place_parts_interval`, `remove_part`, `remove_parts_rect`, `clear_scene`, `move_part`, `move_contraption`, `rotate_part`, `rotate_contraption`, `set_part_free_transform`, `transform_contraption_free`, `replace_parts`, `copy_parts`, `manage_layers`, `configure_part`, `export_contraption`, `import_contraption` |
| **模拟、控制与遥测** | `start_simulation`, `stop_simulation`, `set_simulation_speed`, `list_control_buttons`, `trigger_parts`, `set_part_slider`, `get_simulation_telemetry`, `run_simulation_probe` |
| **设置指令中心** | `list_settings`, `get_setting`, `set_setting`, `reset_settings`, `save_settings` |
| **Mod 调试与关卡** | `list_mods`, `get_mod_details`, `rescan_mods`, `set_mod_enabled`, `reload_mod`, `get_runtime_paths`, `inspect_hierarchy`, `list_levels`, `load_level`, `unload_level` |
| **相机与视觉** | `get_camera`, `set_camera`, `frame_contraption`, `capture_screenshot` |

内置 MCP Resources：`bpsim://status`、`bpsim://console/errors`、`bpsim://scene/summary`、`bpsim://parts/catalog`、`bpsim://mods/list`、`bpsim://settings/all`。
