# ProbablyStolen.MCP (`ps_mcp_bridge`) — STATUS

- **Mod ID**: `ps_mcp_bridge`
- **Author**: `Maloseri`
- **Target Game Version**: `0.46D` (tested on `VERSION 100-Rev13`)
- **Current Verified Version**: `v0.1.1` (local build & live-verified; `v0.1.0` published on GitHub)
- **Declared Capabilities**: `network` only

## Current State: v0.1.1 Live-Verified (18 Built-in Tools)

### Verified Evidence (`v0.1.1`)
- **Build**: `.\build.ps1` (Roslyn `/warn:4`, 0 warnings/errors, DLL SHA256 `BD93CFE05C4384550B366AC067B7852281B4B8838073542168AA9E0BB32D6745`).
- **Official `ModScanner.Scan` (strict whole-folder mode)**: `MethodsScanned=378`, `Refused=False`, `Capabilities=[network]`, `DeprecatedCapabilities=[]`, `HardFlags=0`.
- **Loopback Self-Test**: 18 built-in tools + 1 synthetic guardrail test = 19/19 passed (`ps_capture_screenshot` read-only check, `CONTROL_DISABLED`, `ACTION_IN_PROGRESS`, `INSPECT_REFLECTION_DISABLED`).
- **Live In-Game QA (`flash` subagent)**:
  - Automated menu-to-Store entry via MCP (`EmporiumMenu` -> `LoadLatest` -> `Store`).
  - `ps_capture_screenshot`: full screen (`1280x720`, `25–35ms`), `region` crop (`600x400`, `12ms`), UGUI panel crop, and `PixelWindow` crop (`PixelWindow:GameGridInventory`, `RichTextElement`, `GameSlotInventory`, `15–26ms`) — all upright & sharp.
  - `ps_drag_item`: true grid/slot displacement verified via official `GameInventory.TryInventorySlot` + `SlotMarker.TryAcceptOnce` on `backInv` (`27451` `flux_agent`: `grid (17,0) -> (17,2)`, `slot 6 -> 10`, `transferred=1`, `76ms`, visually confirmed via before/after screenshots, restored back to `(17,0)`).
  - Cross-agent battle test: ChemFormCards `v0.1.3` (`854A74AA...`) × Probably Mined `0.4.0` T1–T5 all 5/5 PASS, 0 errors.

### Open Backlog (`v0.1.2+`)
- Package & publish `v0.1.1` GitHub Release when ready.
- *(Completed in `v0.1.1` polish)*: `ps_read_window_tree()` overlay sortingOrder prioritization + `max_windows` (default 24, `_ChemFinisherConfigPanel` verified at index 4 without `root_keyword`), `ps_get_item(264)` closed-container BFS penetration verified live, `Resolve-GameDir.ps1` unmounted-drive guard, and zero-arg silent background launch + mandatory save backup (`Backup-Saves.ps1`).
