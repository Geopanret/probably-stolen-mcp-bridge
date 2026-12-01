using System;
using System.Collections;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using ProbablyStolen.MCP.Config;
using ProbablyStolen.MCP.Core;
using ProbablyStolen.MCP.Input;
using UnityEngine;

namespace ProbablyStolen.MCP.Tools
{
    /// <summary>
    /// Layer 2 & 3 POST control tools, all gated by AllowControl and executed
    /// through ActionGuard's 5 safety guardrails.
    /// </summary>
    public static class ControlInputTools
    {
        public static void Register(
            string modId,
            RuntimeRefStore refs,
            ActionGuard guard,
            McpModConfig config)
        {
            Func<float> defaultDragDuration = () => config != null ? config.DragDurationSeconds : 0.25f;

            // 1. ps_pointer_action
            McpToolRegistry.RegisterAsyncTool(
                modId: modId,
                name: "ps_pointer_action",
                description: "Click, double-click, hold, or hover any Interactable or UI element via Unity EventSystem / Interactable pipeline.",
                inputSchemaJson: "{"
                    + "\"type\":\"object\","
                    + "\"properties\":{"
                    + "\"ref_id\":{\"type\":\"string\",\"description\":\"Target ref_id from ps_query_ui or ps_query_interactables.\"},"
                    + "\"x\":{\"type\":\"number\",\"description\":\"Screen X coordinate if ref_id is omitted.\"},"
                    + "\"y\":{\"type\":\"number\",\"description\":\"Screen Y coordinate if ref_id is omitted.\"},"
                    + "\"mode\":{\"type\":\"string\",\"enum\":[\"click\",\"double_click\",\"hold\",\"hover\"],\"default\":\"click\"},"
                    + "\"hold_seconds\":{\"type\":\"number\",\"description\":\"Hold duration in seconds when mode='hold' (default 0.6).\"}"
                    + "},"
                    + "\"additionalProperties\":false"
                    + "}",
                isWriteAction: true,
                asyncHandler: (args, complete) =>
                {
                    string refId = args.Value<string>("ref_id");
                    float? x = args.Value<float?>("x");
                    float? y = args.Value<float?>("y");
                    string mode = args.Value<string>("mode") ?? "click";
                    float holdSec = args.Value<float?>("hold_seconds") ?? 0.6f;

                    guard.ExecuteCoroutine(
                        "ps_pointer_action",
                        timeoutOverrideSeconds: null,
                        routineFactory: ctx => UiEventExecutor.ExecutePointerAction(ctx, refs, refId, x, y, mode, holdSec),
                        complete: complete);
                });

            // 2. ps_drag_item
            McpToolRegistry.RegisterAsyncTool(
                modId: modId,
                name: "ps_drag_item",
                description: "Smoothly drag a GameItem through VirtualInputBridge and native ItemMouseDragHandler (supports flip/rotation, scroll split, ESC abort, and atomic rollback).",
                inputSchemaJson: "{"
                    + "\"type\":\"object\","
                    + "\"properties\":{"
                    + "\"item_unique_id\":{\"type\":\"integer\",\"description\":\"GameItem.uniqueId to pick up and drag.\"},"
                    + "\"target_inventory_ref\":{\"type\":\"string\",\"description\":\"Target inventory ref_id from ps_list_inventories.\"},"
                    + "\"slot_x\":{\"type\":\"integer\",\"description\":\"Optional target grid column inside target_inventory_ref.\"},"
                    + "\"slot_y\":{\"type\":\"integer\",\"description\":\"Optional target grid row inside target_inventory_ref.\"},"
                    + "\"screen_x\":{\"type\":\"number\",\"description\":\"Explicit screen X drop coordinate (alternative to target_inventory_ref).\"},"
                    + "\"screen_y\":{\"type\":\"number\",\"description\":\"Explicit screen Y drop coordinate (alternative to target_inventory_ref).\"},"
                    + "\"flip_count\":{\"type\":\"integer\",\"description\":\"Optional number of flips/rotations during drag (0-4).\",\"default\":0},"
                    + "\"split_count\":{\"type\":\"integer\",\"description\":\"Optional scroll delta for stack splitting during drag.\",\"default\":0},"
                    + "\"duration\":{\"type\":\"number\",\"description\":\"Drag animation duration in seconds (0.05-1.5).\"}"
                    + "},"
                    + "\"required\":[\"item_unique_id\"],"
                    + "\"additionalProperties\":false"
                    + "}",
                isWriteAction: true,
                asyncHandler: (args, complete) =>
                {
                    int? itemId = args.Value<int?>("item_unique_id");
                    if (!itemId.HasValue)
                    {
                        complete(new JObject { ["ok"] = false, ["error_code"] = "INVALID_PARAMS", ["message"] = "item_unique_id is required." }, true);
                        return;
                    }

                    string targetInvRef = args.Value<string>("target_inventory_ref");
                    int? slotX = args.Value<int?>("slot_x");
                    int? slotY = args.Value<int?>("slot_y");
                    float? screenX = args.Value<float?>("screen_x");
                    float? screenY = args.Value<float?>("screen_y");
                    int flipCount = args.Value<int?>("flip_count") ?? 0;
                    int splitCount = args.Value<int?>("split_count") ?? 0;
                    float duration = args.Value<float?>("duration") ?? defaultDragDuration();

                    guard.ExecuteCoroutine(
                        "ps_drag_item",
                        timeoutOverrideSeconds: null,
                        routineFactory: ctx => ItemDragExecutor.Execute(
                            ctx, refs, itemId.Value, targetInvRef, slotX, slotY, screenX, screenY, flipCount, splitCount, duration),
                        complete: complete);
                });

            // 3. ps_drag_ui
            McpToolRegistry.RegisterAsyncTool(
                modId: modId,
                name: "ps_drag_ui",
                description: "Smoothly drag any UIDragHandler window or UGUI slider via PointerEventData (beginDrag -> drag -> endDrag).",
                inputSchemaJson: "{"
                    + "\"type\":\"object\","
                    + "\"properties\":{"
                    + "\"ref_id\":{\"type\":\"string\",\"description\":\"Target UI ref_id from ps_query_ui.\"},"
                    + "\"dx\":{\"type\":\"number\",\"description\":\"Relative X offset in screen pixels.\"},"
                    + "\"dy\":{\"type\":\"number\",\"description\":\"Relative Y offset in screen pixels.\"},"
                    + "\"to_x\":{\"type\":\"number\",\"description\":\"Absolute target screen X coordinate.\"},"
                    + "\"to_y\":{\"type\":\"number\",\"description\":\"Absolute target screen Y coordinate.\"},"
                    + "\"duration\":{\"type\":\"number\",\"description\":\"Drag animation duration in seconds (0.05-1.5).\"}"
                    + "},"
                    + "\"required\":[\"ref_id\"],"
                    + "\"additionalProperties\":false"
                    + "}",
                isWriteAction: true,
                asyncHandler: (args, complete) =>
                {
                    string refId = args.Value<string>("ref_id");
                    float? dx = args.Value<float?>("dx");
                    float? dy = args.Value<float?>("dy");
                    float? toX = args.Value<float?>("to_x");
                    float? toY = args.Value<float?>("to_y");
                    float duration = args.Value<float?>("duration") ?? defaultDragDuration();

                    guard.ExecuteCoroutine(
                        "ps_drag_ui",
                        timeoutOverrideSeconds: null,
                        routineFactory: ctx => UiEventExecutor.ExecuteUiDrag(ctx, refs, refId, dx, dy, toX, toY, duration),
                        complete: complete);
                });

            // 4. ps_input_text
            McpToolRegistry.RegisterAsyncTool(
                modId: modId,
                name: "ps_input_text",
                description: "Write text into a TMP_InputField or legacy InputField and trigger onValueChanged / optional onEndEdit.",
                inputSchemaJson: "{"
                    + "\"type\":\"object\","
                    + "\"properties\":{"
                    + "\"ref_id\":{\"type\":\"string\",\"description\":\"Target input field ref_id from ps_query_ui.\"},"
                    + "\"text\":{\"type\":\"string\",\"description\":\"Text content to assign.\"},"
                    + "\"submit\":{\"type\":\"boolean\",\"description\":\"Invoke onEndEdit/onSubmit after setting text (default true).\",\"default\":true}"
                    + "},"
                    + "\"required\":[\"ref_id\",\"text\"],"
                    + "\"additionalProperties\":false"
                    + "}",
                isWriteAction: true,
                asyncHandler: (args, complete) =>
                {
                    string refId = args.Value<string>("ref_id");
                    string text = args.Value<string>("text") ?? string.Empty;
                    bool submit = args.Value<bool?>("submit") ?? true;

                    guard.ExecuteSync(
                        "ps_input_text",
                        ctx => UiEventExecutor.ExecuteInputText(ctx, refs, refId, text, submit),
                        complete);
                });

            // 5. ps_press_key
            McpToolRegistry.RegisterAsyncTool(
                modId: modId,
                name: "ps_press_key",
                description: "Simulate a single virtual key press/hold through VirtualInputBridge into InputActionManager.",
                inputSchemaJson: "{"
                    + "\"type\":\"object\","
                    + "\"properties\":{"
                    + "\"key_code\":{\"type\":\"string\",\"description\":\"Unity KeyCode name (e.g. 'Space', 'R', 'E', 'Return', 'Tab').\"},"
                    + "\"hold_seconds\":{\"type\":\"number\",\"description\":\"Optional hold duration in seconds (default 0.05).\",\"default\":0.05}"
                    + "},"
                    + "\"required\":[\"key_code\"],"
                    + "\"additionalProperties\":false"
                    + "}",
                isWriteAction: true,
                asyncHandler: (args, complete) =>
                {
                    string keyName = args.Value<string>("key_code");
                    float holdSec = args.Value<float?>("hold_seconds") ?? 0.05f;

                    if (string.IsNullOrWhiteSpace(keyName) || !Enum.TryParse(keyName.Trim(), true, out KeyCode parsedKey))
                    {
                        complete(new JObject { ["ok"] = false, ["error_code"] = "INVALID_KEY_CODE", ["message"] = "Unknown Unity KeyCode: " + keyName }, true);
                        return;
                    }

                    guard.ExecuteCoroutine(
                        "ps_press_key",
                        timeoutOverrideSeconds: null,
                        routineFactory: ctx => ExecutePressKey(ctx, parsedKey, holdSec),
                        complete: complete);
                });

            // 6. ps_item_action
            McpToolRegistry.RegisterAsyncTool(
                modId: modId,
                name: "ps_item_action",
                description: "Invoke an official GameItem action (activate/toggle/configure/open_content/close_content/double_click/examine) through the game's native handlers.",
                inputSchemaJson: "{"
                    + "\"type\":\"object\","
                    + "\"properties\":{"
                    + "\"unique_id\":{\"type\":\"integer\",\"description\":\"GameItem.uniqueId.\"},"
                    + "\"action\":{\"type\":\"string\",\"enum\":[\"activate\",\"toggle\",\"configure\",\"open_content\",\"close_content\",\"double_click\",\"examine\"],\"description\":\"Official item action to run.\"}"
                    + "},"
                    + "\"required\":[\"unique_id\",\"action\"],"
                    + "\"additionalProperties\":false"
                    + "}",
                isWriteAction: true,
                asyncHandler: (args, complete) =>
                {
                    int? uniqueId = args.Value<int?>("unique_id");
                    string action = (args.Value<string>("action") ?? string.Empty).Trim().ToLowerInvariant();
                    if (!uniqueId.HasValue || string.IsNullOrEmpty(action))
                    {
                        complete(new JObject { ["ok"] = false, ["error_code"] = "INVALID_PARAMS", ["message"] = "unique_id and action are required." }, true);
                        return;
                    }

                    guard.ExecuteSync(
                        "ps_item_action",
                        ctx => ExecuteItemAction(ctx, uniqueId.Value, action),
                        complete);
                });

            // 7. ps_wait_idle
            McpToolRegistry.RegisterAsyncTool(
                modId: modId,
                name: "ps_wait_idle",
                description: "Wait until ActionQueue and active drag states become idle, then return latest state hint and event delta.",
                inputSchemaJson: "{"
                    + "\"type\":\"object\","
                    + "\"properties\":{"
                    + "\"timeout_ms\":{\"type\":\"integer\",\"description\":\"Maximum wait time in milliseconds (100-15000, default 3000).\",\"default\":3000}"
                    + "},"
                    + "\"additionalProperties\":false"
                    + "}",
                isWriteAction: true,
                asyncHandler: (args, complete) =>
                {
                    int timeoutMs = args.Value<int?>("timeout_ms") ?? 3000;
                    float timeoutSec = Mathf.Clamp(timeoutMs / 1000f, 0.1f, 15.0f);

                    guard.ExecuteCoroutine(
                        "ps_wait_idle",
                        timeoutOverrideSeconds: timeoutSec,
                        routineFactory: ctx => ExecuteWaitIdle(ctx),
                        complete: complete);
                });

            // 8. ps_set_time_scale
            McpToolRegistry.RegisterAsyncTool(
                modId: modId,
                name: "ps_set_time_scale",
                description: "Pause or adjust game Time.timeScale (clamped safely to 0.0 - 2.0).",
                inputSchemaJson: "{"
                    + "\"type\":\"object\","
                    + "\"properties\":{"
                    + "\"scale\":{\"type\":\"number\",\"description\":\"Target Time.timeScale between 0.0 and 2.0.\"}"
                    + "},"
                    + "\"required\":[\"scale\"],"
                    + "\"additionalProperties\":false"
                    + "}",
                isWriteAction: true,
                asyncHandler: (args, complete) =>
                {
                    float? scale = args.Value<float?>("scale");
                    if (!scale.HasValue || float.IsNaN(scale.Value) || float.IsInfinity(scale.Value))
                    {
                        complete(new JObject { ["ok"] = false, ["error_code"] = "INVALID_PARAMS", ["message"] = "Valid numeric scale (0.0-2.0) is required." }, true);
                        return;
                    }

                    float clamped = scale.Value < 0f ? 0f : (scale.Value > 2.0f ? 2.0f : scale.Value);
                    guard.ExecuteSync(
                        "ps_set_time_scale",
                        ctx =>
                        {
                            float previous = 1.0f;
                            try
                            {
                                previous = ReadAndSetTimeScale(clamped);
                            }
                            catch (Exception ex)
                            {
                                ctx.Fail("RUNTIME_UNAVAILABLE", "Time.timeScale unavailable in current runtime: " + ex.Message);
                                return false;
                            }

                            ctx.Details = new JObject
                            {
                                ["previous_scale"] = previous,
                                ["new_scale"] = clamped
                            };
                            return true;
                        },
                        complete);
                });

            // 9. ps_quit_game (native Application.Quit — zero Process.Start, 100% ModScanner compliant)
            McpToolRegistry.RegisterAsyncTool(
                modId: modId,
                name: "ps_quit_game",
                description: "Gracefully request the game to exit via Unity Application.Quit() (requires AllowControl=true).",
                inputSchemaJson: "{\"type\":\"object\",\"properties\":{},\"additionalProperties\":false}",
                isWriteAction: true,
                asyncHandler: (args, complete) =>
                {
                    guard.ExecuteSync(
                        "ps_quit_game",
                        ctx =>
                        {
                            try
                            {
                                RequestApplicationQuit();
                            }
                            catch (Exception ex)
                            {
                                ctx.Fail("RUNTIME_UNAVAILABLE", "Application.Quit unavailable in current runtime: " + ex.Message);
                                return false;
                            }
                            ctx.Details = new JObject { ["quit_requested"] = true };
                            return true;
                        },
                        complete);
                });
        }

        private static void RequestApplicationQuit()
        {
            Application.Quit();
        }

        private static float ReadAndSetTimeScale(float target)
        {
            float prev = Time.timeScale;
            Time.timeScale = target;
            return prev;
        }

        private static IEnumerator ExecutePressKey(ActionExecutionContext ctx, KeyCode key, float holdSeconds)
        {
            ctx.Rollback = () => VirtualInputBridge.Release();

            Vector3 curPos = UnityEngine.Input.mousePosition;
            VirtualInputBridge.Acquire(curPos);
            VirtualInputBridge.PressKey(key);
            yield return null;

            float hold = Mathf.Clamp(holdSeconds, 0.02f, Math.Min(3.0f, ctx.TimeoutSeconds));
            float elapsed = 0f;
            while (elapsed < hold)
            {
                elapsed += Time.unscaledDeltaTime;
                yield return null;
            }

            VirtualInputBridge.ReleaseKey(key);
            yield return null;
            VirtualInputBridge.Release();

            ctx.Details = new JObject
            {
                ["key_code"] = key.ToString(),
                ["hold_seconds"] = Math.Round(hold, 3)
            };
        }

        private static IEnumerator ExecuteWaitIdle(ActionExecutionContext ctx)
        {
            int frames = 0;
            while (true)
            {
                bool busy = false;
                try
                {
                    ActionQueue q = ActionQueue.current;
                    if (q != null && (q.HasNext() || ModReflect.Get<bool>(q, "locked")))
                        busy = true;
                }
                catch { }

                try
                {
                    if (UIDragHandler.isDraggingAnyUI) busy = true;
                    ItemMouseDragHandler drag = VirtualInputBridge.FindItemDragHandler();
                    if (drag != null && drag.IsDraggingItem) busy = true;
                }
                catch { }

                if (!busy) break;
                frames++;
                yield return null;
            }

            ctx.Details = new JObject { ["waited_frames"] = frames };
        }

        private static bool ExecuteItemAction(ActionExecutionContext ctx, int uniqueId, string action)
        {
            GameItem item = FindGameItem(uniqueId);
            if (item == null)
            {
                ctx.Fail("ITEM_NOT_FOUND", "GameItem not found for unique_id=" + uniqueId);
                return false;
            }

            switch (action)
            {
                case "activate":
                    if (!item.CanActivateSlotItem())
                    {
                        ctx.Fail("ACTION_NOT_ALLOWED", "GameItem.CanActivateSlotItem() returned false for unique_id=" + uniqueId);
                        return false;
                    }
                    item.ActivateSlotItem();
                    break;

                case "toggle":
                    if (!item.CanToggleSlotItem())
                    {
                        ctx.Fail("ACTION_NOT_ALLOWED", "GameItem.CanToggleSlotItem() returned false for unique_id=" + uniqueId);
                        return false;
                    }
                    item.ToggleSlotItem();
                    break;

                case "configure":
                    if (!item.CanConfigureSlotItem())
                    {
                        ctx.Fail("ACTION_NOT_ALLOWED", "GameItem.CanConfigureSlotItem() returned false for unique_id=" + uniqueId);
                        return false;
                    }
                    item.ConfigureSlotItem();
                    break;

                case "open_content":
                case "double_click":
                    {
                        ItemMouseDoubleClickHandler dc = ItemMouseDoubleClickHandler.current;
                        if (dc == null)
                        {
                            ctx.Fail("HANDLER_UNAVAILABLE", "ItemMouseDoubleClickHandler.current is null.");
                            return false;
                        }
                        Vector2 pos = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
                        if (action == "double_click")
                            ModReflect.Call(dc, "DoubleClickAction", new object[] { item, pos });
                        else
                            ModReflect.Call(dc, "OpenContentAction", new object[] { item, pos });
                    }
                    break;

                case "examine":
                    {
                        ItemMouseDoubleClickHandler dc = ItemMouseDoubleClickHandler.current;
                        if (dc == null)
                        {
                            ctx.Fail("HANDLER_UNAVAILABLE", "ItemMouseDoubleClickHandler.current is null.");
                            return false;
                        }
                        Vector2 pos = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
                        ModReflect.Call(dc, "OpenExamineAction", new object[] { item, pos });
                    }
                    break;

                case "close_content":
                    {
                        object cw = ModReflect.Get(item, "contentWindow");
                        if (cw != null)
                            ModReflect.Call(cw, "Hide");
                    }
                    break;

                default:
                    ctx.Fail("INVALID_ACTION", "Unsupported item action: " + action);
                    return false;
            }

            ctx.Details = new JObject
            {
                ["unique_id"] = uniqueId,
                ["item_name"] = item.name ?? string.Empty,
                ["item_action"] = action
            };
            return true;
        }

        private static GameItem FindGameItem(int uniqueId)
        {
            var visited = new HashSet<object>();
            var queue = new Queue<object>();

            TreeNodeRender[] renders = UnityEngine.Object.FindObjectsOfType<TreeNodeRender>();
            for (int i = 0; i < renders.Length; i++)
            {
                TreeNodeRender r = renders[i];
                if (r == null) continue;
                object elem = null;
                try { elem = ModReflect.Get(r, "element"); } catch { }
                if (elem != null) queue.Enqueue(elem);
            }

            GameMaster gm = GameMaster.current;
            GameItem rootShip = gm != null && gm.shipManager != null ? gm.shipManager.ship : null;
            if (rootShip != null) queue.Enqueue(rootShip);

            while (queue.Count > 0)
            {
                object cur = queue.Dequeue();
                if (cur == null || !visited.Add(cur)) continue;

                if (cur is GameItem item)
                {
                    if (item.uniqueId == uniqueId) return item;

                    if (item.child != null && item.child.child != null)
                        queue.Enqueue(item.child.child);
                    if (item.children != null)
                    {
                        for (int i = 0; i < item.children.Count; i++)
                            queue.Enqueue(item.children[i]);
                    }
                    try
                    {
                        object cw = ModReflect.Get(item, "contentWindow");
                        if (cw != null)
                        {
                            object linked = ModReflect.Get(cw, "linkedContainerStorage");
                            if (linked is IEnumerable linkedEnum)
                            {
                                foreach (object st in linkedEnum) queue.Enqueue(st);
                            }
                            object childElem = ModReflect.Get(cw, "childElement");
                            if (childElem != null) queue.Enqueue(childElem);
                        }
                    }
                    catch { }
                }
                else if (cur is GameInventory inv)
                {
                    if (inv.childItems != null)
                    {
                        for (int i = 0; i < inv.childItems.Count; i++)
                            queue.Enqueue(inv.childItems[i]);
                    }
                    if (inv.children != null)
                    {
                        for (int i = 0; i < inv.children.Count; i++)
                            queue.Enqueue(inv.children[i]);
                    }
                }
                else if (cur is GraphNodeStorage storage)
                {
                    if (storage.children != null)
                    {
                        for (int i = 0; i < storage.children.Count; i++)
                            queue.Enqueue(storage.children[i]);
                    }
                }
            }

            return null;
        }
    }
}
