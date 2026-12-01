using System;
using System.Collections;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using ProbablyStolen.MCP.Core;
using UnityEngine;

namespace ProbablyStolen.MCP.Tools
{
    public static class InventoryTools
    {
        public static void Register(string modId, RuntimeRefStore refs)
        {
            McpToolRegistry.RegisterTool(
                modId: modId,
                name: "ps_list_inventories",
                description: "List active game inventories (containers, shelves, machines, ship storage) with ref_id, lock states, optional screen bounds, and stored item summaries.",
                inputSchemaJson: "{"
                    + "\"type\":\"object\","
                    + "\"properties\":{"
                    + "\"only_visible\":{\"type\":\"boolean\",\"description\":\"Only return inventories currently rendered on screen (default true). Set false to also traverse ship/store containers.\",\"default\":true}"
                    + "},"
                    + "\"additionalProperties\":false"
                    + "}",
                isWriteAction: false,
                handler: args => ListInventories(refs, args));

            McpToolRegistry.RegisterTool(
                modId: modId,
                name: "ps_get_item",
                description: "Get complete details of a GameItem by unique_id (or ref_id), including identifier, name, count, value, TagSystem tags, and available official action flags.",
                inputSchemaJson: "{"
                    + "\"type\":\"object\","
                    + "\"properties\":{"
                    + "\"unique_id\":{\"type\":\"integer\",\"description\":\"GameItem.uniqueId to look up.\"},"
                    + "\"ref_id\":{\"type\":\"string\",\"description\":\"Optional RuntimeRefStore ref_id if already resolved.\"}"
                    + "},"
                    + "\"additionalProperties\":false"
                    + "}",
                isWriteAction: false,
                handler: args => GetItem(refs, args));
        }

        private static JObject ListInventories(RuntimeRefStore refs, JObject args)
        {
            bool onlyVisible = args == null || (args.Value<bool?>("only_visible") ?? true);
            var list = new JArray();

            try
            {
                CollectInventories(refs, onlyVisible, list);
            }
            catch (Exception ex)
            {
                return new JObject
                {
                    ["ok"] = true,
                    ["only_visible"] = onlyVisible,
                    ["count"] = list.Count,
                    ["note"] = "Inventory scan unavailable in current runtime: " + ex.Message,
                    ["inventories"] = list
                };
            }

            return new JObject
            {
                ["ok"] = true,
                ["only_visible"] = onlyVisible,
                ["count"] = list.Count,
                ["inventories"] = list
            };
        }

        private static void CollectInventories(RuntimeRefStore refs, bool onlyVisible, JArray output)
        {
            var seen = new HashSet<GameInventory>();
            var visibleRenderMap = new Dictionary<GameInventory, RectTransform>();

            // 1. Discover currently rendered inventories via active TreeNodeRender components
            TreeNodeRender[] renders = UnityEngine.Object.FindObjectsOfType<TreeNodeRender>();
            for (int i = 0; i < renders.Length; i++)
            {
                TreeNodeRender r = renders[i];
                if (r == null || !r.isActiveAndEnabled || !r.gameObject.activeInHierarchy)
                    continue;

                object elem = null;
                try { elem = ModReflect.Get(r, "element"); } catch { }
                if (elem is GameInventory inv && !seen.Contains(inv))
                {
                    seen.Add(inv);
                    visibleRenderMap[inv] = r.rectTransform != null ? r.rectTransform : (r.transform as RectTransform);
                    output.Add(SerializeInventory(refs, inv, visible: true, visibleRenderMap[inv]));
                }
            }

            if (onlyVisible) return;

            // 2. Traverse ALL discovered visible inventories' child items + ShipManager.ship storage tree
            var visitedNodes = new HashSet<object>();
            var queue = new Queue<object>();

            foreach (GameInventory vInv in seen)
            {
                if (vInv != null) queue.Enqueue(vInv);
            }

            GameMaster gm = GameMaster.current;
            GameItem rootShip = gm != null && gm.shipManager != null ? gm.shipManager.ship : null;
            if (rootShip != null) queue.Enqueue(rootShip);

            while (queue.Count > 0 && output.Count < 128)
            {
                object cur = queue.Dequeue();
                if (cur == null || !visitedNodes.Add(cur)) continue;

                if (cur is GameInventory inv)
                {
                    if (seen.Add(inv))
                    {
                        output.Add(SerializeInventory(refs, inv, visible: false, rect: null));
                    }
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
                else if (cur is GameItem item)
                {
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
                else if (cur is GraphNodeStorage storage)
                {
                    if (storage.children != null)
                    {
                        for (int i = 0; i < storage.children.Count; i++)
                            queue.Enqueue(storage.children[i]);
                    }
                }
            }
        }

        private static JObject SerializeInventory(RuntimeRefStore refs, GameInventory inv, bool visible, RectTransform rect)
        {
            GameItem parentItem = null;
            try { parentItem = inv.GetParentItem(); } catch { }

            int slotCount = 0;
            try
            {
                if (inv.dict != null) slotCount = inv.dict.Count;
            }
            catch { }

            var itemsArr = new JArray();
            if (inv.childItems != null)
            {
                for (int i = 0; i < inv.childItems.Count; i++)
                {
                    GameItem item = inv.childItems[i];
                    if (item == null) continue;

                    int slotIdx = -1;
                    try
                    {
                        SlotMarker sm = inv.GetItemInventorySlot(item);
                        if (sm != null) slotIdx = sm.index;
                    }
                    catch { }

                    itemsArr.Add(new JObject
                    {
                        ["ref_id"] = refs.Register(item, "item"),
                        ["unique_id"] = item.uniqueId,
                        ["identifier"] = item.identifier ?? string.Empty,
                        ["name"] = item.name ?? string.Empty,
                        ["unit_count"] = item.unitCount,
                        ["unit_value"] = item.unitValue,
                        ["slot_index"] = slotIdx
                    });
                }
            }

            bool insertLocked = false;
            bool removeLocked = false;
            try { insertLocked = inv.IsInsertLocked(); } catch { }
            try { removeLocked = inv.IsRemoveLocked(); } catch { }

            var obj = new JObject
            {
                ["ref_id"] = refs.Register(inv, "inv"),
                ["identifier"] = inv.identifier ?? string.Empty,
                ["visible"] = visible,
                ["insert_locked"] = insertLocked,
                ["remove_locked"] = removeLocked,
                ["slot_count"] = slotCount,
                ["item_count"] = itemsArr.Count,
                ["items"] = itemsArr
            };

            if (parentItem != null)
            {
                obj["parent_item_unique_id"] = parentItem.uniqueId;
                obj["parent_item_name"] = parentItem.name ?? string.Empty;
                obj["parent_item_identifier"] = parentItem.identifier ?? string.Empty;
            }

            if (rect != null)
            {
                AppendRectBounds(rect, obj);
            }

            return obj;
        }

        private static JObject GetItem(RuntimeRefStore refs, JObject args)
        {
            int? uniqueId = args != null ? args.Value<int?>("unique_id") : null;
            string refId = args != null ? args.Value<string>("ref_id") : null;

            if (!uniqueId.HasValue && string.IsNullOrWhiteSpace(refId))
            {
                return new JObject
                {
                    ["ok"] = false,
                    ["error_code"] = "INVALID_PARAMS",
                    ["message"] = "Provide either unique_id (integer) or ref_id (string)."
                };
            }

            GameItem found = null;
            if (!string.IsNullOrWhiteSpace(refId) && refs.TryResolve(refId, out GameItem resolved))
            {
                found = resolved;
            }

            if (found == null && uniqueId.HasValue)
            {
                try
                {
                    found = FindItemByUniqueId(uniqueId.Value);
                }
                catch (Exception ex)
                {
                    return new JObject
                    {
                        ["ok"] = false,
                        ["error_code"] = "RUNTIME_UNAVAILABLE",
                        ["message"] = "Item lookup unavailable in current runtime: " + ex.Message
                    };
                }
            }

            if (found == null)
            {
                return new JObject
                {
                    ["ok"] = false,
                    ["error_code"] = "ITEM_NOT_FOUND",
                    ["message"] = "GameItem not found for the requested identifier."
                };
            }

            return SerializeItemFull(refs, found);
        }

        private static GameItem FindItemByUniqueId(int uniqueId)
        {
            var visited = new HashSet<object>();
            var queue = new Queue<object>();

            // 1. Seed from active TreeNodeRender items/inventories (fastest for on-screen items)
            TreeNodeRender[] renders = UnityEngine.Object.FindObjectsOfType<TreeNodeRender>();
            for (int i = 0; i < renders.Length; i++)
            {
                TreeNodeRender r = renders[i];
                if (r == null) continue;
                object elem = null;
                try { elem = ModReflect.Get(r, "element"); } catch { }
                if (elem is GameItem directItem && directItem.uniqueId == uniqueId)
                    return directItem;
                if (elem != null) queue.Enqueue(elem);
            }

            // 2. Seed from PlayerStore negotiated item
            if (PlayerStore.HasInstance && PlayerStore.Instance != null)
            {
                GameItem neg = PlayerStore.Instance.currentNegociatedItem;
                if (neg != null)
                {
                    if (neg.uniqueId == uniqueId) return neg;
                    queue.Enqueue(neg);
                }
            }

            // 3. Seed from ShipManager.ship and traverse full nested container graph (including closed contentWindows)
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
                            if (linked is System.Collections.IEnumerable linkedEnum)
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

        private static JObject SerializeItemFull(RuntimeRefStore refs, GameItem item)
        {
            var obj = new JObject
            {
                ["ok"] = true,
                ["ref_id"] = refs.Register(item, "item"),
                ["unique_id"] = item.uniqueId,
                ["identifier"] = item.identifier ?? string.Empty,
                ["identifier_name"] = item.identifierName ?? string.Empty,
                ["name"] = item.name ?? string.Empty,
                ["short_description"] = item.shortDescription ?? string.Empty,
                ["unit_count"] = item.unitCount,
                ["unit_value"] = item.unitValue,
                ["unit_base_value"] = item.unitBaseValue,
                ["custom_text"] = item.customText ?? string.Empty
            };

            if (item.parentInventory != null)
            {
                obj["parent_inventory_ref"] = refs.Register(item.parentInventory, "inv");
                obj["parent_inventory_id"] = item.parentInventory.identifier ?? string.Empty;
                try
                {
                    SlotMarker sm = item.parentInventory.GetItemInventorySlot(item);
                    if (sm != null) obj["slot_index"] = sm.index;
                }
                catch { }
            }

            obj["state_tags"] = ReadTags(item.state);
            obj["modified_state_tags"] = ReadTags(item.modifiedState);

            var typesArr = new JArray();
            if (item.itemTypes != null)
            {
                for (int i = 0; i < item.itemTypes.Count; i++)
                    typesArr.Add(item.itemTypes[i].ToString());
            }
            obj["item_types"] = typesArr;

            var featuresArr = new JArray();
            if (item.itemFeatures != null)
            {
                for (int i = 0; i < item.itemFeatures.Count; i++)
                    featuresArr.Add(item.itemFeatures[i].ToString());
            }
            obj["item_features"] = featuresArr;

            obj["actions"] = new JObject
            {
                ["may_activate"] = SafeBool(() => item.MayActivateSlotItem()),
                ["can_activate"] = SafeBool(() => item.CanActivateSlotItem()),
                ["may_toggle"] = SafeBool(() => item.MayToggleSlotItem()),
                ["can_toggle"] = SafeBool(() => item.CanToggleSlotItem()),
                ["may_configure"] = SafeBool(() => item.MayConfigureSlotItem()),
                ["can_configure"] = SafeBool(() => item.CanConfigureSlotItem()),
                ["may_select"] = SafeBool(() => item.MaySelectSlotItem()),
                ["can_select"] = SafeBool(() => item.CanSelectSlotItem()),
                ["may_remove"] = SafeBool(() => item.MayRemove())
            };

            return obj;
        }

        private static JArray ReadTags(TagSystem tags)
        {
            var arr = new JArray();
            if (tags == null || tags.dict == null) return arr;
            foreach (var kv in tags.dict)
            {
                if (tags.IsTag(kv.Key))
                {
                    arr.Add(kv.Key);
                    if (arr.Count >= 64) break;
                }
            }
            return arr;
        }

        private static bool SafeBool(Func<bool> fn)
        {
            try { return fn(); } catch { return false; }
        }

        private static void AppendRectBounds(RectTransform rt, JObject entry)
        {
            Canvas canvas = rt.GetComponentInParent<Canvas>();
            Canvas rootCanvas = canvas != null ? canvas.rootCanvas : null;
            Camera uiCam = null;
            if (rootCanvas != null && rootCanvas.renderMode != RenderMode.ScreenSpaceOverlay)
            {
                uiCam = rootCanvas.worldCamera != null ? rootCanvas.worldCamera : Camera.main;
            }

            Vector3[] corners = new Vector3[4];
            float minX = float.MaxValue, minY = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue;

            rt.GetWorldCorners(corners);
            for (int i = 0; i < 4; i++)
            {
                Vector2 sp = RectTransformUtility.WorldToScreenPoint(uiCam, corners[i]);
                if (sp.x < minX) minX = sp.x;
                if (sp.y < minY) minY = sp.y;
                if (sp.x > maxX) maxX = sp.x;
                if (sp.y > maxY) maxY = sp.y;
            }

            // If inventory pivot RectTransform has zero size, union active child RectTransforms (slots/cells)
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
                    float rw = rMaxX - rMinX;
                    float rh = rMaxY - rMinY;
                    float sw = Screen.width > 0 ? Screen.width : 1920f;
                    float sh = Screen.height > 0 ? Screen.height : 1080f;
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

            entry["rect"] = new JObject
            {
                ["x"] = (float)Math.Round(minX, 1),
                ["y"] = (float)Math.Round(minY, 1),
                ["w"] = (float)Math.Round(maxX - minX, 1),
                ["h"] = (float)Math.Round(maxY - minY, 1)
            };
        }
    }
}
