#!/usr/bin/env python3
"""
BPSim Release Agent CLI & Stdio MCP Proxy (PC + Android Termux compatible).
Zero external dependencies (Python 3.8+ stdlib only).

Connects to the in-game BPSim AgentBridge HTTP/MCP server (default http://127.0.0.1:27182).
Supports:
  - Direct MCP stdio proxy (`bpsim_agent.py mcp`) for stdio-only MCP hosts
  - BuildArena-2.0 style CLI for vehicle building, simulation control, telemetry probes, and history replay
  - bpir-master style text commands (`cmd`) and settings control
  - DebugConsole error/log inspection and Mod debugging (PC & Android)
  - Android ADB USB bridge helper (`adb-forward`)
"""

import argparse
import base64
import glob
import json
import os
import subprocess
import sys
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path
from typing import Any, Dict, List, Optional, Tuple

DEFAULT_PORT = 27182


def discover_bridge_file() -> Optional[Dict[str, Any]]:
    """Search common persistentDataPath locations for agent-bridge.json."""
    candidates: List[Path] = []
    env_path = os.environ.get("BPSIM_AGENT_DISCOVERY")
    if env_path:
        candidates.append(Path(env_path))

    if os.name == "nt":
        userprofile = os.environ.get("USERPROFILE")
        if userprofile:
            locallow = Path(userprofile) / "AppData" / "LocalLow"
            if locallow.is_dir():
                for match in glob.glob(str(locallow / "*" / "*" / "agent-bridge.json")):
                    candidates.append(Path(match))
    else:
        home = Path.home()
        for pattern in [
            str(home / ".config" / "unity3d" / "*" / "*" / "agent-bridge.json"),
            str(home / "Library" / "Application Support" / "*" / "*" / "agent-bridge.json"),
            "/sdcard/Android/data/*/files/agent-bridge.json",
        ]:
            for match in glob.glob(pattern):
                candidates.append(Path(match))

    existing = [p for p in candidates if p.is_file()]
    if not existing:
        return None
    existing.sort(key=lambda p: p.stat().st_mtime, reverse=True)
    try:
        return json.loads(existing[0].read_text(encoding="utf-8"))
    except Exception:
        return None


class BridgeClient:
    def __init__(self, base_url: str, token: Optional[str] = None, timeout: float = 120.0):
        self.base_url = base_url.rstrip("/")
        self.token = token or ""
        self.timeout = timeout
        self.session_id: Optional[str] = None

    def _headers(self, extra: Optional[Dict[str, str]] = None) -> Dict[str, str]:
        h = {
            "Accept": "application/json",
            "User-Agent": "bpsim-agent-cli/1.0",
        }
        if self.token:
            h["Authorization"] = f"Bearer {self.token}"
        if self.session_id:
            h["Mcp-Session-Id"] = self.session_id
        if extra:
            h.update(extra)
        return h

    def request_json(
        self,
        method: str,
        path: str,
        payload: Any = None,
    ) -> Tuple[int, Any, Dict[str, str]]:
        url = self.base_url + path
        data = None
        headers = self._headers()
        if payload is not None:
            data = json.dumps(payload, ensure_ascii=False).encode("utf-8")
            headers["Content-Type"] = "application/json; charset=utf-8"

        req = urllib.request.Request(url, data=data, headers=headers, method=method)
        try:
            with urllib.request.urlopen(req, timeout=self.timeout) as resp:
                raw = resp.read().decode("utf-8", "replace")
                resp_headers = {k.lower(): v for k, v in resp.headers.items()}
                if "mcp-session-id" in resp_headers:
                    self.session_id = resp_headers["mcp-session-id"]
                parsed = json.loads(raw) if raw.strip() else None
                return resp.status, parsed, resp_headers
        except urllib.error.HTTPError as e:
            raw = e.read().decode("utf-8", "replace")
            try:
                parsed = json.loads(raw) if raw.strip() else {"error": str(e)}
            except Exception:
                parsed = {"error": raw or str(e)}
            return e.code, parsed, {}
        except urllib.error.URLError as e:
            raise ConnectionError(
                f"Cannot reach BPSim AgentBridge at {self.base_url}: {e.reason}. "
                f"Make sure the game is running with AgentBridge enabled (Settings -> 调试 -> 启用 AI Agent 桥接, "
                f"or --agent-bridge, or DebugConsole 'agent.start')."
            ) from e

    def health(self) -> Any:
        _, data, _ = self.request_json("GET", "/health")
        return data

    def list_tools(self) -> Any:
        _, data, _ = self.request_json("GET", "/api/tools")
        return data

    def call_tool(self, tool: str, arguments: Optional[Dict[str, Any]] = None) -> Any:
        status, data, _ = self.request_json(
            "POST",
            "/api/call",
            {"tool": tool, "arguments": arguments or {}},
        )
        if status >= 400:
            raise RuntimeError(f"HTTP {status}: {json.dumps(data, ensure_ascii=False)}")
        if isinstance(data, dict) and not data.get("ok", True):
            raise RuntimeError(data.get("error", "Tool call failed"))
        return data.get("result") if isinstance(data, dict) and "result" in data else data

    def run_cmd(self, command: str) -> Any:
        status, data, _ = self.request_json("POST", "/api/cmd", {"command": command})
        if status >= 400:
            raise RuntimeError(f"HTTP {status}: {json.dumps(data, ensure_ascii=False)}")
        return data

    def forward_mcp(self, rpc_obj: Any) -> Any:
        status, data, _ = self.request_json("POST", "/mcp", rpc_obj)
        if status == 202 or data is None:
            return None
        return data


def resolve_client(args: argparse.Namespace) -> BridgeClient:
    discovered = discover_bridge_file()
    url = args.url or os.environ.get("BPSIM_AGENT_URL")
    token = args.token if args.token is not None else os.environ.get("BPSIM_AGENT_TOKEN")

    if not url:
        host = args.host or os.environ.get("BPSIM_AGENT_HOST")
        port = args.port or (int(os.environ["BPSIM_AGENT_PORT"]) if os.environ.get("BPSIM_AGENT_PORT") else None)
        if host or port:
            url = f"http://{host or '127.0.0.1'}:{port or DEFAULT_PORT}"
        elif discovered and discovered.get("port"):
            url = f"http://127.0.0.1:{discovered['port']}"
        else:
            url = f"http://127.0.0.1:{DEFAULT_PORT}"

    if not token and discovered and discovered.get("token"):
        token = discovered["token"]

    return BridgeClient(url, token=token, timeout=args.timeout)


def print_json(obj: Any, compact: bool = False) -> None:
    if compact:
        print(json.dumps(obj, ensure_ascii=False, separators=(",", ":")))
    else:
        print(json.dumps(obj, ensure_ascii=False, indent=2))


def run_stdio_mcp_proxy(client: BridgeClient) -> int:
    """Line-delimited JSON-RPC 2.0 stdio proxy forwarding to the game's /mcp HTTP endpoint."""
    for raw_line in sys.stdin:
        line = raw_line.strip()
        if not line:
            continue
        try:
            rpc = json.loads(line)
        except Exception as e:
            err = {"jsonrpc": "2.0", "id": None, "error": {"code": -32700, "message": f"Parse error: {e}"}}
            sys.stdout.write(json.dumps(err, ensure_ascii=False) + "\n")
            sys.stdout.flush()
            continue

        req_id = rpc.get("id") if isinstance(rpc, dict) else None
        is_notification = isinstance(rpc, dict) and ("id" not in rpc or rpc["id"] is None)
        try:
            reply = client.forward_mcp(rpc)
        except Exception as e:
            if is_notification:
                continue
            reply = {
                "jsonrpc": "2.0",
                "id": req_id,
                "error": {"code": -32000, "message": str(e)},
            }

        if reply is not None:
            sys.stdout.write(json.dumps(reply, ensure_ascii=False) + "\n")
            sys.stdout.flush()
    return 0


def cmd_adb_forward(args: argparse.Namespace) -> int:
    port = args.port or DEFAULT_PORT
    adb_cmd = ["adb"]
    if args.serial:
        adb_cmd += ["-s", args.serial]

    fwd = adb_cmd + ["forward", f"tcp:{port}", f"tcp:{port}"]
    res = subprocess.run(fwd, capture_output=True, text=True)
    if res.returncode != 0:
        print(json.dumps({"ok": False, "command": fwd, "stderr": res.stderr.strip()}, ensure_ascii=False, indent=2))
        return res.returncode

    launch_out = None
    if args.launch:
        launch_cmd = adb_cmd + [
            "shell", "am", "start",
            "-n", args.launch,
            "--ez", "bpsim_agent_bridge", "true",
            "--ei", "bpsim_agent_port", str(port),
        ]
        lres = subprocess.run(launch_cmd, capture_output=True, text=True)
        launch_out = {"returncode": lres.returncode, "stdout": lres.stdout.strip(), "stderr": lres.stderr.strip()}

    print_json({
        "ok": True,
        "forwarded": f"tcp:{port} -> tcp:{port}",
        "mcpUrl": f"http://127.0.0.1:{port}/mcp",
        "apiUrl": f"http://127.0.0.1:{port}/api/call",
        "launch": launch_out,
    })
    return 0


def cmd_replay(client: BridgeClient, args: argparse.Namespace) -> int:
    """BuildArena-2.0 style deterministic replay of a JSON list of tool operations."""
    path = Path(args.file)
    data = json.loads(path.read_text(encoding="utf-8"))
    ops = data.get("operations", data) if isinstance(data, dict) else data
    if not isinstance(ops, list):
        raise ValueError("History file must be a JSON array or an object with an 'operations' array.")

    results = []
    for idx, op in enumerate(ops):
        tool = op.get("tool") or op.get("name")
        op_args = op.get("arguments") or op.get("args") or {}
        if not tool:
            raise ValueError(f"Operation #{idx} missing 'tool'/'name'.")
        res = client.call_tool(tool, op_args)
        results.append({"index": idx, "tool": tool, "result": res})
        if args.stop_on_error and isinstance(res, dict) and res.get("failed", 0) > 0:
            break

    print_json({"ok": True, "replayed": len(results), "results": results}, compact=args.compact)
    return 0


def build_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(
        prog="bpsim-agent",
        description="BPSim Release Agent CLI & Stdio MCP Proxy (PC & Android)",
    )
    p.add_argument("--url", help="Base URL of AgentBridge (e.g. http://127.0.0.1:27182)")
    p.add_argument("--host", help="Host IP (default 127.0.0.1)")
    p.add_argument("--port", type=int, help=f"Port (default {DEFAULT_PORT})")
    p.add_argument("--token", help="Bearer auth token (required for LAN connections)")
    p.add_argument("--timeout", type=float, default=120.0, help="HTTP timeout in seconds")
    p.add_argument("--compact", action="store_true", help="Compact single-line JSON output")

    sub = p.add_subparsers(dest="subcommand", required=True)

    # MCP proxy & generic
    sub.add_parser("mcp", help="Run as a stdio MCP server proxying to the game's /mcp endpoint")
    sub.add_parser("health", help="Check bridge liveness (/health)")
    sub.add_parser("status", help="Get game, scene, simulation, mod, and console status")
    sub.add_parser("tools", help="List all available MCP tools")

    sp = sub.add_parser("call", help="Call any MCP tool directly with JSON arguments")
    sp.add_argument("tool", help="Tool name")
    sp.add_argument("args_json", nargs="?", default="{}", help="JSON object string or @file.json")

    sp = sub.add_parser("cmd", help="Run bpir-style text command(s) (semicolon/newline separated)")
    sp.add_argument("command", nargs="+", help="Command text")

    # Console / Debug
    sp = sub.add_parser("errors", help="Read runtime console Error/Exception/Assert entries")
    sp.add_argument("--limit", type=int, default=50)
    sp.add_argument("--search", default=None)
    sp.add_argument("--since-seq", type=int, default=0)
    sp.add_argument("--no-stack", action="store_true")

    sp = sub.add_parser("logs", help="Read runtime console logs")
    sp.add_argument("--types", default="all", help="all,log,warning,error,exception")
    sp.add_argument("--limit", type=int, default=100)
    sp.add_argument("--search", default=None)
    sp.add_argument("--since-seq", type=int, default=0)
    sp.add_argument("--stack", action="store_true")

    sub.add_parser("clear-logs", help="Clear console log buffer and DebugConsole")

    sp = sub.add_parser("console", help="Control DebugConsole UI (status|enable|disable|show|hide)")
    sp.add_argument("action", nargs="?", default="status")

    # Catalog & Scene
    sp = sub.add_parser("catalog", help="List available parts")
    sp.add_argument("--search", default=None)
    sp.add_argument("--variants", action="store_true")

    sp = sub.add_parser("part-info", help="Inspect one part type and variant")
    sp.add_argument("part_type")
    sp.add_argument("--index", type=int, default=0)

    sub.add_parser("scenes", help="List open scenes")
    sp = sub.add_parser("scene-new", help="Create a new empty contraption scene")
    sp.add_argument("name", nargs="?", default="AgentBuild")
    sp.add_argument("--no-flat-ground", action="store_true")
    sub.add_parser("scene-summary", help="Summarize active scene")

    sp = sub.add_parser("parts", help="List parts in active scene")
    sp.add_argument("--type", dest="part_type", default=None)
    sp.add_argument("--layer", type=int, default=0)
    sp.add_argument("--limit", type=int, default=500)

    # Building
    sp = sub.add_parser("place", help="Place a single part")
    sp.add_argument("x", type=int)
    sp.add_argument("y", type=int)
    sp.add_argument("part_type")
    sp.add_argument("--index", type=int, default=0)
    sp.add_argument("--rotation", type=int, default=0)
    sp.add_argument("--flipped", action="store_true")
    sp.add_argument("--layer", type=int, default=0)
    sp.add_argument("--auto-align", action="store_true")

    sp = sub.add_parser("place-batch", help="Place parts from a JSON file ({parts:[...]} or [...])")
    sp.add_argument("file", help="Path to JSON file")
    sp.add_argument("--clear", action="store_true", help="Clear scene first")

    sp = sub.add_parser("place-rect", help="Fill a rectangle with a part")
    sp.add_argument("x", type=int)
    sp.add_argument("y", type=int)
    sp.add_argument("width", type=int)
    sp.add_argument("height", type=int)
    sp.add_argument("part_type")
    sp.add_argument("--index", type=int, default=0)
    sp.add_argument("--rotation", type=int, default=0)

    sp = sub.add_parser("place-interval", help="Place parts on an interval grid")
    sp.add_argument("x", type=int)
    sp.add_argument("y", type=int)
    sp.add_argument("width", type=int)
    sp.add_argument("height", type=int)
    sp.add_argument("dx", type=int)
    sp.add_argument("dy", type=int)
    sp.add_argument("part_type")
    sp.add_argument("--index", type=int, default=0)

    sp = sub.add_parser("remove", help="Remove part(s) at cell (x, y)")
    sp.add_argument("x", type=int)
    sp.add_argument("y", type=int)
    sp.add_argument("--type", dest="part_type", default="All")

    sub.add_parser("clear", help="Clear all parts from active scene")

    sp = sub.add_parser("move", help="Move entire contraption by (dx, dy)")
    sp.add_argument("dx", type=int)
    sp.add_argument("dy", type=int)

    sp = sub.add_parser("rotate", help="Rotate entire contraption by 90-degree increments")
    sp.add_argument("delta", type=int)

    sp = sub.add_parser("replace", help="Replace all parts of one type with another")
    sp.add_argument("from_type")
    sp.add_argument("to_type")
    sp.add_argument("--from-index", type=int, default=-1)
    sp.add_argument("--to-index", type=int, default=0)

    sp = sub.add_parser("export", help="Export contraption schematic")
    sp.add_argument("--format", default="Json", choices=["Json", "Xml", "Csv"])
    sp.add_argument("--out", help="Write exported text locally to this path")

    sp = sub.add_parser("import", help="Import contraption schematic from local file")
    sp.add_argument("file", help="Local schematic file (Json/Xml/Csv)")
    sp.add_argument("--name", default="Imported")
    sp.add_argument("--into-active", action="store_true")
    sp.add_argument("--no-flat-ground", action="store_true")

    # Simulation & Telemetry (BuildArena-2.0 closed loop)
    sp = sub.add_parser("sim-start", help="Start physics simulation")
    sp.add_argument("--speed", type=float, default=1.0)
    sub.add_parser("sim-stop", help="Stop physics simulation")
    sp = sub.add_parser("sim-speed", help="Set simulation speed (0..2)")
    sp.add_argument("speed", type=float)
    sub.add_parser("sim-buttons", help="List controllable buttons and parts in simulation")

    sp = sub.add_parser("sim-trigger", help="Trigger parts during simulation")
    sp.add_argument("part_type", nargs="?", default="All")
    sp.add_argument("--index", type=int, default=-1)
    sp.add_argument("--button-index", type=int, default=-1)

    sp = sub.add_parser("sim-slider", help="Set slider value on simulation parts")
    sp.add_argument("part_type")
    sp.add_argument("value", type=float)
    sp.add_argument("--channel", type=int, default=0)

    sp = sub.add_parser("telemetry", help="Read live physics telemetry")
    sp.add_argument("--parts", action="store_true", help="Include per-part telemetry")
    sp.add_argument("--type", dest="part_type", default=None)

    sp = sub.add_parser("probe", help="Run closed-loop simulation probe and record telemetry timeline")
    sp.add_argument("--duration", type=float, default=3.0)
    sp.add_argument("--interval", type=float, default=0.25)
    sp.add_argument("--speed", type=float, default=1.0)
    sp.add_argument("--keep-running", action="store_true")
    sp.add_argument("--actions", default=None, help="JSON array of timed actions or @actions.json")

    # Settings
    sp = sub.add_parser("settings", help="List game settings")
    sp.add_argument("--search", default=None)
    sp = sub.add_parser("setting-get", help="Get one setting")
    sp.add_argument("name")
    sp = sub.add_parser("setting-set", help="Set one setting")
    sp.add_argument("name")
    sp.add_argument("value")

    # Mods & Levels
    sub.add_parser("mods", help="List discovered mods")
    sp = sub.add_parser("mod-info", help="Inspect one mod")
    sp.add_argument("id")
    sub.add_parser("mod-rescan", help="Rescan mods directory")
    sp = sub.add_parser("mod-enable", help="Enable a mod")
    sp.add_argument("id")
    sp = sub.add_parser("mod-disable", help="Disable a mod")
    sp.add_argument("id")
    sp = sub.add_parser("mod-reload", help="Reload a mod")
    sp.add_argument("id")
    sub.add_parser("paths", help="Get runtime paths on device")
    sp = sub.add_parser("hierarchy", help="Inspect Unity scene hierarchy & ECS world")
    sp.add_argument("--search", default=None)
    sp.add_argument("--depth", type=int, default=2)

    sp = sub.add_parser("levels", help="List available levels")
    sp.add_argument("--search", default=None)
    sp = sub.add_parser("level-load", help="Load a level")
    sp.add_argument("scene")
    sub.add_parser("level-unload", help="Unload active level")

    # Camera & Screenshot
    sp = sub.add_parser("camera", help="Get or set camera")
    sp.add_argument("--x", type=float, default=None)
    sp.add_argument("--y", type=float, default=None)
    sp.add_argument("--size", type=float, default=None)
    sub.add_parser("frame", help="Frame camera on active contraption")

    sp = sub.add_parser("screenshot", help="Capture PNG screenshot")
    sp.add_argument("--width", type=int, default=960)
    sp.add_argument("--height", type=int, default=540)
    sp.add_argument("--out", help="Save PNG locally to this path")

    # Replay & Android ADB
    sp = sub.add_parser("replay", help="Replay a BuildArena-style JSON history of tool operations")
    sp.add_argument("file")
    sp.add_argument("--stop-on-error", action="store_true")

    sp = sub.add_parser("adb-forward", help="Forward USB port to an Android device via adb")
    sp.add_argument("--serial", default=None, help="ADB device serial")
    sp.add_argument("--launch", default=None, help="Optional Android component (pkg/.Activity) to start with bridge enabled")

    return p


def load_json_arg(raw: str) -> Any:
    if raw.startswith("@"):
        return json.loads(Path(raw[1:]).read_text(encoding="utf-8"))
    return json.loads(raw)


def main(argv: Optional[List[str]] = None) -> int:
    parser = build_parser()
    args = parser.parse_args(argv)
    cmd = args.subcommand

    if cmd == "adb-forward":
        return cmd_adb_forward(args)

    client = resolve_client(args)

    if cmd == "mcp":
        return run_stdio_mcp_proxy(client)

    try:
        if cmd == "replay":
            return cmd_replay(client, args)

        result: Any
        if cmd == "health":
            result = client.health()
        elif cmd == "status":
            result = client.call_tool("get_game_status")
        elif cmd == "tools":
            result = client.list_tools()
        elif cmd == "call":
            tool_args = load_json_arg(args.args_json)
            result = client.call_tool(args.tool, tool_args)
        elif cmd == "cmd":
            result = client.run_cmd(" ".join(args.command))
        elif cmd == "errors":
            result = client.call_tool("get_console_errors", {
                "limit": args.limit,
                "search": args.search,
                "sinceSeq": args.since_seq,
                "includeStackTrace": not args.no_stack,
            })
        elif cmd == "logs":
            result = client.call_tool("get_console_logs", {
                "types": args.types,
                "limit": args.limit,
                "search": args.search,
                "sinceSeq": args.since_seq,
                "includeStackTrace": args.stack,
            })
        elif cmd == "clear-logs":
            result = client.call_tool("clear_console_logs")
        elif cmd == "console":
            result = client.call_tool("console_ui", {"action": args.action})
        elif cmd == "catalog":
            result = client.call_tool("list_part_catalog", {"search": args.search, "includeVariants": args.variants})
        elif cmd == "part-info":
            result = client.call_tool("get_part_info", {"partType": args.part_type, "partIndex": args.index})
        elif cmd == "scenes":
            result = client.call_tool("list_scenes")
        elif cmd == "scene-new":
            result = client.call_tool("new_scene", {"name": args.name, "flatGround": not args.no_flat_ground})
        elif cmd == "scene-summary":
            result = client.call_tool("get_scene_summary")
        elif cmd == "parts":
            result = client.call_tool("list_scene_parts", {"partType": args.part_type, "layer": args.layer, "limit": args.limit})
        elif cmd == "place":
            result = client.call_tool("place_part", {
                "x": args.x, "y": args.y, "partType": args.part_type,
                "partIndex": args.index, "rotation": args.rotation,
                "flipped": args.flipped, "layer": args.layer, "autoAlign": args.auto_align,
            })
        elif cmd == "place-batch":
            loaded = json.loads(Path(args.file).read_text(encoding="utf-8"))
            parts_list = loaded.get("parts", loaded) if isinstance(loaded, dict) else loaded
            result = client.call_tool("place_parts_batch", {"clearFirst": args.clear, "parts": parts_list})
        elif cmd == "place-rect":
            result = client.call_tool("place_parts_rect", {
                "x": args.x, "y": args.y, "width": args.width, "height": args.height,
                "partType": args.part_type, "partIndex": args.index, "rotation": args.rotation,
            })
        elif cmd == "place-interval":
            result = client.call_tool("place_parts_interval", {
                "x": args.x, "y": args.y, "width": args.width, "height": args.height,
                "deltaX": args.dx, "deltaY": args.dy,
                "partType": args.part_type, "partIndex": args.index,
            })
        elif cmd == "remove":
            result = client.call_tool("remove_part", {"x": args.x, "y": args.y, "partType": args.part_type})
        elif cmd == "clear":
            result = client.call_tool("clear_scene")
        elif cmd == "move":
            result = client.call_tool("move_contraption", {"dx": args.dx, "dy": args.dy})
        elif cmd == "rotate":
            result = client.call_tool("rotate_contraption", {"delta": args.delta})
        elif cmd == "replace":
            result = client.call_tool("replace_parts", {
                "fromType": args.from_type, "fromIndex": args.from_index,
                "toType": args.to_type, "toIndex": args.to_index,
            })
        elif cmd == "export":
            result = client.call_tool("export_contraption", {"format": args.format})
            if args.out and isinstance(result, dict) and "content" in result:
                Path(args.out).write_text(result["content"], encoding="utf-8")
                result = {k: v for k, v in result.items() if k != "content"}
                result["localOut"] = str(Path(args.out).resolve())
        elif cmd == "import":
            content = Path(args.file).read_text(encoding="utf-8")
            result = client.call_tool("import_contraption", {
                "content": content, "name": args.name,
                "intoActiveScene": args.into_active, "flatGround": not args.no_flat_ground,
            })
        elif cmd == "sim-start":
            result = client.call_tool("start_simulation", {"speed": args.speed})
        elif cmd == "sim-stop":
            result = client.call_tool("stop_simulation")
        elif cmd == "sim-speed":
            result = client.call_tool("set_simulation_speed", {"speed": args.speed})
        elif cmd == "sim-buttons":
            result = client.call_tool("list_control_buttons")
        elif cmd == "sim-trigger":
            result = client.call_tool("trigger_parts", {
                "partType": args.part_type, "partIndex": args.index, "buttonIndex": args.button_index,
            })
        elif cmd == "sim-slider":
            result = client.call_tool("set_part_slider", {
                "partType": args.part_type, "value": args.value, "sliderChannel": args.channel,
            })
        elif cmd == "telemetry":
            result = client.call_tool("get_simulation_telemetry", {"includeParts": args.parts, "partType": args.part_type})
        elif cmd == "probe":
            probe_args: Dict[str, Any] = {
                "durationSeconds": args.duration,
                "sampleInterval": args.interval,
                "speed": args.speed,
                "stopAfter": not args.keep_running,
            }
            if args.actions:
                probe_args["actions"] = load_json_arg(args.actions)
            result = client.call_tool("run_simulation_probe", probe_args)
        elif cmd == "settings":
            result = client.call_tool("list_settings", {"search": args.search})
        elif cmd == "setting-get":
            result = client.call_tool("get_setting", {"name": args.name})
        elif cmd == "setting-set":
            result = client.call_tool("set_setting", {"name": args.name, "value": args.value, "save": True})
        elif cmd == "mods":
            result = client.call_tool("list_mods")
        elif cmd == "mod-info":
            result = client.call_tool("get_mod_details", {"id": args.id})
        elif cmd == "mod-rescan":
            result = client.call_tool("rescan_mods")
        elif cmd == "mod-enable":
            result = client.call_tool("set_mod_enabled", {"id": args.id, "enabled": True})
        elif cmd == "mod-disable":
            result = client.call_tool("set_mod_enabled", {"id": args.id, "enabled": False})
        elif cmd == "mod-reload":
            result = client.call_tool("reload_mod", {"id": args.id})
        elif cmd == "paths":
            result = client.call_tool("get_runtime_paths")
        elif cmd == "hierarchy":
            result = client.call_tool("inspect_hierarchy", {"search": args.search, "maxDepth": args.depth})
        elif cmd == "levels":
            result = client.call_tool("list_levels", {"search": args.search})
        elif cmd == "level-load":
            result = client.call_tool("load_level", {"scene": args.scene})
        elif cmd == "level-unload":
            result = client.call_tool("unload_level")
        elif cmd == "camera":
            if args.x is None and args.y is None and args.size is None:
                result = client.call_tool("get_camera")
            else:
                payload = {}
                if args.x is not None: payload["x"] = args.x
                if args.y is not None: payload["y"] = args.y
                if args.size is not None: payload["size"] = args.size
                result = client.call_tool("set_camera", payload)
        elif cmd == "frame":
            result = client.call_tool("frame_contraption")
        elif cmd == "screenshot":
            result = client.call_tool("capture_screenshot", {
                "width": args.width,
                "height": args.height,
                "returnBase64": True,
            })
            if args.out and isinstance(result, dict) and result.get("_mcpImageBase64"):
                raw_png = base64.b64decode(result["_mcpImageBase64"])
                out_path = Path(args.out)
                out_path.parent.mkdir(parents=True, exist_ok=True)
                out_path.write_bytes(raw_png)
                result = {k: v for k, v in result.items() if not k.startswith("_mcpImage")}
                result["localOut"] = str(out_path.resolve())
            elif isinstance(result, dict) and result.get("_mcpImageBase64"):
                result = {k: v for k, v in result.items() if not k.startswith("_mcpImage")}
                result["note"] = "Pass --out screenshot.png to save PNG locally."
        else:
            parser.error(f"Unknown command: {cmd}")
            return 2

        print_json(result, compact=args.compact)
        return 0
    except Exception as e:
        print(json.dumps({"ok": False, "error": str(e)}, ensure_ascii=False, indent=2), file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
