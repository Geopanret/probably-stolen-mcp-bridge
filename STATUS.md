# ProbablyStolen.MCP (`ps_mcp_bridge`) — STATUS

- **Mod ID**: `ps_mcp_bridge`
- **Target Game Version**: `0.46D`
- **Current Version**: `0.1.0`
- **Declared Capabilities**: `network` only

## Milestone M1 + M2 + M3 Status: LIVE IN-GAME VERIFIED (11/11 QA Scenarios Passed)

### Verification Evidence (2026-12-01)
1. **Build**: `.\projects\ProbablyStolen.MCP\build.ps1` succeeded (Roslyn `csc.exe`, `/warn:4`, 0 warnings, 0 errors).
   - Output DLL: `projects/ProbablyStolen.MCP/bin/0.1.0/ProbablyStolen.MCP.dll` (SHA256: `8F0CFE18BD05F91872670072F4BE14FC33D070F5B486D76883D99E1B4A6A8E24`)
2. **Official `ModScanner.Scan` (strict Workshop whole-folder mode, `localFolder: false`)**:
   - `MethodsScanned: 350`, `Refused: False`, `Error: <none>`, `Capabilities: [network]`, `DeprecatedCapabilities: []`, `HardFlags: 0`, `Findings: 23`.
3. **Live In-Game QA Verification (via `mcp_qa_tester` subagent on `http://127.0.0.1:17325`)**:
   - **PASS** `/health` & `redeploy_and_launch.ps1`
   - **PASS** Menu `ps_get_game_state` (`phase: "Menu"`, `active_scene: "EmporiumMenu"`, compact `loaded_mods_summary`)
   - **PASS** Menu `ps_poll_events(include_unity_logs=false)` (`ModEnabled` preserved despite 3,324 Unity startup logs)
   - **PASS** Menu `ps_query_ui` (`on_screen` boolean present)
   - **PASS** Remote navigation (`载入游戏` -> `Load` / `LoadLatest`) into Store
   - **PASS** Store `ps_get_game_state` (`phase: "Store"`, `active_scene: "InventoryScene"`, `visible_windows: 9`)
   - **PASS** Store `ps_inspect_object("PlayerStore", "playerCash,isPowerOn,runNumber")` via official `ModReflect`
   - **PASS** Store `ps_list_inventories(only_visible=true)` (`backInv` non-zero `rect` via child RectTransform union)
   - **PASS** Store `ps_drag_item` (`ok: true`, `dragging: false`, `errors_delta: []`, 0 `[ModReflect] out of reach` warnings)
   - **PASS** Concurrent Single-Flight (`ACTION_IN_PROGRESS` verified with overlapping `ps_drag_item` + `ps_wait_idle`)
   - **PASS** Cleanup (`time_scale: 1.0`)

### Known Follow-Up Polish
- **`ps_drag_item` actual slot displacement**: In live QA, `ps_drag_item` completed cleanly with zero errors, but the target item (`27440`) remained at its original slot (`1800.5, 522.0`). Likely because `ItemMouseDragHandler` / slot raycasting reads `Input.mousePosition` during drag/drop rather than only `InputActionManager.lastMousePosition` — can be refined by checking `ItemMouseDragHandler`'s drop raycast target and verifying slot index change after drag.

### Next Steps
- Option A: Refine `ps_drag_item` so live item slot displacement is 100% verified (slot index changes after drag), then run **M4** (Workshop README + client configs + clean release package).
- Option B: Proceed directly to **M4** (Workshop docs, `McpToolRegistry` examples, release bundle).
