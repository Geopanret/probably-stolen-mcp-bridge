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
2. 服务未响应或需重启时：在本仓库开发必须使用外置脚本 `scripts/redeploy_and_launch.ps1`（默认已纳入本项目正式流程：**① 重启前指纹比对去重备份本地存档**至 `.save_backups/<时间戳>/`，内容未变时 0 字节写入以保护 SSD；**② 退出后默认冷却 5s** 等待 Steam 云同步；**③ 零参数后台静默置底启动**，还原用户前台焦点、不最小化以保住截图；**④ 仅在备份已核验前提下**通过 UIA 自动确认 Steam 云存档未同步弹窗；**⑤ 后台模式默认附带 10 分钟无 MCP 活动空闲看门狗** `Watch-IdleQuit.ps1`，仅绑定本次自动启动的游戏 PID，绝不影响玩家手动游玩）。如需前台启动可显式传 `-Foreground`。

## 2. 廉价子代理派活协议（防污染主上下文）
- **必须派给轻量/廉价子代理（如 `flash`）的活**：
  - 重启/部署游戏并等待 `/health`；
  - 多步 MCP 实机操作（载入测试档、多台机器/多轮对照、反复点击与读取 UI 树）；
  - 拉取 `ps_read_window_tree`、`ps_list_inventories`、`ps_poll_events` 或扫描游戏程序集。
- **留在主开发代理的活**：根因分析、修改 C# 代码、架构取舍与向用户汇报。
- **强制回传格式**：子代理禁止贴回整段原始 JSON/长日志，只回传：① 精简 Pass/Fail 表、② 失败项精确 `error_code` / 关键日志摘录、③ **MCP 复盘尾注**（按 `docs/MCP_RETRO_GUIDE.md` 模板 A 填写，≤5 行，无问题填「无」）。同一迭代周期内优先复用同一个 QA 子代理；主代理若发现有效缺口或游戏版本变化，再沉淀至 `docs/MCP_RETRO_LOG.md`。

## 3. 核心工具速查（`POST http://127.0.0.1:17325/mcp`）
- **环境与模组**：`ps_get_game_state(mod_ids=[...])`（含 `PlayerStore.VERSION_NUMBER` 及各模组 `load_order`/`enabled`/`loaded`/`load_error`）。
- **事件与报错**：`ps_poll_events(since_seq, include_unity_logs)`（生命周期与 Unity 日志独立双环）。
- **视觉截图（自动化视觉校对）**：`ps_capture_screenshot(format="jpeg", quality=80, max_width=1280, window_keyword=..., region=...)`（只读、内存直出不写盘、返回 MCP `text` 元数据 + `image` base64 块）。
- **窗口与按钮**：`ps_read_window_tree(root_keyword)`（同时读取 UGUI 与 `PixelWindow` 文本、Tooltip、`SelectableElement`/`MachineryButton`）；`ps_query_ui`；`ps_query_interactables`。
- **库存与机器**：`ps_list_inventories(only_visible=false)`（递归穿透嵌套机械区/储物仓）；`ps_get_item(unique_id)`；`ps_item_action(unique_id, action="open_content"|"close_content"|"double_click"|"activate"|"toggle"|"configure")`。
- **交互与节奏**：`ps_pointer_action`、`ps_drag_ui`、`ps_drag_item`、`ps_input_text`、`ps_press_key`、`ps_wait_idle`、`ps_set_time_scale`、`ps_quit_game`。

## 3.5 自动化视觉校对 SOP（由 `flash` 视觉子代理闭环处理）
当主开发代理需要检查 UI 布局、文本截断/重叠、图标/窗口渲染或拖拽前后视觉状态时：
1. 由廉价多模态子代理（`flash`）调用 `ps_capture_screenshot`（优先用 `format="jpeg"`, `max_width=1280` 或传 `window_keyword` 裁剪目标窗口）。
2. 若子代理通过 Shell/PowerShell 调用 `/mcp`，将返回 `result.content[1].data`（base64）解码写入临时目录（如对话 `scratch/` 下的 `.jpg`），随即用 `read_file` 读取该图片自行完成视觉审查。
3. **严禁向主模型回传原始 base64 或大段 JSON**；仅回传精简视觉审校报告：
   - 结论（Pass / Fail）+ 分辨率/耗时元数据；
   - 画面实际可见元素摘要；
   - 发现的视觉缺陷清单（位置、重叠/截断/错位/倒置/黑屏等）及给主模型的修复建议。
4. **硬伤自清 ≠ 主观签收**：自动化视觉校对只负责扫清客观硬伤（黑屏、重叠、截断、错位、报错）；涉及新 UI 审美、交互顺手度或玩法手感时，硬伤清零后须主动交由制作人看一眼拍板，不以「视觉校对 PASS」代替主观体验定稿。

## 4. 安全与防误伤红线（本项目专属）
- **严禁绕过 TrustGate**：Mod 调用栈调用 `ApproveAndEnable` 会被游戏 `ModLoader.RequireNoMod` 硬拒绝；启用/批准新 Mod 必须停下请用户手动点击「激活」。
- **保护玩家正式档**：实机对照测试默认只读（不生产、不推进日期、不覆盖正式存档）；测试结束必须关闭临时窗口并恢复 `Time.timeScale = 1.0`。
- **任务收尾自动关闭游戏（不覆写存档）**：当本轮所有实机任务完成、且无待续测项时，QA 子代理在回传最终报告前执行 `scripts/Stop-GameSafe.ps1`（走 `ps_quit_game` 优雅退出并等待 5s Steam 云同步，不触发游戏内覆盖保存），释放后台 GPU/内存；主代理确认游戏已关闭再向用户汇报完成。
- **紧急接管**：任何拖动/等待动作均支持玩家按 `ESC` 立即中断回滚。
