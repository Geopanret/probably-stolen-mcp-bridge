# MCP 使用复盘台账（`ps_mcp_bridge`）

> 维护规则：仅记录有真实实机证据的 MCP 缺陷、体验摩擦与游戏版本更新破坏项；已修复条目保留原因与提交号，便于游戏后续升级时快速对照。模板见 [MCP_RETRO_GUIDE.md](MCP_RETRO_GUIDE.md)。

---

## 2026-12-01 · 基线 `game=VERSION 100-Rev13 (0.46D)` · `mcp=v0.1.1`

### 已闭环项（来自首轮实机与 ChemFormCards 跨 Agent 实战）
| 级别 | 模块/工具 | 复盘现象 | 根因与修复 | 状态 |
| :--- | :--- | :--- | :--- | :--- |
| `P1` | `ps_drag_item` | `ItemMouseDragHandler.StartDrag` 连续 3 轮未起拖，且背包/物品起点坐标右偏越界 | 改用游戏官方公开准入转移接口 `GameInventory.TryInventorySlot` / `SlotMarker.TryAcceptOnce`；矩形计算统一改用 `canvas.rootCanvas` 并过滤越界子矩形 | **已修复** (`176fce5`) |
| `P1` | `ps_capture_screenshot` | 需自动化视觉校对，但 `ScreenCapture` 触发 `files`、`StartCoroutine` 触发 `threads` | 改为 `OnGUI(Repaint)` 按需挂钩 + `Texture2D.ReadPixels` + GPU `Graphics.Blit` 裁剪缩放，0 写盘 0 协程，保持仅 `network` 能力 | **已修复** (`176fce5`) |
| `P1` | `ps_read_window_tree` | 多台机器面板同开时默认 16 窗口上限挤掉 `_ChemFinisherConfigPanel` | 按 `Canvas.sortingOrder` 降序 + 反向兄弟序优先输出顶层叠加面板，默认上限提至 24 并新增 `max_windows` | **已修复** (`383585f`) |
| `P1` | `ps_get_item` | 父容器 `machine_bay_ext` 未打开时查不到内部机器 `264` | 升级为完整 BFS 嵌套图遍历（含关闭态 `contentWindow`） | **已修复** (`383585f`) |
| `P2` | `scripts/redeploy_and_launch.ps1` | 前台弹窗抢焦点、Steam 云未同步阻塞、自定义启动参数触发 Steam 确认弹窗、重复写 27MB 存档备份伤 SSD | 改为零参数静默置底启动 + `state_fingerprint` 0 字节去重备份 + 5s 云冷却 + UIA 云弹窗兜底 + `Stop-GameSafe.ps1` / 10 分钟空闲看门狗 | **已修复** (`13bb1a1`) |

### 长期观察 / 游戏本体更新重点关注清单（`NOTE`）
- **`NOTE` · 游戏更新必查 4 个脆点**：每次 *Probably Stolen* 升级后优先用 `.\verify.ps1` + 1 轮 `flash` 冒烟核对：
  1. `ModScanner` 扫描规则变化（是否新增拒绝项或能力分类）；
  2. `PixelWindow` 内部字段（`titleString` / `outsideBorder` / `background` / `handler` / `childElement`）；
  3. `GameInventory.TryInventorySlot` / `SlotMarker.TryAcceptOnce` 签名；
  4. `WindowsHandler.current.visibleWindows` 与 `PlayerStore.VERSION_NUMBER`。
- **`NOTE` · 已知边界**：第三方 Mod 的 IMGUI（`OnGUI`）弹窗不会出现在 `ps_query_ui` / `ps_read_window_tree`，需配合 `ps_capture_screenshot` 识别；Mod 启用/批准仍严格受 TrustGate 限制，须人工点击。
