using System;
using System.Collections;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using ProbablyStolen.MCP.Core;
using UnityEngine;

namespace ProbablyStolen.MCP.Input
{
    /// <summary>
    /// Deterministic item mover/drag executor routed through the game's official
    /// GameInventory.TryInventorySlot / TryFindOneValidInventorySlot + SlotMarker.TryAcceptOnce API.
    /// Respects MayRemove, MaxNumRemove, IsInsertLocked, IsRemoveLocked, GridShape bounds,
    /// stacking, splitting, and rotation — with zero dependency on physical mouse button state.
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
            GameItem targetItem = FindGameItem(itemUniqueId, out Vector2 startPos);
            if (targetItem == null)
            {
                ctx.Fail("ITEM_NOT_FOUND", "Could not locate GameItem for item_unique_id=" + itemUniqueId);
                yield break;
            }

            if (!targetItem.MayRemove())
            {
                ctx.Fail("ITEM_NOT_REMOVABLE", "GameItem.MayRemove() returned false for item_unique_id=" + itemUniqueId);
                yield break;
            }

            int maxRemove = targetItem.MaxNumRemove();
            if (maxRemove < 1)
            {
                ctx.Fail("ITEM_NOT_REMOVABLE", "GameItem.MaxNumRemove() returned " + maxRemove + " for item_unique_id=" + itemUniqueId);
                yield break;
            }

            // Resolve target inventory (either via target_inventory_ref or screen-space raycast)
            GameInventory targetInv = null;
            Vector2 endPos = Vector2.zero;
            bool hasExplicitScreenPos = screenX.HasValue && screenY.HasValue;

            if (!string.IsNullOrWhiteSpace(targetInventoryRef))
            {
                if (!refs.TryResolve(targetInventoryRef, out targetInv) || targetInv == null)
                {
                    ctx.Fail("TARGET_INVENTORY_NOT_FOUND", "Could not resolve target_inventory_ref=" + targetInventoryRef);
                    yield break;
                }
            }

            if (hasExplicitScreenPos)
            {
                endPos = new Vector2(screenX.Value, screenY.Value);
                if (targetInv == null)
                {
                    try
                    {
                        targetInv = RenderHandler.RaycastFindParentElement<GameInventory>(endPos, null);
                    }
                    catch { }
                }
                if (targetInv == null)
                {
                    // Fallback: check if (screenX, screenY) lies inside any visible inventory rect
                    targetInv = FindInventoryContainingScreenPoint(endPos);
                }
            }
            else if (targetInv != null && slotX.HasValue && slotY.HasValue)
            {
                if (TryResolveInventoryTargetPoint(targetInv, slotX, slotY, out Vector2 pt))
                {
                    endPos = pt;
                    hasExplicitScreenPos = true;
                }
            }

            if (targetInv == null)
            {
                ctx.Fail("TARGET_INVENTORY_NOT_FOUND", "Provide target_inventory_ref or {screen_x, screen_y} over a visible inventory.");
                yield break;
            }

            if (targetInv.IsInsertLocked())
            {
                ctx.Fail("TARGET_INSERT_LOCKED", "Target inventory is insert-locked: " + (targetInv.identifier ?? targetInv.GetType().Name));
                yield break;
            }

            int slotBefore = GetSlotIndex(targetItem);
            string invBefore = targetItem.parentInventory != null
                ? (targetItem.parentInventory.identifier ?? targetItem.parentInventory.GetType().Name)
                : string.Empty;
            GetGridOffset(targetItem, out int gridBeforeX, out int gridBeforeY);

            int requested = splitCount > 0 ? Math.Min(splitCount, maxRemove) : maxRemove;

            // Prepare candidate GridShape (with optional flips/rotations)
            GridShape candidateShape = null;
            try
            {
                if (targetItem.modifiedShape != null)
                {
                    candidateShape = targetItem.modifiedShape.Clone();
                }
            }
            catch { }

            if (flipCount > 0 && candidateShape != null)
            {
                try
                {
                    var builder = new GridShapeBuilder();
                    builder.Set(candidateShape);
                    int flips = Math.Min(flipCount, 4);
                    for (int f = 0; f < flips; f++)
                    {
                        ModReflect.Call(builder, "RotateCW");
                    }
                    candidateShape = builder.Build();
                }
                catch { }
            }

            // Resolve SlotMarker through official GameInventory API
            SlotMarker slot = null;
            string resolveMethod = string.Empty;

            if (hasExplicitScreenPos)
            {
                try
                {
                    slot = targetInv.TryInventorySlot(targetItem, requested, endPos, candidateShape, targetItem.modifiedState);
                    resolveMethod = "TryInventorySlot(screenPos)";
                }
                catch { }
            }

            if ((slot == null || slot.numTransfer <= 0) && !hasExplicitScreenPos && !slotX.HasValue && !slotY.HasValue)
            {
                try
                {
                    slot = targetInv.TryFindOneValidInventorySlot(targetItem);
                    resolveMethod = "TryFindOneValidInventorySlot";
                }
                catch { }
            }

            if (slot == null || slot.numTransfer <= 0)
            {
                ctx.Fail("NO_VALID_SLOT", "Target inventory cannot accept item at requested location (method=" + resolveMethod
                    + ", target_inv=" + (targetInv.identifier ?? targetInv.GetType().Name)
                    + ", to=" + Math.Round(endPos.x, 1) + "," + Math.Round(endPos.y, 1) + ").");
                yield break;
            }

            int transferred = 0;
            try
            {
                transferred = slot.TryAcceptOnce(requested);
            }
            catch (Exception ex)
            {
                ctx.Fail("TRANSFER_FAILED", "SlotMarker.TryAcceptOnce threw: " + ex.Message);
                yield break;
            }

            // Allow one frame for Unity/PixelWindow render refresh & ActionQueue settle
            yield return null;
            float settleStart = Time.unscaledTime;
            while (Time.unscaledTime - settleStart < 0.5f)
            {
                if (!IsQueueBusy()) break;
                yield return null;
            }

            int slotAfter = GetSlotIndex(targetItem);
            string invAfter = targetItem.parentInventory != null
                ? (targetItem.parentInventory.identifier ?? targetItem.parentInventory.GetType().Name)
                : string.Empty;
            GetGridOffset(targetItem, out int gridAfterX, out int gridAfterY);

            bool moved = transferred > 0
                && (slotBefore != slotAfter
                    || !string.Equals(invBefore, invAfter, StringComparison.Ordinal)
                    || gridBeforeX != gridAfterX
                    || gridBeforeY != gridAfterY
                    || splitCount > 0);

            ctx.Details = new JObject
            {
                ["item_unique_id"] = itemUniqueId,
                ["engaged_drag"] = transferred > 0,
                ["resolve_method"] = resolveMethod,
                ["requested"] = requested,
                ["transferred"] = transferred,
                ["from"] = new JObject { ["x"] = Math.Round(startPos.x, 1), ["y"] = Math.Round(startPos.y, 1) },
                ["to"] = new JObject { ["x"] = Math.Round(endPos.x, 1), ["y"] = Math.Round(endPos.y, 1) },
                ["slot_index_before"] = slotBefore,
                ["slot_index_after"] = slotAfter,
                ["grid_before"] = new JObject { ["x"] = gridBeforeX, ["y"] = gridBeforeY },
                ["grid_after"] = new JObject { ["x"] = gridAfterX, ["y"] = gridAfterY },
                ["inventory_before"] = invBefore,
                ["inventory_after"] = invAfter,
                ["moved"] = moved,
                ["flip_count"] = flipCount,
                ["split_count"] = splitCount
            };
        }

        private static GameItem FindGameItem(int uniqueId, out Vector2 center)
        {
            center = Vector2.zero;
            var visited = new HashSet<object>();
            var queue = new Queue<object>();

            TreeNodeRender[] renders = UnityEngine.Object.FindObjectsOfType<TreeNodeRender>();
            for (int i = 0; i < renders.Length; i++)
            {
                TreeNodeRender r = renders[i];
                if (r == null) continue;

                object elem = null;
                try { elem = ModReflect.Get(r, "element"); } catch { }
                if (elem is GameItem gi && gi.uniqueId == uniqueId)
                {
                    TreeNodeRender preferred = r;
                    try
                    {
                        if (ModReflect.Get(gi, "background") is TreeNodeRender bg && bg != null && bg.gameObject.activeInHierarchy)
                            preferred = bg;
                        else if (ModReflect.Get(gi, "inner") is TreeNodeRender inner && inner != null && inner.gameObject.activeInHierarchy)
                            preferred = inner;
                    }
                    catch { }

                    RectTransform rt = preferred.rectTransform != null ? preferred.rectTransform : (preferred.transform as RectTransform);
                    TryGetRectCenter(rt, out center);
                    return gi;
                }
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
                    if (item.child != null && item.child.child != null) queue.Enqueue(item.child.child);
                    if (item.children != null)
                    {
                        for (int i = 0; i < item.children.Count; i++) queue.Enqueue(item.children[i]);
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
                        for (int i = 0; i < inv.childItems.Count; i++) queue.Enqueue(inv.childItems[i]);
                    }
                    if (inv.children != null)
                    {
                        for (int i = 0; i < inv.children.Count; i++) queue.Enqueue(inv.children[i]);
                    }
                }
                else if (cur is GraphNodeStorage storage)
                {
                    if (storage.children != null)
                    {
                        for (int i = 0; i < storage.children.Count; i++) queue.Enqueue(storage.children[i]);
                    }
                }
            }

            return null;
        }

        private static GameInventory FindInventoryContainingScreenPoint(Vector2 screenPos)
        {
            TreeNodeRender[] renders = UnityEngine.Object.FindObjectsOfType<TreeNodeRender>();
            for (int i = 0; i < renders.Length; i++)
            {
                TreeNodeRender r = renders[i];
                if (r == null || !r.isActiveAndEnabled || !r.gameObject.activeInHierarchy) continue;

                object elem = null;
                try { elem = ModReflect.Get(r, "element"); } catch { }
                if (elem is GameInventory inv)
                {
                    RectTransform rt = r.rectTransform != null ? r.rectTransform : (r.transform as RectTransform);
                    if (TryGetRectBounds(rt, out float minX, out float minY, out float maxX, out float maxY))
                    {
                        if (screenPos.x >= minX && screenPos.x <= maxX && screenPos.y >= minY && screenPos.y <= maxY)
                            return inv;
                    }
                }
            }
            return null;
        }

        private static bool TryResolveInventoryTargetPoint(GameInventory inv, int? slotX, int? slotY, out Vector2 point)
        {
            point = Vector2.zero;
            if (inv == null) return false;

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
                        float cellSize = 48f;
                        try
                        {
                            if (UISettings.current != null && UISettings.current.gridSize > 0)
                                cellSize = UISettings.current.gridSize;
                        }
                        catch { }

                        // Scale cell size if canvas has scaleFactor
                        Canvas c = rt.GetComponentInParent<Canvas>();
                        Canvas rc = c != null ? c.rootCanvas : null;
                        if (rc != null && rc.scaleFactor > 0.1f)
                            cellSize *= rc.scaleFactor;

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
            Canvas rootCanvas = canvas != null ? canvas.rootCanvas : null;
            Camera uiCam = null;
            if (rootCanvas != null && rootCanvas.renderMode != RenderMode.ScreenSpaceOverlay)
                uiCam = rootCanvas.worldCamera != null ? rootCanvas.worldCamera : Camera.main;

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
                float sw = Screen.width > 0 ? Screen.width : 1920f;
                float sh = Screen.height > 0 ? Screen.height : 1080f;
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
                    float rw = rMaxX - rMinX;
                    float rh = rMaxY - rMinY;
                    if (rw > 4f && rh > 4f && rw <= sw && rh <= sh && rMaxX > 0f && rMinX < sw && rMaxY > 0f && rMinY < sh)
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

        private static void GetGridOffset(GameItem item, out int x, out int y)
        {
            x = -1;
            y = -1;
            if (item == null || item.modifiedShape == null) return;
            try
            {
                x = item.modifiedShape.minX;
                y = item.modifiedShape.minY;
            }
            catch { }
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
