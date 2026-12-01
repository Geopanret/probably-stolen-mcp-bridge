using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using ProbablyStolen.MCP.Core;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ProbablyStolen.MCP.Tools
{
    public static class DiscoveryTools
    {
        public static void Register(string modId, RuntimeRefStore refs)
        {
            McpToolRegistry.RegisterTool(
                modId: modId,
                name: "ps_query_ui",
                description: "Discover active UI controls (Button, Toggle, Slider, TMP_InputField, Dropdown, UIDragHandler, InteractableUI) with stable ref_id, text, screen coordinates, and interactable status.",
                inputSchemaJson: "{"
                    + "\"type\":\"object\","
                    + "\"properties\":{"
                    + "\"keyword\":{\"type\":\"string\",\"description\":\"Optional case-insensitive substring filter matching name, text, type, or hierarchy path.\"},"
                    + "\"only_interactable\":{\"type\":\"boolean\",\"description\":\"Return only currently interactable/draggable controls (default true).\",\"default\":true},"
                    + "\"limit\":{\"type\":\"integer\",\"description\":\"Max items to return (1-200, default 50).\",\"default\":50}"
                    + "},"
                    + "\"additionalProperties\":false"
                    + "}",
                isWriteAction: false,
                handler: args => QueryUi(refs, args));

            McpToolRegistry.RegisterTool(
                modId: modId,
                name: "ps_query_interactables",
                description: "Discover active scene Interactable and InteractableUI objects with stable ref_id, availability flags, and screen-projected coordinates.",
                inputSchemaJson: "{"
                    + "\"type\":\"object\","
                    + "\"properties\":{"
                    + "\"keyword\":{\"type\":\"string\",\"description\":\"Optional case-insensitive substring filter matching object name or path.\"},"
                    + "\"only_available\":{\"type\":\"boolean\",\"description\":\"Return only currently available & controllable interactables (default false).\",\"default\":false},"
                    + "\"limit\":{\"type\":\"integer\",\"description\":\"Max items to return (1-200, default 50).\",\"default\":50}"
                    + "},"
                    + "\"additionalProperties\":false"
                    + "}",
                isWriteAction: false,
                handler: args => QueryInteractables(refs, args));

            McpToolRegistry.RegisterTool(
                modId: modId,
                name: "ps_read_window_tree",
                description: "Read actual live UI texts, titles, enabled/disabled buttons, and child entries from active windows or panels matching root_keyword (ideal for inspecting recipe/machine/config windows).",
                inputSchemaJson: "{"
                    + "\"type\":\"object\","
                    + "\"properties\":{"
                    + "\"root_keyword\":{\"type\":\"string\",\"description\":\"Optional case-insensitive substring to match a Canvas child or visible window name/text. If omitted, reads active top-level panels with visible text (topmost overlay/modal canvases prioritized first).\"},"
                    + "\"max_windows\":{\"type\":\"integer\",\"description\":\"Max windows to return (1-64, default 24).\",\"default\":24},"
                    + "\"max_texts\":{\"type\":\"integer\",\"description\":\"Max distinct text entries per window (default 80, max 200).\",\"default\":80},"
                    + "\"max_buttons\":{\"type\":\"integer\",\"description\":\"Max buttons per window (default 60, max 200).\",\"default\":60}"
                    + "},"
                    + "\"additionalProperties\":false"
                    + "}",
                isWriteAction: false,
                handler: args => ReadWindowTree(refs, args));
        }

        private static JObject QueryUi(RuntimeRefStore refs, JObject args)
        {
            string keyword = args != null ? (args.Value<string>("keyword") ?? string.Empty).Trim() : string.Empty;
            bool onlyInteractable = args == null || (args.Value<bool?>("only_interactable") ?? true);
            int limit = ClampLimit(args != null ? (args.Value<int?>("limit") ?? 50) : 50);

            var items = new JArray();
            int totalScanned = 0;

            try
            {
                ScanUiComponents(refs, keyword, onlyInteractable, limit, items, ref totalScanned);
            }
            catch (Exception ex)
            {
                return new JObject
                {
                    ["ok"] = true,
                    ["count"] = items.Count,
                    ["total_scanned"] = totalScanned,
                    ["note"] = "UI scan unavailable in current runtime: " + ex.Message,
                    ["items"] = items
                };
            }

            return new JObject
            {
                ["ok"] = true,
                ["count"] = items.Count,
                ["total_scanned"] = totalScanned,
                ["items"] = items
            };
        }

        private static void ScanUiComponents(
            RuntimeRefStore refs,
            string keyword,
            bool onlyInteractable,
            int limit,
            JArray items,
            ref int totalScanned)
        {
            var seenGameObjects = new HashSet<int>();

            // 1. Standard UGUI Selectables (Button, Toggle, Slider, TMP_InputField, Dropdown, etc.)
            Selectable[] selectables = UnityEngine.Object.FindObjectsOfType<Selectable>();
            for (int i = 0; i < selectables.Length; i++)
            {
                Selectable sel = selectables[i];
                if (sel == null || !sel.isActiveAndEnabled || !sel.gameObject.activeInHierarchy)
                    continue;

                totalScanned++;
                bool interactable = sel.IsInteractable();
                if (onlyInteractable && !interactable)
                    continue;

                string controlType = sel.GetType().Name;
                string labelText = ExtractUiText(sel.gameObject);
                string path = BuildHierarchyPath(sel.transform);

                if (!MatchesKeyword(keyword, sel.gameObject.name, labelText, controlType, path))
                    continue;

                seenGameObjects.Add(sel.gameObject.GetInstanceID());

                var entry = new JObject
                {
                    ["ref_id"] = refs.Register(sel, "ui"),
                    ["type"] = controlType,
                    ["name"] = sel.gameObject.name,
                    ["text"] = labelText,
                    ["path"] = path,
                    ["interactable"] = interactable
                };

                AppendControlValue(sel, entry);
                AppendRectScreenBounds(sel.transform as RectTransform, entry);

                items.Add(entry);
                if (items.Count >= limit) return;
            }

            // 2. Game UIDragHandler draggable windows/panels
            UIDragHandler[] draggables = UnityEngine.Object.FindObjectsOfType<UIDragHandler>();
            for (int i = 0; i < draggables.Length; i++)
            {
                UIDragHandler drag = draggables[i];
                if (drag == null || !drag.isActiveAndEnabled || !drag.gameObject.activeInHierarchy)
                    continue;
                if (seenGameObjects.Contains(drag.gameObject.GetInstanceID()))
                    continue;

                totalScanned++;
                bool canDrag = false;
                try { canDrag = drag.CanDrag(); } catch { canDrag = true; }
                if (onlyInteractable && !canDrag)
                    continue;

                string labelText = ExtractUiText(drag.gameObject);
                string path = BuildHierarchyPath(drag.transform);
                if (!MatchesKeyword(keyword, drag.gameObject.name, labelText, "UIDragHandler", path))
                    continue;

                seenGameObjects.Add(drag.gameObject.GetInstanceID());

                var entry = new JObject
                {
                    ["ref_id"] = refs.Register(drag, "drag"),
                    ["type"] = "UIDragHandler",
                    ["drag_id"] = drag.id ?? string.Empty,
                    ["name"] = drag.gameObject.name,
                    ["text"] = labelText,
                    ["path"] = path,
                    ["interactable"] = canDrag
                };
                AppendRectScreenBounds(drag.transform as RectTransform, entry);

                items.Add(entry);
                if (items.Count >= limit) return;
            }
        }

        private static JObject QueryInteractables(RuntimeRefStore refs, JObject args)
        {
            string keyword = args != null ? (args.Value<string>("keyword") ?? string.Empty).Trim() : string.Empty;
            bool onlyAvailable = args != null && (args.Value<bool?>("only_available") ?? false);
            int limit = ClampLimit(args != null ? (args.Value<int?>("limit") ?? 50) : 50);

            var items = new JArray();
            int totalScanned = 0;

            try
            {
                ScanInteractables(refs, keyword, onlyAvailable, limit, items, ref totalScanned);
            }
            catch (Exception ex)
            {
                return new JObject
                {
                    ["ok"] = true,
                    ["count"] = items.Count,
                    ["total_scanned"] = totalScanned,
                    ["note"] = "Interactable scan unavailable in current runtime: " + ex.Message,
                    ["items"] = items
                };
            }

            return new JObject
            {
                ["ok"] = true,
                ["count"] = items.Count,
                ["total_scanned"] = totalScanned,
                ["items"] = items
            };
        }

        private static void ScanInteractables(
            RuntimeRefStore refs,
            string keyword,
            bool onlyAvailable,
            int limit,
            JArray items,
            ref int totalScanned)
        {
            Camera cam = Camera.main;

            Interactable[] worldInteractables = UnityEngine.Object.FindObjectsOfType<Interactable>();
            for (int i = 0; i < worldInteractables.Length; i++)
            {
                Interactable inter = worldInteractables[i];
                if (inter == null || !inter.isActiveAndEnabled || !inter.gameObject.activeInHierarchy)
                    continue;

                totalScanned++;
                bool available = inter.isAvailable && inter.isControlable && !Interactable.isPaused;
                if (onlyAvailable && !available)
                    continue;

                string path = BuildHierarchyPath(inter.transform);
                string text = ExtractUiText(inter.gameObject);
                if (!MatchesKeyword(keyword, inter.gameObject.name, text, inter.GetType().Name, path))
                    continue;

                var entry = new JObject
                {
                    ["ref_id"] = refs.Register(inter, "int"),
                    ["kind"] = "Interactable",
                    ["type"] = inter.GetType().Name,
                    ["name"] = inter.gameObject.name,
                    ["text"] = text,
                    ["path"] = path,
                    ["is_available"] = inter.isAvailable,
                    ["is_controlable"] = inter.isControlable,
                    ["is_paused"] = Interactable.isPaused
                };

                if (inter.transform is RectTransform rt)
                {
                    AppendRectScreenBounds(rt, entry);
                }
                else if (cam != null)
                {
                    Vector3 sp = cam.WorldToScreenPoint(inter.transform.position);
                    entry["screen_x"] = (float)Math.Round(sp.x, 1);
                    entry["screen_y"] = (float)Math.Round(sp.y, 1);
                    entry["on_screen"] = sp.z > 0f && sp.x >= 0f && sp.x <= Screen.width && sp.y >= 0f && sp.y <= Screen.height;
                }

                items.Add(entry);
                if (items.Count >= limit) return;
            }

            InteractableUI[] uiInteractables = UnityEngine.Object.FindObjectsOfType<InteractableUI>();
            for (int i = 0; i < uiInteractables.Length; i++)
            {
                InteractableUI interUi = uiInteractables[i];
                if (interUi == null || !interUi.isActiveAndEnabled || !interUi.gameObject.activeInHierarchy)
                    continue;

                totalScanned++;
                string path = BuildHierarchyPath(interUi.transform);
                string text = ExtractUiText(interUi.gameObject);
                if (!MatchesKeyword(keyword, interUi.gameObject.name, text, interUi.GetType().Name, path))
                    continue;

                var entry = new JObject
                {
                    ["ref_id"] = refs.Register(interUi, "iui"),
                    ["kind"] = "InteractableUI",
                    ["type"] = interUi.GetType().Name,
                    ["name"] = interUi.gameObject.name,
                    ["text"] = text,
                    ["path"] = path,
                    ["is_available"] = true
                };
                AppendRectScreenBounds(interUi.transform as RectTransform, entry);

                items.Add(entry);
                if (items.Count >= limit) return;
            }
        }

        private static void AppendControlValue(Selectable sel, JObject entry)
        {
            if (sel is Toggle toggle)
            {
                entry["is_on"] = toggle.isOn;
            }
            else if (sel is Slider slider)
            {
                entry["value"] = slider.value;
                entry["min"] = slider.minValue;
                entry["max"] = slider.maxValue;
            }
            else if (sel is TMP_InputField tmpInput)
            {
                entry["input_text"] = tmpInput.text ?? string.Empty;
            }
            else if (sel is InputField legacyInput)
            {
                entry["input_text"] = legacyInput.text ?? string.Empty;
            }
            else if (sel is TMP_Dropdown tmpDropdown)
            {
                entry["selected_index"] = tmpDropdown.value;
                if (tmpDropdown.options != null && tmpDropdown.value >= 0 && tmpDropdown.value < tmpDropdown.options.Count)
                    entry["selected_text"] = tmpDropdown.options[tmpDropdown.value].text ?? string.Empty;
            }
        }

        private static void AppendRectScreenBounds(RectTransform rt, JObject entry)
        {
            if (rt == null) return;

            Canvas canvas = rt.GetComponentInParent<Canvas>();
            Canvas rootCanvas = canvas != null ? canvas.rootCanvas : null;
            Camera uiCam = null;
            if (rootCanvas != null && rootCanvas.renderMode != RenderMode.ScreenSpaceOverlay)
            {
                uiCam = rootCanvas.worldCamera != null ? rootCanvas.worldCamera : Camera.main;
            }

            Vector3[] corners = new Vector3[4];
            rt.GetWorldCorners(corners);

            float minX = float.MaxValue, minY = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue;
            for (int i = 0; i < 4; i++)
            {
                Vector2 sp = RectTransformUtility.WorldToScreenPoint(uiCam, corners[i]);
                if (sp.x < minX) minX = sp.x;
                if (sp.y < minY) minY = sp.y;
                if (sp.x > maxX) maxX = sp.x;
                if (sp.y > maxY) maxY = sp.y;
            }

            float width = maxX - minX;
            float height = maxY - minY;
            float cx = minX + width * 0.5f;
            float cy = minY + height * 0.5f;
            bool onScreen = cx >= 0f && cx <= Screen.width && cy >= 0f && cy <= Screen.height && width > 0.5f && height > 0.5f;

            entry["screen_x"] = (float)Math.Round(cx, 1);
            entry["screen_y"] = (float)Math.Round(cy, 1);
            entry["on_screen"] = onScreen;
            entry["rect"] = new JObject
            {
                ["x"] = (float)Math.Round(minX, 1),
                ["y"] = (float)Math.Round(minY, 1),
                ["w"] = (float)Math.Round(width, 1),
                ["h"] = (float)Math.Round(height, 1)
            };
        }

        private static string ExtractUiText(GameObject go)
        {
            if (go == null) return string.Empty;

            TMP_Text tmp = go.GetComponentInChildren<TMP_Text>(false);
            if (tmp != null && !string.IsNullOrWhiteSpace(tmp.text))
                return CleanText(tmp.text);

            Text legacy = go.GetComponentInChildren<Text>(false);
            if (legacy != null && !string.IsNullOrWhiteSpace(legacy.text))
                return CleanText(legacy.text);

            return string.Empty;
        }

        private static string CleanText(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            string cleaned = text.Replace("\r", " ").Replace("\n", " ").Trim();
            return cleaned.Length > 120 ? cleaned.Substring(0, 120) + "..." : cleaned;
        }

        private static string BuildHierarchyPath(Transform t)
        {
            if (t == null) return string.Empty;
            var parts = new List<string>(8);
            Transform cur = t;
            int depth = 0;
            while (cur != null && depth < 8)
            {
                parts.Add(cur.name);
                cur = cur.parent;
                depth++;
            }
            parts.Reverse();
            return string.Join("/", parts);
        }

        private static bool MatchesKeyword(string keyword, string name, string text, string type, string path)
        {
            if (string.IsNullOrEmpty(keyword)) return true;
            if (!string.IsNullOrEmpty(name) && name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (!string.IsNullOrEmpty(text) && text.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (!string.IsNullOrEmpty(type) && type.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (!string.IsNullOrEmpty(path) && path.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        private static JObject ReadWindowTree(RuntimeRefStore refs, JObject args)
        {
            string keyword = args != null ? (args.Value<string>("root_keyword") ?? string.Empty).Trim() : string.Empty;
            int maxWindows = args != null ? (args.Value<int?>("max_windows") ?? 24) : 24;
            if (maxWindows < 1) maxWindows = 1;
            if (maxWindows > 64) maxWindows = 64;
            int maxTexts = ClampLimit(args != null ? (args.Value<int?>("max_texts") ?? 80) : 80);
            int maxButtons = ClampLimit(args != null ? (args.Value<int?>("max_buttons") ?? 60) : 60);

            var windowsArr = new JArray();
            try
            {
                CollectWindowTrees(refs, keyword, maxWindows, maxTexts, maxButtons, windowsArr);
            }
            catch (Exception ex)
            {
                return new JObject
                {
                    ["ok"] = true,
                    ["count"] = windowsArr.Count,
                    ["note"] = "Window tree scan unavailable in current runtime: " + ex.Message,
                    ["windows"] = windowsArr
                };
            }

            return new JObject
            {
                ["ok"] = true,
                ["count"] = windowsArr.Count,
                ["windows"] = windowsArr
            };
        }

        private static void CollectWindowTrees(
            RuntimeRefStore refs,
            string keyword,
            int maxWindows,
            int maxTexts,
            int maxButtons,
            JArray output)
        {
            var roots = new List<Transform>();
            var seenRoots = new HashSet<int>();

            // 1. Prioritize top-level active Canvas children sorted by Canvas.sortingOrder descending
            //    and reverse sibling order (topmost overlay/modal/config panels appear first).
            Canvas[] canvases = UnityEngine.Object.FindObjectsOfType<Canvas>();
            Array.Sort(canvases, (a, b) =>
            {
                int oa = a != null ? a.sortingOrder : int.MinValue;
                int ob = b != null ? b.sortingOrder : int.MinValue;
                return ob.CompareTo(oa);
            });
            for (int c = 0; c < canvases.Length; c++)
            {
                Canvas canvas = canvases[c];
                if (canvas == null || !canvas.isActiveAndEnabled || !canvas.gameObject.activeInHierarchy)
                    continue;

                Transform ct = canvas.transform;
                for (int i = ct.childCount - 1; i >= 0; i--)
                {
                    Transform child = ct.GetChild(i);
                    if (child == null || !child.gameObject.activeInHierarchy) continue;
                    if (seenRoots.Add(child.gameObject.GetInstanceID()))
                        roots.Add(child);
                }
            }

            // 2. Include all active PixelWindows from WindowsHandler.current.visibleWindows (newest/topmost first)
            try
            {
                WindowsHandler wh = WindowsHandler.current;
                if (wh != null)
                {
                    object winsObj = ModReflect.Get(wh, "visibleWindows");
                    if (winsObj is System.Collections.IEnumerable winEnum)
                    {
                        var pixelRoots = new List<Transform>();
                        foreach (object w in winEnum)
                        {
                            if (w == null) continue;
                            object handlerObj = ModReflect.Get(w, "handler");
                            if (handlerObj is Component comp && comp != null && comp.gameObject != null && comp.gameObject.activeInHierarchy)
                            {
                                pixelRoots.Add(comp.transform);
                            }
                        }
                        for (int i = pixelRoots.Count - 1; i >= 0; i--)
                        {
                            Transform pr = pixelRoots[i];
                            if (seenRoots.Add(pr.gameObject.GetInstanceID()))
                                roots.Add(pr);
                        }
                    }
                }
            }
            catch { }

            for (int r = 0; r < roots.Count && output.Count < maxWindows; r++)
            {
                Transform root = roots[r];
                var texts = new JArray();
                var buttons = new JArray();
                string firstText = string.Empty;

                TMP_Text[] tmpTexts = root.GetComponentsInChildren<TMP_Text>(false);
                for (int i = 0; i < tmpTexts.Length && texts.Count < maxTexts; i++)
                {
                    TMP_Text t = tmpTexts[i];
                    if (t == null || !t.isActiveAndEnabled || !t.gameObject.activeInHierarchy) continue;
                    string val = CleanText(t.text);
                    if (string.IsNullOrEmpty(val)) continue;
                    if (string.IsNullOrEmpty(firstText)) firstText = val;
                    texts.Add(new JObject
                    {
                        ["node"] = t.gameObject.name,
                        ["text"] = val
                    });
                }

                var seenButtonGos = new HashSet<int>();
                Selectable[] sels = root.GetComponentsInChildren<Selectable>(false);
                for (int i = 0; i < sels.Length && buttons.Count < maxButtons; i++)
                {
                    Selectable sel = sels[i];
                    if (sel == null || !sel.isActiveAndEnabled || !sel.gameObject.activeInHierarchy) continue;
                    seenButtonGos.Add(sel.gameObject.GetInstanceID());
                    string label = ExtractUiText(sel.gameObject);
                    var bObj = new JObject
                    {
                        ["ref_id"] = refs.Register(sel, "ui"),
                        ["type"] = sel.GetType().Name,
                        ["name"] = sel.gameObject.name,
                        ["text"] = label,
                        ["interactable"] = sel.IsInteractable()
                    };
                    AppendRectScreenBounds(sel.transform as RectTransform, bObj);
                    buttons.Add(bObj);
                }

                // Also scan PixelWindow clickable TreeNodeRender nodes (SelectableElement / PushButtonElement / MultiEventHandler)
                TreeNodeRender[] renders = root.GetComponentsInChildren<TreeNodeRender>(false);
                for (int i = 0; i < renders.Length && buttons.Count < maxButtons; i++)
                {
                    TreeNodeRender tnr = renders[i];
                    if (tnr == null || !tnr.isActiveAndEnabled || !tnr.gameObject.activeInHierarchy) continue;
                    if (seenButtonGos.Contains(tnr.gameObject.GetInstanceID())) continue;

                    object elem = null;
                    try { elem = ModReflect.Get(tnr, "element"); } catch { }

                    if (elem is SelectableElement se)
                    {
                        if (se.isHidden) continue;
                        seenButtonGos.Add(tnr.gameObject.GetInstanceID());

                        string label = string.Empty;
                        try { label = ModReflect.Get<string>(se, "text") ?? string.Empty; } catch { }
                        if (string.IsNullOrEmpty(label)) label = ExtractUiText(tnr.gameObject);

                        string tooltip = string.Empty;
                        try { tooltip = ModReflect.Get<string>(se, "description") ?? string.Empty; } catch { }
                        if (string.IsNullOrEmpty(tooltip))
                        {
                            try
                            {
                                if (se.HasTooltip())
                                {
                                    object tt = se.GetTooltip();
                                    if (tt != null) tooltip = CleanText(tt.ToString());
                                }
                            }
                            catch { }
                        }

                        var bObj = new JObject
                        {
                            ["ref_id"] = refs.Register(tnr, "pbtn"),
                            ["type"] = se.GetType().Name,
                            ["name"] = tnr.gameObject.name,
                            ["text"] = CleanText(label),
                            ["interactable"] = !se.isDisabled,
                            ["is_selected"] = se.isSelected
                        };
                        if (!string.IsNullOrEmpty(tooltip))
                            bObj["tooltip"] = CleanText(tooltip);
                        AppendRectScreenBounds(tnr.rectTransform != null ? tnr.rectTransform : (tnr.transform as RectTransform), bObj);
                        buttons.Add(bObj);
                        continue;
                    }

                    if (elem is PushButtonElement pbe)
                    {
                        seenButtonGos.Add(tnr.gameObject.GetInstanceID());
                        string label = string.Empty;
                        try { label = ModReflect.Get<string>(pbe, "text") ?? string.Empty; } catch { }
                        if (string.IsNullOrEmpty(label)) label = ExtractUiText(tnr.gameObject);

                        bool locked = false;
                        bool down = false;
                        try { locked = ModReflect.Get<bool>(pbe, "isLocked"); } catch { }
                        try { down = pbe.IsDown(); } catch { }

                        var bObj = new JObject
                        {
                            ["ref_id"] = refs.Register(tnr, "pbtn"),
                            ["type"] = "PushButtonElement",
                            ["name"] = tnr.gameObject.name,
                            ["text"] = CleanText(label),
                            ["interactable"] = !locked,
                            ["is_down"] = down
                        };
                        AppendRectScreenBounds(tnr.rectTransform != null ? tnr.rectTransform : (tnr.transform as RectTransform), bObj);
                        buttons.Add(bObj);
                        continue;
                    }

                    if (tnr.eventHandler == null) continue;
                    MultiEventHandler meh = tnr.eventHandler;
                    bool hasClick = HasAnyCallbacks(meh, "mouseClickFunc")
                        || HasAnyCallbacks(meh, "mouseDownFunc")
                        || HasAnyCallbacks(meh, "mouseUpFunc")
                        || HasAnyCallbacks(meh, "mouseDoubleClickFunc");
                    if (!hasClick) continue;

                    seenButtonGos.Add(tnr.gameObject.GetInstanceID());
                    string mehLabel = ExtractUiText(tnr.gameObject);
                    var mehObj = new JObject
                    {
                        ["ref_id"] = refs.Register(tnr, "pbtn"),
                        ["type"] = "PixelButton",
                        ["name"] = tnr.gameObject.name,
                        ["text"] = mehLabel,
                        ["interactable"] = true
                    };
                    AppendRectScreenBounds(tnr.rectTransform != null ? tnr.rectTransform : (tnr.transform as RectTransform), mehObj);
                    buttons.Add(mehObj);
                }

                if (texts.Count == 0 && buttons.Count == 0) continue;

                if (!string.IsNullOrEmpty(keyword))
                {
                    bool matched = root.name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0
                        || firstText.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!matched)
                    {
                        for (int i = 0; i < texts.Count; i++)
                        {
                            string tx = texts[i]?["text"]?.ToString() ?? string.Empty;
                            if (tx.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0) { matched = true; break; }
                        }
                    }
                    if (!matched) continue;
                }

                output.Add(new JObject
                {
                    ["ref_id"] = refs.Register(root.gameObject, "win"),
                    ["name"] = root.name,
                    ["path"] = BuildHierarchyPath(root),
                    ["title_hint"] = firstText,
                    ["text_count"] = texts.Count,
                    ["button_count"] = buttons.Count,
                    ["texts"] = texts,
                    ["buttons"] = buttons
                });
            }
        }

        private static bool HasAnyCallbacks(object target, string fieldName)
        {
            try
            {
                object listObj = ModReflect.Get(target, fieldName);
                if (listObj is System.Collections.ICollection col)
                    return col.Count > 0;
            }
            catch { }
            return false;
        }

        private static int ClampLimit(int limit)
        {
            if (limit <= 0) return 50;
            if (limit > 200) return 200;
            return limit;
        }
    }
}
