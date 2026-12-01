---
name: ps-mcp-qa
description: >-
  Use the embedded Probably Stolen MCP Bridge (http://127.0.0.1:17325/mcp) for
  live in-game Mod QA, UI/window inspection, recipe/mod compatibility checks,
  and Unity log collection via a lightweight subagent.
---

# Probably Stolen 实机 MCP 测试与派活 SOP

## 1. 先探再动（必做）
1. 请求 `GET http://127.0.0.1:17325/health`，确认服务在线并检查 `allow_control` 状态：
   - 仅读状态/UI/库存/日志：`allow_control: false` 即可直接执行。
   - 需要点击、开关面板、拖动、切流速：需玩家在游戏内 `ModConfig` 开启 `AllowControl=true`；反射探查需开启 `AllowInspectReflection=true`。
2. 服务未响应时：若在本仓库开发，可由子代理执行外置脚本 `scripts/redeploy_and_launch.ps1 -LaunchOnly` 重启并等待就绪；否则提示用户启动游戏并启用 `ps_mcp_bridge`。

## 2. 廉价子代理派活协议（防污染主上下文）
- **必须派给轻量/廉价子代理（如 `flash`）的活**：
  - 重启/部署游戏并等待 `/health`；
  - 多步 MCP 实机操作（载入测试档、多台机器/多轮对照、反复点击与读取 UI 树）；
  - 拉取 `ps_read_window_tree`、`ps_list_inventories`、`ps_poll_events` 或扫描游戏程序集。
- **留在主开发代理的活**：根因分析、修改 C# 代码、架构取舍与向用户汇报。
- **强制回传格式**：子代理禁止贴回整段原始 JSON/长日志，只回传：① 精简 Pass/Fail 表、② 失败项精确 `error_code` / 关键日志摘录、③ 明确 MCP 缺口。同一迭代周期内优先复用同一个 QA 子代理。

## 3. 核心工具速查（`POST http://127.0.0.1:17325/mcp`）
- **环境与模组**：`ps_get_game_state(mod_ids=[...])`（含 `PlayerStore.VERSION_NUMBER` 及各模组 `load_order`/`enabled`/`loaded`/`load_error`）。
- **事件与报错**：`ps_poll_events(since_seq, include_unity_logs)`（生命周期与 Unity 日志独立双环）。
- **窗口与按钮**：`ps_read_window_tree(root_keyword)`（同时读取 UGUI 与 `PixelWindow` 文本、Tooltip、`SelectableElement`/`MachineryButton`）；`ps_query_ui`；`ps_query_interactables`。
- **库存与机器**：`ps_list_inventories(only_visible=false)`（递归穿透嵌套机械区/储物仓）；`ps_get_item(unique_id)`；`ps_item_action(unique_id, action="open_content"|"close_content"|"double_click"|"activate"|"toggle"|"configure")`。
- **交互与节奏**：`ps_pointer_action`、`ps_drag_ui`、`ps_drag_item`、`ps_input_text`、`ps_press_key`、`ps_wait_idle`、`ps_set_time_scale`、`ps_quit_game`。

## 4. 安全与防误伤红线
- **严禁绕过 TrustGate**：Mod 调用栈调用 `ApproveAndEnable` 会被游戏 `ModLoader.RequireNoMod` 硬拒绝；启用/批准新 Mod 必须停下请用户手动点击「激活」。
- **保护玩家正式档**：实机对照测试默认只读（不生产、不推进日期、不覆盖正式存档）；测试结束必须关闭临时窗口并恢复 `Time.timeScale = 1.0`。
- **紧急接管**：任何拖动/等待动作均支持玩家按 `ESC` 立即中断回滚。
