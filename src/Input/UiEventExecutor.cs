using System;
using System.Collections;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using ProbablyStolen.MCP.Core;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ProbablyStolen.MCP.Input
{
    /// <summary>
    /// Executes UGUI PointerEventData flows (click/double_click/hold/hover/drag),
    /// Interactable actions, and TMP_InputField/InputField text input through Unity's native EventSystem.
    /// </summary>
    public static class UiEventExecutor
    {
        public static IEnumerator ExecutePointerAction(
            ActionExecutionContext ctx,
            RuntimeRefStore refs,
            string refId,
            float? x,
            float? y,
            string mode,
            float holdSeconds)
        {
            GameObject targetGo = null;
            Interactable interactable = null;
            Vector2 screenPos = Vector2.zero;

            if (!string.IsNullOrWhiteSpace(refId))
            {
                if (!refs.TryResolve(refId, out object resolved))
                {
                    ctx.Fail("REF_NOT_FOUND", "Could not resolve ref_id=" + refId);
                    yield break;
                }

                if (resolved is Component comp)
                {
                    if (comp == null || comp.gameObject == null || !comp.gameObject.activeInHierarchy)
                    {
                        ctx.Fail("TARGET_INACTIVE", "Target object is destroyed or inactive: " + refId);
                        yield break;
                    }
                    targetGo = comp.gameObject;
                    interactable = comp as Interactable ?? targetGo.GetComponent<Interactable>();
                    screenPos = ComputeScreenCenter(comp.transform);
                }
                else if (resolved is GameObject go)
                {
                    if (go == null || !go.activeInHierarchy)
                    {
                        ctx.Fail("TARGET_INACTIVE", "Target GameObject is destroyed or inactive: " + refId);
                        yield break;
                    }
                    targetGo = go;
                    interactable = go.GetComponent<Interactable>();
                    screenPos = ComputeScreenCenter(go.transform);
                }
                else
                {
                    ctx.Fail("INVALID_TARGET_TYPE", "ref_id does not point to a Unity GameObject or Component.");
                    yield break;
                }
            }
            else if (x.HasValue && y.HasValue)
            {
                screenPos = new Vector2(x.Value, y.Value);
                targetGo = RaycastUiAt(screenPos);
                if (targetGo != null)
                    interactable = targetGo.GetComponentInParent<Interactable>();
            }
            else
            {
                ctx.Fail("INVALID_PARAMS", "Provide either ref_id or both x and y coordinates.");
                yield break;
            }

            if (targetGo == null)
            {
                ctx.Fail("TARGET_NOT_FOUND", "No UI or scene target found at the requested ref_id/coordinates.");
                yield break;
            }

            EventSystem es = EventSystem.current;
            var ped = new PointerEventData(es)
            {
                position = screenPos,
                pressPosition = screenPos,
                button = PointerEventData.InputButton.Left,
                clickCount = string.Equals(mode, "double_click", StringComparison.OrdinalIgnoreCase) ? 2 : 1
            };

            string normalizedMode = (mode ?? "click").Trim().ToLowerInvariant();
            ctx.Details = new JObject
            {
                ["mode"] = normalizedMode,
                ["target"] = targetGo.name,
                ["screen_x"] = Math.Round(screenPos.x, 1),
                ["screen_y"] = Math.Round(screenPos.y, 1)
            };

            if (normalizedMode == "hover")
            {
                ExecuteEvents.ExecuteHierarchy(targetGo, ped, ExecuteEvents.pointerEnterHandler);
                yield return null;
                yield break;
            }

            if (normalizedMode == "hold")
            {
                float holdDur = Mathf.Clamp(holdSeconds > 0f ? holdSeconds : 0.6f, 0.05f, ctx.TimeoutSeconds);
                if (interactable != null)
                {
                    ctx.Rollback = () => { try { ModReflect.Call(interactable, "CancelHold"); } catch { } };
                    interactable.OnPointerEnter(ped);
                    ModReflect.Call(interactable, "TryBeginHold");
                    float elapsed = 0f;
                    while (elapsed < holdDur)
                    {
                        elapsed += Time.unscaledDeltaTime;
                        yield return null;
                    }
                    interactable.OnPointerUp(ped);
                }
                else
                {
                    ctx.Rollback = () => { try { ExecuteEvents.ExecuteHierarchy(targetGo, ped, ExecuteEvents.pointerUpHandler); } catch { } };
                    ExecuteEvents.ExecuteHierarchy(targetGo, ped, ExecuteEvents.pointerEnterHandler);
                    ExecuteEvents.ExecuteHierarchy(targetGo, ped, ExecuteEvents.pointerDownHandler);
                    float elapsed = 0f;
                    while (elapsed < holdDur)
                    {
                        elapsed += Time.unscaledDeltaTime;
                        yield return null;
                    }
                    ExecuteEvents.ExecuteHierarchy(targetGo, ped, ExecuteEvents.pointerUpHandler);
                }
                yield return null;
                yield break;
            }

            // click or double_click
            if (interactable != null)
            {
                interactable.OnPointerEnter(ped);
                if (normalizedMode == "double_click")
                {
                    interactable.OnDoubleClick();
                }
                else
                {
                    interactable.HandleClick();
                }
                yield return null;
                yield break;
            }

            // Handle PixelWindow SelectableElement (MachineryButton / ButtonElement / AdvButtonElement) and PushButtonElement directly
            TreeNodeRender tnrDirect = targetGo.GetComponent<TreeNodeRender>();
            if (tnrDirect != null)
            {
                object elem = null;
                try { elem = ModReflect.Get(tnrDirect, "element"); } catch { }
                if (elem is SelectableElement se)
                {
                    if (se.isDisabled)
                    {
                        ctx.Fail("BUTTON_DISABLED", "Target SelectableElement is currently disabled.");
                        yield break;
                    }
                    se.Press();
                    yield return null;
                    se.Select();
                    yield return null;
                    yield break;
                }
                if (elem is PushButtonElement pbe)
                {
                    bool locked = false;
                    try { locked = ModReflect.Get<bool>(pbe, "isLocked"); } catch { }
                    if (locked)
                    {
                        ctx.Fail("BUTTON_DISABLED", "Target PushButtonElement is currently locked.");
                        yield break;
                    }
                    pbe.Activate();
                    yield return null;
                    yield break;
                }
            }

            ExecuteEvents.ExecuteHierarchy(targetGo, ped, ExecuteEvents.pointerEnterHandler);
            ExecuteEvents.ExecuteHierarchy(targetGo, ped, ExecuteEvents.pointerDownHandler);
            yield return null;
            ExecuteEvents.ExecuteHierarchy(targetGo, ped, ExecuteEvents.pointerUpHandler);
            ExecuteEvents.ExecuteHierarchy(targetGo, ped, ExecuteEvents.pointerClickHandler);

            // Also dispatch PixelWindow TreeNodeRender.eventHandler callbacks if present
            TreeNodeRender tnr = targetGo.GetComponent<TreeNodeRender>();
            if (tnr != null && tnr.eventHandler != null)
            {
                InvokeMultiEventCallbacks(tnr.eventHandler, "mouseDownFunc", ped);
                InvokeMultiEventCallbacks(tnr.eventHandler, "mouseUpFunc", ped);
                InvokeMultiEventCallbacks(tnr.eventHandler, "mouseClickFunc", ped);
                if (normalizedMode == "double_click")
                    InvokeMultiEventCallbacks(tnr.eventHandler, "mouseDoubleClickFunc", ped);
            }

            if (normalizedMode == "double_click")
            {
                yield return null;
                ExecuteEvents.ExecuteHierarchy(targetGo, ped, ExecuteEvents.pointerDownHandler);
                ExecuteEvents.ExecuteHierarchy(targetGo, ped, ExecuteEvents.pointerUpHandler);
                ExecuteEvents.ExecuteHierarchy(targetGo, ped, ExecuteEvents.pointerClickHandler);
            }

            yield return null;
        }

        public static IEnumerator ExecuteUiDrag(
            ActionExecutionContext ctx,
            RuntimeRefStore refs,
            string refId,
            float? dx,
            float? dy,
            float? toX,
            float? toY,
            float durationSeconds)
        {
            if (string.IsNullOrWhiteSpace(refId) || !refs.TryResolve(refId, out object resolved))
            {
                ctx.Fail("REF_NOT_FOUND", "Could not resolve ref_id=" + refId);
                yield break;
            }

            Component comp = resolved as Component;
            if (comp == null || comp.gameObject == null || !comp.gameObject.activeInHierarchy)
            {
                ctx.Fail("TARGET_INACTIVE", "Target UI element is destroyed or inactive.");
                yield break;
            }

            GameObject go = comp.gameObject;
            Vector2 startPos = ComputeScreenCenter(comp.transform);
            Vector2 endPos;
            if (toX.HasValue && toY.HasValue)
            {
                endPos = new Vector2(toX.Value, toY.Value);
            }
            else if (dx.HasValue || dy.HasValue)
            {
                endPos = startPos + new Vector2(dx ?? 0f, dy ?? 0f);
            }
            else
            {
                ctx.Fail("INVALID_PARAMS", "Provide either {dx, dy} or {to_x, to_y}.");
                yield break;
            }

            EventSystem es = EventSystem.current;
            var ped = new PointerEventData(es)
            {
                position = startPos,
                pressPosition = startPos,
                delta = Vector2.zero,
                button = PointerEventData.InputButton.Left,
                dragging = true
            };

            ctx.Rollback = () =>
            {
                try
                {
                    ped.dragging = false;
                    ExecuteEvents.ExecuteHierarchy(go, ped, ExecuteEvents.endDragHandler);
                    ExecuteEvents.ExecuteHierarchy(go, ped, ExecuteEvents.pointerUpHandler);
                }
                catch { }
            };

            ExecuteEvents.ExecuteHierarchy(go, ped, ExecuteEvents.pointerDownHandler);
            ExecuteEvents.ExecuteHierarchy(go, ped, ExecuteEvents.initializePotentialDrag);
            ExecuteEvents.ExecuteHierarchy(go, ped, ExecuteEvents.beginDragHandler);
            yield return null;

            float duration = Mathf.Clamp(durationSeconds, 0.05f, 1.5f);
            float elapsed = 0f;
            Vector2 prevPos = startPos;

            while (elapsed < duration)
            {
                if (go == null || !go.activeInHierarchy)
                {
                    ctx.Fail("TARGET_LOST", "UI drag target became inactive or destroyed mid-drag.");
                    yield break;
                }

                elapsed += Time.unscaledDeltaTime;
                float t = Mathf.Clamp01(elapsed / duration);
                float smoothT = t * t * (3f - 2f * t);
                Vector2 cur = Vector2.Lerp(startPos, endPos, smoothT);

                ped.delta = cur - prevPos;
                ped.position = cur;
                prevPos = cur;

                ExecuteEvents.ExecuteHierarchy(go, ped, ExecuteEvents.dragHandler);
                yield return null;
            }

            ped.delta = endPos - prevPos;
            ped.position = endPos;
            ExecuteEvents.ExecuteHierarchy(go, ped, ExecuteEvents.dragHandler);
            yield return null;

            ped.dragging = false;
            ExecuteEvents.ExecuteHierarchy(go, ped, ExecuteEvents.endDragHandler);
            ExecuteEvents.ExecuteHierarchy(go, ped, ExecuteEvents.pointerUpHandler);
            yield return null;

            ctx.Details = new JObject
            {
                ["target"] = go.name,
                ["from"] = new JObject { ["x"] = Math.Round(startPos.x, 1), ["y"] = Math.Round(startPos.y, 1) },
                ["to"] = new JObject { ["x"] = Math.Round(endPos.x, 1), ["y"] = Math.Round(endPos.y, 1) }
            };
        }

        public static bool ExecuteInputText(
            ActionExecutionContext ctx,
            RuntimeRefStore refs,
            string refId,
            string text,
            bool submit)
        {
            if (string.IsNullOrWhiteSpace(refId) || !refs.TryResolve(refId, out object resolved))
            {
                ctx.Fail("REF_NOT_FOUND", "Could not resolve ref_id=" + refId);
                return false;
            }

            Component comp = resolved as Component;
            if (comp == null || comp.gameObject == null || !comp.gameObject.activeInHierarchy)
            {
                ctx.Fail("TARGET_INACTIVE", "InputField target is destroyed or inactive.");
                return false;
            }

            string value = text ?? string.Empty;
            TMP_InputField tmp = comp as TMP_InputField ?? comp.GetComponent<TMP_InputField>();
            if (tmp != null)
            {
                tmp.text = value;
                tmp.onValueChanged?.Invoke(value);
                if (submit)
                {
                    tmp.onEndEdit?.Invoke(value);
                    tmp.onSubmit?.Invoke(value);
                }
                ctx.Details = new JObject { ["target"] = tmp.gameObject.name, ["length"] = value.Length, ["submitted"] = submit };
                return true;
            }

            InputField legacy = comp as InputField ?? comp.GetComponent<InputField>();
            if (legacy != null)
            {
                legacy.text = value;
                legacy.onValueChanged?.Invoke(value);
                if (submit)
                {
                    legacy.onEndEdit?.Invoke(value);
                }
                ctx.Details = new JObject { ["target"] = legacy.gameObject.name, ["length"] = value.Length, ["submitted"] = submit };
                return true;
            }

            ctx.Fail("NOT_INPUT_FIELD", "Target ref_id does not contain a TMP_InputField or InputField.");
            return false;
        }

        private static void InvokeMultiEventCallbacks(MultiEventHandler meh, string fieldName, PointerEventData ped)
        {
            try
            {
                object listObj = ModReflect.Get(meh, fieldName);
                if (listObj is System.Collections.IEnumerable enumerable)
                {
                    var snapshot = new List<object>();
                    foreach (object item in enumerable) snapshot.Add(item);
                    for (int i = 0; i < snapshot.Count; i++)
                    {
                        if (snapshot[i] is Action<PointerEventData> actPed)
                            actPed(ped);
                        else if (snapshot[i] is Action act)
                            act();
                    }
                }
            }
            catch { }
        }

        private static GameObject RaycastUiAt(Vector2 screenPos)
        {
            EventSystem es = EventSystem.current;
            if (es == null) return null;

            var ped = new PointerEventData(es) { position = screenPos };
            var results = new List<RaycastResult>();
            es.RaycastAll(ped, results);
            return results.Count > 0 ? results[0].gameObject : null;
        }

        private static Vector2 ComputeScreenCenter(Transform t)
        {
            if (t is RectTransform rt)
            {
                Canvas canvas = rt.GetComponentInParent<Canvas>();
                Camera uiCam = null;
                if (canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay)
                    uiCam = canvas.worldCamera != null ? canvas.worldCamera : Camera.main;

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
                return new Vector2((minX + maxX) * 0.5f, (minY + maxY) * 0.5f);
            }

            Camera cam = Camera.main;
            if (cam != null)
            {
                Vector3 sp = cam.WorldToScreenPoint(t.position);
                return new Vector2(sp.x, sp.y);
            }

            return Vector2.zero;
        }
    }
}
