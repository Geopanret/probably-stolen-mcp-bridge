# Probably Stolen MCP Bridge (`ps_mcp_bridge`) — Agent Quickstart

Local, zero-thread **Streamable HTTP MCP Server** embedded inside *Probably Stolen* (`0.46D`).

## 1. Connection
- **Endpoint**: `http://127.0.0.1:17325/mcp` (JSON-RPC 2.0, MCP `2025-03-26`)
- **Health Check**: `GET http://127.0.0.1:17325/health`
- **Loopback Only**: Binds strictly to `127.0.0.1`. Optional `Authorization: Bearer <token>` via ModConfig.
- **Stdio Clients**: Bridge with `npx -y mcp-remote http://127.0.0.1:17325/mcp`.

## 2. Safety & Permissions (In-Game `ModConfig`)
- `ServerEnabled`: `true` by default.
- `AllowControl`: **`false` by default (Read-Only)**. Write/input tools return `CONTROL_DISABLED` until the player enables it in-game.
- `AllowInspectReflection`: **`false` by default**. `ps_inspect_object` uses official `ModReflect` only.
- **Emergency Abort**: Player pressing `ESC` immediately aborts active drag/input coroutines and rolls back.
- **TrustGate Boundary**: Never attempt to approve/enable other mods via MCP; `ModLoader.RequireNoMod` blocks it by design. Ask the user to click Activate in-game.

## 3. Core Tool Groups (17 Built-in Tools)
- **State & Logs (GET)**: `ps_get_game_state` (supports `mod_ids` for exact load order/status), `ps_poll_events` (separate lifecycle & Unity log rings).
- **UI & Window Discovery (GET)**: `ps_query_ui`, `ps_query_interactables`, `ps_read_window_tree` (reads live UGUI + `PixelWindow` texts, tooltips, and `SelectableElement` buttons).
- **Inventory & Inspect (GET)**: `ps_list_inventories` (`only_visible=false` traverses nested bays), `ps_get_item`, `ps_inspect_object`.
- **Control & Input (POST, requires `AllowControl=true`)**: `ps_pointer_action`, `ps_drag_ui`, `ps_drag_item`, `ps_input_text`, `ps_press_key`, `ps_item_action` (`open_content`/`close_content`/`double_click`/`activate`/`toggle`/`configure`), `ps_wait_idle`, `ps_set_time_scale`, `ps_quit_game`.

## 4. Safe Testing Rules for Agents
1. Never overwrite or advance the player's main save unless explicitly requested.
2. Always restore `Time.timeScale` to `1.0` and close temporary windows after inspection.
3. Inspect `events_delta` / `errors_delta` returned by every POST tool before proceeding.
