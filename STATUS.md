# ProbablyStolen.MCP (`ps_mcp_bridge`) — STATUS

- **Mod ID**: `ps_mcp_bridge`
- **Author**: `Maloseri`
- **Target Game Version**: `0.46D` (tested on `VERSION 100-Rev13`)
- **Current Released Version**: `v0.1.0` — https://github.com/Geopanret/probably-stolen-mcp-bridge/releases/tag/v0.1.0
- **Declared Capabilities**: `network` only

## Current State: v0.1.0 Published & Live-Verified (M1–M4 Complete)

### Verified Evidence
- **Build & Package**: `.\package.ps1` (auto-detected Steam path via `scripts/Resolve-GameDir.ps1`, Roslyn `/warn:4`, 0 warnings/errors).
- **Official `ModScanner.Scan` (strict whole-folder mode)**: `MethodsScanned=360`, `Refused=False`, `Capabilities=[network]`, `DeprecatedCapabilities=[]`, `HardFlags=0`.
- **Loopback Self-Test**: 17 built-in tools + write-guard (`CONTROL_DISABLED`) + Single-Flight (`ACTION_IN_PROGRESS`) + `ModReflect` gate (`INSPECT_REFLECTION_DISABLED`) all passed.
- **Live In-Game QA**: 11/11 core M1–M3 checks passed + full 2-round **ChemFormCards × Probably Mined** compatibility test (6/6 live window reads) completed.

### Open Backlog (`v0.1.1+`)
- **`ps_drag_item` true slot displacement**: `StartDrag()` currently returns early (`engaged_drag=false` despite `mayRemove=True, maxRemove=1`). Inspect remaining `ItemMouseDragHandler.StartDrag` IL after offset 54 to complete true slot-to-slot movement and verify via `ps-mcp-qa` subagent.
- **Cross-harness deployment test**: Test the Bootstrap Prompt in `README.md` on another Agent/Harness.
