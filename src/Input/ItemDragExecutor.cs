using System;
using System.Collections;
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
            int splitCount)
        {
            if (slotX.HasValue != slotY.HasValue)
            {
                ctx.Fail("INVALID_PARAMS", "Provide both slot_x and slot_y together, or omit both.");
                yield break;
            }

            GameItem targetItem = GameGraphLookup.FindItemByUniqueId(itemUniqueId, out Vector2 startPos);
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
                    try { targetInv = RenderHandler.RaycastFindParentElement<GameInventory>(endPos, null); }
                    catch { }
                }
                if (targetInv == null)
                {
                    targetInv = FindInventoryContainingScreenPoint(endPos);
                }
            }
            else if (targetInv != null && slotX.HasValue && slotY.HasValue)
            {
                if (!TryResolveInventorySlotPoint(targetInv, slotX.Value, slotY.Value, out Vector2 pt))
                {
                    ctx.Fail("TARGET_INVENTORY_NOT_VISIBLE", "Target inventory is not currently rendered on screen; omit slot_x/slot_y to auto-place.");
                    yield break;
                }
                endPos = pt;
                hasExplicitScreenPos = true;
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
                    candidateShape = targetItem.modifiedShape.Clone();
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
            else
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
                if (!ActionGuard.QueryActionQueueBusy()) break;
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
                    if (UiRectHelper.TryGetScreenBounds(rt, out float minX, out float minY, out float maxX, out float maxY, fallbackToChildren: true))
                    {
                        if (screenPos.x >= minX && screenPos.x <= maxX && screenPos.y >= minY && screenPos.y <= maxY)
                            return inv;
                    }
                }
            }
            return null;
        }

        private static bool TryResolveInventorySlotPoint(GameInventory inv, int slotX, int slotY, out Vector2 point)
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
                    if (!UiRectHelper.TryGetScreenBounds(rt, out float minX, out float minY, out float maxX, out float maxY, fallbackToChildren: true))
                        return false;

                    float cellSize = 48f;
                    try
                    {
                        if (UISettings.current != null && UISettings.current.gridSize > 0)
                            cellSize = UISettings.current.gridSize;
                    }
                    catch { }

                    Canvas c = rt.GetComponentInParent<Canvas>();
                    Canvas rc = c != null ? c.rootCanvas : null;
                    if (rc != null && rc.scaleFactor > 0.1f)
                        cellSize *= rc.scaleFactor;

                    float px = Mathf.Clamp(minX + (slotX + 0.5f) * cellSize, minX + 8f, maxX - 8f);
                    float py = Mathf.Clamp(maxY - (slotY + 0.5f) * cellSize, minY + 8f, maxY - 8f);
                    point = new Vector2(px, py);
                    return true;
                }
            }
            return false;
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
    }
}
