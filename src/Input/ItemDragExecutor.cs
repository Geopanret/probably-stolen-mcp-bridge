using System;
using System.Collections;
using Newtonsoft.Json.Linq;
using ProbablyStolen.MCP.Core;
using UnityEngine;

namespace ProbablyStolen.MCP.Input
{
    /// <summary>
    /// Coroutine-driven item drag executor that routes through VirtualInputBridge
    /// and the game's native ItemMouseDragHandler (supporting rotation, scroll split,
    /// snap highlights, and atomic AbortDrag rollback on ESC or timeout).
    /// </summary>
    public static class ItemDragExecutor
    {
        public static IEnumerator Execute(
            ActionExecutionContext ctx,
            RuntimeRefStore refs,
            int itemUniqueId,
            string targetInventoryRef,
            int? slotX,
            int? slotY,
            float? screenX,
            float? screenY,
            int flipCount,
            int splitCount,
            float durationSeconds)
        {
            ItemMouseDragHandler dragHandler = VirtualInputBridge.FindItemDragHandler();
            if (dragHandler == null)
            {
                ctx.Fail("DRAG_HANDLER_UNAVAILABLE", "ItemMouseDragHandler is not active in the current scene.");
                yield break;
            }

            if (!TryFindItemRender(itemUniqueId, out TreeNodeRender itemRender, out GameItem targetItem, out Vector2 startPos))
            {
                ctx.Fail("ITEM_NOT_VISIBLE", "Could not locate an active rendered TreeNodeRender for item unique_id=" + itemUniqueId);
                yield break;
            }

            Vector2 endPos;
            if (screenX.HasValue && screenY.HasValue)
            {
                endPos = new Vector2(screenX.Value, screenY.Value);
            }
            else if (!string.IsNullOrWhiteSpace(targetInventoryRef))
            {
                if (!TryResolveInventoryTargetPoint(refs, targetInventoryRef, slotX, slotY, out endPos))
                {
                    ctx.Fail("TARGET_INVENTORY_NOT_VISIBLE", "Could not resolve screen bounds for target_inventory_ref=" + targetInventoryRef);
                    yield break;
                }
            }
            else
            {
                ctx.Fail("INVALID_PARAMS", "Provide either {screen_x, screen_y} or target_inventory_ref.");
                yield break;
            }

            ctx.Rollback = () =>
            {
                VirtualInputBridge.AbortActiveItemDrag();
                VirtualInputBridge.Release();
            };

            float duration = Mathf.Clamp(durationSeconds, 0.05f, 1.5f);
            KeyCode dragKey = dragHandler.key != KeyCode.None ? dragHandler.key : KeyCode.Mouse0;

            int slotBefore = GetSlotIndex(targetItem);
            string invBefore = targetItem != null && targetItem.parentInventory != null
                ? (targetItem.parentInventory.identifier ?? string.Empty)
                : string.Empty;

            VirtualInputBridge.Acquire(new Vector3(startPos.x, startPos.y, 0f));

            // Prime ItemMouseHandler and ItemMouseDragHandler with exact target item
            try
            {
                ItemMouseHandler imh = ItemMouseHandler.current;
                if (imh != null && targetItem != null)
                {
                    ModReflect.Set(imh, "currentItem", targetItem);
                }
                if (targetItem != null)
                {
                    ModReflect.Set(dragHandler, "currentItem", targetItem);
                    ModReflect.Set(dragHandler, "lastMouseClickedPosition", new Vector3(startPos.x, startPos.y, 0f));
                    ModReflect.Set(dragHandler, "lastMouseClickedKey", dragKey);
                }
                if (itemRender != null && itemRender.gameObject != null)
                {
                    var es = UnityEngine.EventSystems.EventSystem.current;
                    var ped = new UnityEngine.EventSystems.PointerEventData(es) { position = startPos };
                    UnityEngine.EventSystems.ExecuteEvents.ExecuteHierarchy(
                        itemRender.gameObject, ped, UnityEngine.EventSystems.ExecuteEvents.pointerEnterHandler);
                }
            }
            catch { }

            yield return null;

            string dragDiag = string.Empty;
            // Engage official StartDrag
            if (!dragHandler.IsDraggingItem)
            {
                try { ModReflect.Call(dragHandler, "StartDrag"); }
                catch (Exception ex) { dragDiag = "StartDrag err: " + ex.Message; }
                yield return null;
            }
            bool engagedDrag = dragHandler.IsDraggingItem;
            if (!engagedDrag && string.IsNullOrEmpty(dragDiag))
            {
                bool mayRm = false;
                int maxRm = -1;
                try { mayRm = targetItem.MayRemove(); maxRm = targetItem.MaxNumRemove(); } catch { }
                dragDiag = "StartDrag did not engage (type=" + (targetItem != null ? targetItem.GetType().Name : "null")
                    + ", mayRemove=" + mayRm + ", maxRemove=" + maxRm + ")";
            }

            // Smooth interpolation over duration seconds, driving official Drag(delta) with virtual Input.mousePosition
            float elapsed = 0f;
            bool flipped = false;
            bool scrolled = false;
            Vector2 prevPos = startPos;

            while (elapsed < duration)
            {
                if (dragHandler.IsDraggingItem)
                {
                    bool targetDestroyed = false;
                    try { targetDestroyed = ModReflect.Call(dragHandler, "IsDragTargetDestroyed") is bool b && b; } catch { }
                    if (targetDestroyed)
                    {
                        ctx.Fail("TARGET_LOST", "Dragged item was destroyed mid-drag.");
                        yield break;
                    }
                }

                elapsed += Time.unscaledDeltaTime;
                float t = Mathf.Clamp01(elapsed / duration);
                float smoothT = t * t * (3f - 2f * t);
                Vector2 cur = Vector2.Lerp(startPos, endPos, smoothT);
                Vector3 delta = new Vector3(cur.x - prevPos.x, cur.y - prevPos.y, 0f);
                prevPos = cur;

                VirtualInputBridge.MoveTo(new Vector3(cur.x, cur.y, 0f));
                if (dragHandler.IsDraggingItem)
                {
                    try { ModReflect.Call(dragHandler, "Drag", new object[] { delta }); } catch { }
                }

                if (!flipped && flipCount > 0 && t >= 0.45f)
                {
                    flipped = true;
                    int flips = Math.Min(flipCount, 4);
                    for (int f = 0; f < flips; f++)
                    {
                        try { ModReflect.Call(dragHandler, "FlipHeldItem"); } catch { }
                    }
                }

                if (!scrolled && splitCount != 0 && t >= 0.55f)
                {
                    scrolled = true;
                    VirtualInputBridge.Scroll(new Vector2(0f, splitCount));
                }

                yield return null;
            }

            // Hold 1 frame on target for native grid snap highlight, then invoke official EndDrag(false)
            Vector3 finalDelta = new Vector3(endPos.x - prevPos.x, endPos.y - prevPos.y, 0f);
            VirtualInputBridge.MoveTo(new Vector3(endPos.x, endPos.y, 0f));
            if (dragHandler.IsDraggingItem)
            {
                try { ModReflect.Call(dragHandler, "Drag", new object[] { finalDelta }); } catch { }
            }
            yield return null;

            string hitInvAtDrop = string.Empty;
            int hitSlotAtDrop = -1;
            try
            {
                object li = ModReflect.Get(dragHandler, "lastInventory");
                if (li is GameInventory giDrop) hitInvAtDrop = giDrop.identifier ?? giDrop.GetType().Name;
                object ls = ModReflect.Get(dragHandler, "lastSlot");
                if (ls is SlotMarker smDrop) hitSlotAtDrop = smDrop.index;
            }
            catch { }

            if (dragHandler.IsDraggingItem)
            {
                try { ModReflect.Call(dragHandler, "EndDrag", new object[] { false }); } catch { }
            }
            yield return null;

            VirtualInputBridge.Release();

            // Wait briefly for ActionQueue to settle
            float settleStart = Time.unscaledTime;
            while (Time.unscaledTime - settleStart < 0.75f)
            {
                if (!IsQueueBusy()) break;
                yield return null;
            }

            int slotAfter = GetSlotIndex(targetItem);
            string invAfter = targetItem != null && targetItem.parentInventory != null
                ? (targetItem.parentInventory.identifier ?? string.Empty)
                : string.Empty;

            ctx.Details = new JObject
            {
                ["item_unique_id"] = itemUniqueId,
                ["engaged_drag"] = engagedDrag,
                ["drag_diag"] = dragDiag,
                ["hit_inventory_at_drop"] = hitInvAtDrop,
                ["hit_slot_at_drop"] = hitSlotAtDrop,
                ["from"] = new JObject { ["x"] = Math.Round(startPos.x, 1), ["y"] = Math.Round(startPos.y, 1) },
                ["to"] = new JObject { ["x"] = Math.Round(endPos.x, 1), ["y"] = Math.Round(endPos.y, 1) },
                ["slot_index_before"] = slotBefore,
                ["slot_index_after"] = slotAfter,
                ["inventory_before"] = invBefore,
                ["inventory_after"] = invAfter,
                ["moved"] = (slotBefore != slotAfter) || !string.Equals(invBefore, invAfter, StringComparison.Ordinal),
                ["flip_count"] = flipCount,
                ["split_count"] = splitCount
            };
        }

        private static bool TryFindItemRender(int uniqueId, out TreeNodeRender foundRender, out GameItem foundItem, out Vector2 center)
        {
            foundRender = null;
            foundItem = null;
            center = Vector2.zero;
            TreeNodeRender[] renders = UnityEngine.Object.FindObjectsOfType<TreeNodeRender>();
            for (int i = 0; i < renders.Length; i++)
            {
                TreeNodeRender r = renders[i];
                if (r == null || !r.isActiveAndEnabled || !r.gameObject.activeInHierarchy) continue;

                object elem = null;
                try { elem = ModReflect.Get(r, "element"); } catch { }
                if (elem is GameItem gi && gi.uniqueId == uniqueId)
                {
                    RectTransform rt = r.rectTransform != null ? r.rectTransform : (r.transform as RectTransform);
                    if (TryGetRectCenter(rt, out center))
                    {
                        foundRender = r;
                        foundItem = gi;
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool TryResolveInventoryTargetPoint(
            RuntimeRefStore refs,
            string targetInventoryRef,
            int? slotX,
            int? slotY,
            out Vector2 point)
        {
            point = Vector2.zero;
            if (!refs.TryResolve(targetInventoryRef, out GameInventory inv))
                return false;

            TreeNodeRender[] renders = UnityEngine.Object.FindObjectsOfType<TreeNodeRender>();
            for (int i = 0; i < renders.Length; i++)
            {
                TreeNodeRender r = renders[i];
                if (r == null || !r.isActiveAndEnabled || !r.gameObject.activeInHierarchy) continue;

                object elem = null;
                try { elem = ModReflect.Get(r, "element"); } catch { }
                if (ReferenceEquals(elem, inv))
                {
                    RectTransform rt = r.rectTransform != null ? r.rectTransform : (r.transform as RectTransform);
                    if (!TryGetRectBounds(rt, out float minX, out float minY, out float maxX, out float maxY))
                        return false;

                    if (slotX.HasValue && slotY.HasValue)
                    {
                        // Approximate cell center inside inventory rect (32-64px grid cell heuristic clamped inside bounds)
                        float cellSize = 48f;
                        float px = Mathf.Clamp(minX + (slotX.Value + 0.5f) * cellSize, minX + 8f, maxX - 8f);
                        float py = Mathf.Clamp(maxY - (slotY.Value + 0.5f) * cellSize, minY + 8f, maxY - 8f);
                        point = new Vector2(px, py);
                    }
                    else
                    {
                        point = new Vector2((minX + maxX) * 0.5f, (minY + maxY) * 0.5f);
                    }
                    return true;
                }
            }
            return false;
        }

        private static bool TryGetRectCenter(RectTransform rt, out Vector2 center)
        {
            center = Vector2.zero;
            if (!TryGetRectBounds(rt, out float minX, out float minY, out float maxX, out float maxY))
                return false;
            center = new Vector2((minX + maxX) * 0.5f, (minY + maxY) * 0.5f);
            return true;
        }

        private static bool TryGetRectBounds(RectTransform rt, out float minX, out float minY, out float maxX, out float maxY)
        {
            minX = minY = maxX = maxY = 0f;
            if (rt == null) return false;

            Canvas canvas = rt.GetComponentInParent<Canvas>();
            Camera uiCam = null;
            if (canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay)
                uiCam = canvas.worldCamera != null ? canvas.worldCamera : Camera.main;

            Vector3[] corners = new Vector3[4];
            rt.GetWorldCorners(corners);
            minX = float.MaxValue; minY = float.MaxValue;
            maxX = float.MinValue; maxY = float.MinValue;
            for (int i = 0; i < 4; i++)
            {
                Vector2 sp = RectTransformUtility.WorldToScreenPoint(uiCam, corners[i]);
                if (sp.x < minX) minX = sp.x;
                if (sp.y < minY) minY = sp.y;
                if (sp.x > maxX) maxX = sp.x;
                if (sp.y > maxY) maxY = sp.y;
            }

            if ((maxX - minX) <= 1f || (maxY - minY) <= 1f)
            {
                RectTransform[] childRects = rt.GetComponentsInChildren<RectTransform>(false);
                bool foundChild = false;
                float cMinX = float.MaxValue, cMinY = float.MaxValue;
                float cMaxX = float.MinValue, cMaxY = float.MinValue;
                for (int c = 0; c < childRects.Length; c++)
                {
                    RectTransform cr = childRects[c];
                    if (cr == null || cr == rt) continue;
                    cr.GetWorldCorners(corners);
                    float rMinX = float.MaxValue, rMinY = float.MaxValue, rMaxX = float.MinValue, rMaxY = float.MinValue;
                    for (int i = 0; i < 4; i++)
                    {
                        Vector2 sp = RectTransformUtility.WorldToScreenPoint(uiCam, corners[i]);
                        if (sp.x < rMinX) rMinX = sp.x;
                        if (sp.y < rMinY) rMinY = sp.y;
                        if (sp.x > rMaxX) rMaxX = sp.x;
                        if (sp.y > rMaxY) rMaxY = sp.y;
                    }
                    if ((rMaxX - rMinX) > 4f && (rMaxY - rMinY) > 4f)
                    {
                        foundChild = true;
                        if (rMinX < cMinX) cMinX = rMinX;
                        if (rMinY < cMinY) cMinY = rMinY;
                        if (rMaxX > cMaxX) cMaxX = rMaxX;
                        if (rMaxY > cMaxY) cMaxY = rMaxY;
                    }
                }
                if (foundChild)
                {
                    minX = cMinX; minY = cMinY; maxX = cMaxX; maxY = cMaxY;
                }
            }
            return true;
        }

        private static int GetSlotIndex(GameItem item)
        {
            if (item == null || item.parentInventory == null) return -1;
            try
            {
                SlotMarker sm = item.parentInventory.GetItemInventorySlot(item);
                return sm != null ? sm.index : -1;
            }
            catch { return -1; }
        }

        private static bool IsQueueBusy()
        {
            ActionQueue q = ActionQueue.current;
            if (q == null) return false;
            return q.HasNext() || ModReflect.Get<bool>(q, "locked");
        }
    }
}
