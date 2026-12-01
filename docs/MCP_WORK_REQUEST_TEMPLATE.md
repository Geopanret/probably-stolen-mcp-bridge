# MCP 工作请求模板（跨 Agent 实战测试临时方案）

> 用途：在 `ps_mcp_bridge` 开发迭代期间，把下面这份结构化请求复制给**任意其他 AI Agent / Harness**（如另一个 Antigravity 会话、Codex、Claude Code、Cursor、OpenCode 等），让它直接调用本机运行中的 `http://127.0.0.1:17325/mcp` 执行实机验证，并按统一精简格式回传「测试结论 + MCP 工具本身的新缺口/Bug」，方便粘贴回主开发会话闭环迭代。

---

## 复制粘贴区（发给外部 / 协作 Agent）

```markdown
# Probably Stolen 实机 MCP 工作请求

## 1. 连接与环境信息
- **MCP 端点**：`http://127.0.0.1:17325/mcp`（Streamable HTTP / JSON-RPC 2.0）
- **健康检查**：`GET http://127.0.0.1:17325/health`
- **当前测试版本**：`ps_mcp_bridge v0.1.1`（如连接失败或版本不符请立即停下并告知我）
- **权限模式**：【请二选一保留：`只读模式 (AllowControl=false)` / `允许受控操作 (AllowControl=true)`】
- **反射权限**：【请二选一保留：`关闭 (AllowInspectReflection=false)` / `开启 (AllowInspectReflection=true)`】

## 2. 本次实战目标
- **目标 Mod / 功能**：【填写要测的 Mod 名、版本或功能点，例如：ChemFormCards 配方兼容 / 新机械 UI 渲染 / 背包物品拖拽】
- **当前游戏状态**：【例如：已进入 Store 场景 / 已打开测试档，切勿覆盖正式存档】
- **具体要执行的步骤与验收点**：
  1. 【步骤 1，例如：调用 `ps_get_game_state` 确认目标 Mod 已加载且无 `load_error`】
  2. 【步骤 2，例如：调用 `ps_list_inventories` 与 `ps_read_window_tree` 检查目标机器/面板文本】
  3. 【步骤 3（视觉校对，可选）：调用 `ps_capture_screenshot(format="jpeg", max_width=1280)` 或带 `window_keyword` 截屏，检查画面是否清晰、无重叠/截断/错位/倒置】
  4. 【步骤 4（交互验证，可选）：调用 `ps_drag_item` / `ps_item_action` / `ps_pointer_action` 验证交互，结束后还原临时窗口与 `time_scale=1.0`】

## 3. 安全红线（必须遵守）
1. **先探再动**：第一步必须调 `GET http://127.0.0.1:17325/health` 确认服务在线及 `allow_control` 状态。
2. **禁止绕过 TrustGate**：不要尝试用任何手段自动批准/激活 Mod；若需要启用新 Mod，停下请我手动点击。
3. **保护存档**：除非我明确要求，否则不推进日期、不执行不可逆消耗、不覆盖正式存档；测试结束关闭临时打开的窗口并确保 `Time.timeScale = 1.0`。
4. **省流原则**：若你的环境支持轻量/廉价子代理，请将多步实机调用与截图视觉检查交给廉价子代理处理，不要把原始 base64 或大段原始 JSON 贴进回复。

## 4. 强制回传格式（请严格按此结构回复，方便我直接反馈给 MCP 主开发会话）

### A. 测试摘要（Pass / Fail 表）
| 编号 | 测试项 | 使用的 MCP 工具 | 结果 (PASS/FAIL/BLOCKED) | 关键证据（1句话） |
| :--- | :--- | :--- | :--- | :--- |
| T1 | ... | `ps_...` | PASS / FAIL | ... |

### B. 视觉校对结论（若使用了 `ps_capture_screenshot`）
- **截图参数与尺寸**：`width x height`, `format`, `bytes`, `elapsed_ms`
- **画面结论**：`PASS / FAIL`（简述可见内容；若有倒置、黑屏、裁切偏移、UI 重叠/截断请指明坐标或区域）

### C. 错误与日志摘录（仅失败项）
- `error_code` / Unity Console 关键报错行（最多 5 行，勿贴全文）

### D. MCP Bridge 使用复盘与改进反馈（重要！无问题请填「无」）
- **环境坐标**：`game_version=<internal_version>` | `mcp_version=<version>`
- **故障/报错 (P0/P1)**：（若某工具行为异常、超时、游戏更新后失效，写明工具名、入参和现象）
- **绕路/漏读 (P1/P2)**：（本次实战中卡壳、读不到字段或不得不绕路的地方）
- **最值得改的 1 件事**：（1 句话建议；主开发会话将据此归档至 `docs/MCP_RETRO_LOG.md`）
```

---

## 使用提示（给制作人）
1. 每次跨 Agent 实战测试前，复制上面代码块并填好 **第 1、2 节的【】内容** 即可直接发出。
2. 对方 Agent 执行完毕后，直接把它的 **A/B/C/D 回传块** 粘贴回本主开发会话，主模型即可直接定位根因并迭代下一版 `ps_mcp_bridge`。
