# Probably Stolen MCP Bridge (`ps_mcp_bridge`)

A zero-dependency, zero-thread **Streamable HTTP MCP Server** embedded directly inside ***Probably Stolen*** (`0.46D`) for AI-assisted Mod QA, live UI/recipe inspection, Unity console log streaming, and guarded virtual input automation.

为《Probably Stolen / 深空当铺》（`0.46D`）打造的**内置零线程 Streamable HTTP MCP 服务模组**，用于 AI 辅助 Mod 开发调试、实机 UI/配方窗口检查、Unity 日志流读取与带安全护栏的虚拟交互。

---

## Key Features / 核心特性

- **Zero External Runtime / 零外部依赖**：单一托管 DLL，直接在 Unity 主线程 `Update()` 通过非阻塞 `Socket.Poll` 运行 MCP Streamable HTTP（JSON-RPC 2.0，端点 `http://127.0.0.1:17325/mcp`）。
- **Official `ModScanner` Compliant / 严格合规**：仅声明 `<Capability>network</Capability>`（严格绑定 `127.0.0.1`），**0 后台线程（无 `threads`）、0 外部反射（统一走官方 `ModReflect`）、0 P/Invoke、0 `HardFlags`**。
- **Safe by Default / 默认安全**：默认 `AllowControl = false`（只读模式）、`AllowInspectReflection = false`；支持可选 Bearer Token；支持玩家按 **`ESC` 随时紧急中断并回滚**。
- **Works with Modded UIs / 自适应第三方 Mod 界面**：同时读取 UGUI (`Canvas`/`Selectable`/`TMP_Text`) 与游戏原生 `PixelWindow` (`TreeNodeRender`/`SelectableElement`/`MachineryButton`/`PushButtonElement`) 运行时活树。
- **Open Extension API / 第三方 Mod 扩展口**：暴露 `McpToolRegistry.RegisterTool(...)`，其他 Mod 可直接注册专属工具并自动接入同一套安全护栏。

---

## 1. Quick Install / 3 步快速安装

1. Download `ProbablyStolen.MCP-<version>.zip` from **GitHub Releases** (or build locally with `.\package.ps1`).
2. Extract the `ps_mcp_bridge` folder into your game's `Mods/` directory:
   ```text
   <SteamLibrary>\steamapps\common\Probably Stolen\Mods\ps_mcp_bridge\
   ├── manifest.xml
   ├── ProbablyStolen.MCP.dll
   ├── AGENT_GUIDE.md
   └── Localization\
       ├── en.csv
       └── zh.csv
   ```
3. Launch *Probably Stolen* → **Mods** → enable & approve **Probably Stolen MCP Bridge** (only `network` capability is requested).
   - Verify liveness: `GET http://127.0.0.1:17325/health`
   - To enable clicks/drags/input, open the Mod's in-game **ModConfig** and check **`Allow Control`**.

---

## 2. Connect Any Agent / Harness（各客户端接入配置）

### A. Native Streamable HTTP Clients (Cursor / Antigravity / Claude Code / Codex / VS Code)
```json
{
  "mcpServers": {
    "probably-stolen": {
      "url": "http://127.0.0.1:17325/mcp"
    }
  }
}
```

### B. Stdio-Only MCP Clients (via `mcp-remote`)
```json
{
  "mcpServers": {
    "probably-stolen": {
      "command": "npx",
      "args": ["-y", "mcp-remote", "http://127.0.0.1:17325/mcp"]
    }
  }
}
```

### C. Shell / CLI Agents (No MCP Client Plugin Needed)
Any terminal agent can call `http://127.0.0.1:17325/mcp` directly via `curl` or PowerShell `Invoke-RestMethod`:
```powershell
Invoke-RestMethod -Uri 'http://127.0.0.1:17325/health'
```

---

## 3. Copy-Paste Bootstrap Prompt for Any New Agent / 给陌生新 Agent 的一键部署提示词

Paste this into any AI coding agent (Claude Code / Cursor / Codex / Antigravity / OpenCode) on a new machine:

```text
请帮我在本机部署并验证 Probably Stolen MCP Bridge (ps_mcp_bridge)：
1. 如果你所在目录是本仓库，先检查游戏安装路径（可用 scripts/Resolve-GameDir.ps1 自动探测 Steam 路径，或向我确认路径），运行 .\build.ps1 && .\verify.ps1（确保官方 ModScanner 仅报 network 且 0 HardFlags），再运行 .\deploy.ps1 部署到 <GameDir>\Mods\ps_mcp_bridge\（仅允许包含 manifest.xml、ProbablyStolen.MCP.dll、AGENT_GUIDE.md、Localization/*.csv，严禁放 .ps1 脚本进 Mods 目录）。
2. 如果你是从 GitHub Release zip 解压，直接核对解压后的 5 个文件并放到 <GameDir>\Mods\ps_mcp_bridge\。
3. 提醒我启动游戏并在 Mods 界面手动批准激活（不要尝试绕过 TrustGate），按需开启 AllowControl / AllowInspectReflection。
4. 我确认启动后，调用 GET http://127.0.0.1:17325/health 和 POST /mcp (ps_get_game_state) 验证连通性，并阅读 AGENT_GUIDE.md 与 skills/ps-mcp-qa/SKILL.md 遵循安全测试与廉价子代理派活规范。
```

---

## 4. Built-in MCP Tools (18 Tools)

| Group | Tools | Permission |
| :--- | :--- | :--- |
| **State & Logs** | `ps_get_game_state` (supports `mod_ids` load-order, `PlayerStore.VERSION_NUMBER`, and readable `PixelWindow` names), `ps_poll_events` (dual-ring lifecycle + Unity logs) | Read-Only (default) |
| **Visual QA** | `ps_capture_screenshot` (in-memory JPEG/PNG screenshot with `max_width`, `region`, or `window_keyword` auto-crop for UGUI & `PixelWindow`; zero disk IO) | Read-Only (default) |
| **UI & Windows** | `ps_query_ui`, `ps_query_interactables`, `ps_read_window_tree` (live UGUI + `PixelWindow` texts, tooltips & `SelectableElement` buttons) | Read-Only (default) |
| **Inventory & Reflect** | `ps_list_inventories` (`only_visible=false` traverses nested bays), `ps_get_item`, `ps_inspect_object` | Read-Only (`ps_inspect_object` requires `AllowInspectReflection=true`) |
| **Control & Input** | `ps_pointer_action`, `ps_drag_ui`, `ps_drag_item` (deterministic `GameInventory.TryInventorySlot` / `SlotMarker.TryAcceptOnce` slot & grid movement), `ps_input_text`, `ps_press_key`, `ps_item_action` (`open_content`/`close_content`/`double_click`/`activate`/`toggle`/`configure`), `ps_wait_idle`, `ps_set_time_scale`, `ps_quit_game` | Requires `AllowControl=true` (all guarded by Single-Flight, `ESC` abort, timeout rollback & delta) |

> **Cross-Agent Work Request Template**: See [docs/MCP_WORK_REQUEST_TEMPLATE.md](docs/MCP_WORK_REQUEST_TEMPLATE.md) for a copy-paste template to dispatch live in-game QA tasks across different AI agents/harnesses.

---

## 5. Third-Party Mod Extension API

```csharp
using Newtonsoft.Json.Linq;
using ProbablyStolen.MCP.Core;

McpToolRegistry.RegisterTool(
    modId: "my_custom_mod",
    name: "my_mod_get_status",
    description: "Inspect custom mod state",
    inputSchemaJson: "{\"type\":\"object\",\"properties\":{}}",
    isWriteAction: false, // set true to auto-gate behind AllowControl
    handler: (JObject args) => new JObject { ["ok"] = true }
);
```

---

## 6. Developer Build & Verification Scripts (Repo-Only, Not Shipped in Mod Folder)

- `.\build.ps1` — Builds `ProbablyStolen.MCP.dll` (auto-detects `.NET SDK` or local VS Roslyn `csc.exe`, auto-resolves Steam game path via `scripts/Resolve-GameDir.ps1` or `$env:PROBABLY_STOLEN_DIR`).
- `.\verify.ps1` — Runs official `ModScanner.Scan` (strict whole-folder mode) + loopback Streamable HTTP protocol & guardrail tests.
- `.\deploy.ps1` — Copies the clean staged mod folder into `<GameDir>\Mods\ps_mcp_bridge\`.
- `.\scripts\Backup-Saves.ps1` — SSD-friendly deduplicated snapshot of active local `.es3` saves + `ModData/` + `ModConfigs/` into `.save_backups/<timestamp>/` (skips writing 0 bytes when metadata fingerprint is unchanged; gitignored, auto-pruned to latest 15).
- `.\scripts\Stop-GameSafe.ps1` — Gracefully closes *Probably Stolen* via `ps_quit_game` (no save overwrite) + waits for Steam Cloud sync settle.
- `.\scripts\redeploy_and_launch.ps1` — Formal restart pipeline: **deduplicated pre-launch save backup** → gracefully exits game → builds/deploys → 5s Steam Cloud sync cooldown → **zero-arg silent background launch** (`HWND_BOTTOM` + restores foreground focus without minimizing) → UIA auto-confirms Steam Cloud out-of-sync dialog (only when backup is verified) → waits for `/health` → spawns detached `Watch-IdleQuit.ps1` (default 10 min without MCP activity, bound to that background PID only).
- `.\package.ps1` — Runs `build.ps1` + `verify.ps1` and creates `dist/<version>/ProbablyStolen.MCP-<version>.zip`.

---

## 7. Security & Transparency

- **Loopback only**: Binds strictly to `127.0.0.1`, never `0.0.0.0`.
- **No TrustGate bypass**: `ModLoader.RequireNoMod` blocks mods from approving other mods; enabling new mods always requires human confirmation.
- **No background threads / no P/Invoke / no external `System.Reflection`**: Passes official `ModScanner` with `Capabilities: [network]`, `HardFlags: 0`, `DeprecatedCapabilities: []`.
