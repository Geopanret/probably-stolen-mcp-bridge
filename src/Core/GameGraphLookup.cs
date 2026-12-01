using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace ProbablyStolen.MCP.Core
{
    /// <summary>
    /// Unified BFS lookup across active TreeNodeRenders, PlayerStore.currentNegociatedItem,
    /// and ShipManager.ship (penetrating nested containers and closed contentWindows).
    /// </summary>
    internal static class GameGraphLookup
    {
        public static GameItem FindItemByUniqueId(int uniqueId)
        {
            return FindItemByUniqueId(uniqueId, out _);
        }

        public static GameItem FindItemByUniqueId(int uniqueId, out Vector2 screenCenter)
        {
            screenCenter = Vector2.zero;
            var visited = new HashSet<object>();
            var queue = new Queue<object>();

            // 1. Seed from active TreeNodeRenders (fastest for on-screen items + captures visual center)
            TreeNodeRender[] renders = UnityEngine.Object.FindObjectsOfType<TreeNodeRender>();
            for (int i = 0; i < renders.Length; i++)
            {
                TreeNodeRender r = renders[i];
                if (r == null) continue;

                object elem = null;
                try { elem = ModReflect.Get(r, "element"); } catch { }
                if (elem is GameItem directItem && directItem.uniqueId == uniqueId)
                {
                    TryResolveItemCenter(directItem, r, out screenCenter);
                    return directItem;
                }
                if (elem != null) queue.Enqueue(elem);
            }

            // 2. Seed from PlayerStore negotiated item
            try
            {
                if (PlayerStore.HasInstance && PlayerStore.Instance != null)
                {
                    GameItem neg = PlayerStore.Instance.currentNegociatedItem;
                    if (neg != null)
                    {
                        if (neg.uniqueId == uniqueId) return neg;
                        queue.Enqueue(neg);
                    }
                }
            }
            catch { }

            // 3. Seed from ShipManager.ship root and traverse full nested container graph
            GameMaster gm = GameMaster.current;
            GameItem rootShip = gm != null && gm.shipManager != null ? gm.shipManager.ship : null;
            if (rootShip != null) queue.Enqueue(rootShip);

            while (queue.Count > 0)
            {
                object cur = queue.Dequeue();
                if (cur == null || !visited.Add(cur)) continue;

                if (cur is GameItem item && item.uniqueId == uniqueId)
                    return item;

                EnqueueChildren(cur, queue);
            }

            return null;
        }

        public static void EnqueueChildren(object node, Queue<object> queue)
        {
            if (node == null || queue == null) return;

            if (node is GameItem item)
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
            else if (node is GameInventory inv)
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
            else if (node is GraphNodeStorage storage)
            {
                if (storage.children != null)
                {
                    for (int i = 0; i < storage.children.Count; i++)
                        queue.Enqueue(storage.children[i]);
                }
            }
        }

        private static void TryResolveItemCenter(GameItem item, TreeNodeRender fallbackRender, out Vector2 center)
        {
            center = Vector2.zero;
            TreeNodeRender preferred = fallbackRender;
            try
            {
                if (ModReflect.Get(item, "background") is TreeNodeRender bg && bg != null && bg.gameObject.activeInHierarchy)
                    preferred = bg;
                else if (ModReflect.Get(item, "inner") is TreeNodeRender inner && inner != null && inner.gameObject.activeInHierarchy)
                    preferred = inner;
            }
            catch { }

            if (preferred == null) return;
            RectTransform rt = preferred.rectTransform != null ? preferred.rectTransform : (preferred.transform as RectTransform);
            UiRectHelper.TryGetScreenCenter(rt, out center, fallbackToChildren: true);
        }
    }
}
