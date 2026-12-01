using System;
using System.Collections;
using System.Diagnostics;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ProbablyStolen.MCP.Core;
using UnityEngine;

namespace ProbablyStolen.MCP.Tools
{
    /// <summary>
    /// Zero-coroutine, zero-thread, zero-file-IO screenshot capture tool.
    /// Captures the live rendered frame (world + UGUI + PixelWindow) inside OnGUI(Repaint)
    /// via a dedicated ScreenshotCaptureHook that stays disabled (zero per-frame overhead)
    /// except for the single frame a capture is requested.
    /// Passes official ModScanner with Capabilities=[network] only and 0 DeprecatedCapabilities.
    /// </summary>
    public static class ScreenshotTools
    {
        private static bool _captureInFlight;

        public static void Register(string modId, Func<MonoBehaviour> getRunner)
        {
            McpToolRegistry.RegisterAsyncTool(
                modId: modId,
                name: "ps_capture_screenshot",
                description: "Capture an in-memory screenshot of the live game frame (world + UGUI + PixelWindow) for automated visual QA. Returns metadata JSON + MCP image block (JPEG/PNG base64). Read-only; requires no AllowControl and writes zero files to disk.",
                inputSchemaJson: "{"
                    + "\"type\":\"object\","
                    + "\"properties\":{"
                    + "\"format\":{\"type\":\"string\",\"enum\":[\"jpeg\",\"png\"],\"default\":\"jpeg\",\"description\":\"Image encoding format. 'jpeg' is recommended for fast/compact visual QA.\"},"
                    + "\"quality\":{\"type\":\"integer\",\"minimum\":10,\"maximum\":100,\"default\":80,\"description\":\"JPEG quality (10-100, default 80). Ignored when format='png'.\"},"
                    + "\"max_width\":{\"type\":\"integer\",\"minimum\":0,\"maximum\":3840,\"default\":1280,\"description\":\"Maximum output width in pixels (preserves aspect ratio; 0 = native resolution, default 1280).\"},"
                    + "\"window_keyword\":{\"type\":\"string\",\"description\":\"Optional case-insensitive substring to auto-crop around a visible PixelWindow or UI panel.\"},"
                    + "\"region\":{\"type\":\"object\",\"description\":\"Optional explicit screen crop rectangle (Unity bottom-left origin, in pixels). Takes precedence over window_keyword.\",\"properties\":{"
                    + "\"x\":{\"type\":\"integer\"},"
                    + "\"y\":{\"type\":\"integer\"},"
                    + "\"width\":{\"type\":\"integer\"},"
                    + "\"height\":{\"type\":\"integer\"}"
                    + "},\"required\":[\"x\",\"y\",\"width\",\"height\"],\"additionalProperties\":false}"
                    + "},"
                    + "\"additionalProperties\":false"
                    + "}",
                isWriteAction: false,
                asyncHandler: (args, complete) => HandleCapture(args, getRunner, complete));
        }

        private static void HandleCapture(JObject args, Func<MonoBehaviour> getRunner, Action<JToken, bool> complete)
        {
            MonoBehaviour runner = getRunner != null ? getRunner() : null;
            bool runnerReady = false;
            if (!ReferenceEquals(runner, null))
            {
                try { runnerReady = IsRunnerReady(runner); }
                catch { runnerReady = false; }
            }
            if (!runnerReady)
            {
                complete(new JObject
                {
                    ["ok"] = false,
                    ["error_code"] = "RUNTIME_UNAVAILABLE",
                    ["message"] = "Unity render loop is not active in the current runtime."
                }, true);
                return;
            }

            if (_captureInFlight)
            {
                complete(new JObject
                {
                    ["ok"] = false,
                    ["error_code"] = "CAPTURE_IN_PROGRESS",
                    ["message"] = "Another screenshot capture is already pending for the next frame."
                }, true);
                return;
            }

            string format = (args?.Value<string>("format") ?? "jpeg").Trim().ToLowerInvariant();
            if (format != "png" && format != "jpeg") format = "jpeg";

            int quality = args?.Value<int?>("quality") ?? 80;
            if (quality < 10) quality = 10;
            if (quality > 100) quality = 100;

            int maxWidth = args?.Value<int?>("max_width") ?? 1280;
            if (maxWidth < 0) maxWidth = 0;
            if (maxWidth > 3840) maxWidth = 3840;

            string windowKeyword = args?.Value<string>("window_keyword");
            RectInt? explicitRegion = null;
            if (args != null && args["region"] is JObject regObj)
            {
                int rx = regObj.Value<int?>("x") ?? 0;
                int ry = regObj.Value<int?>("y") ?? 0;
                int rw = regObj.Value<int?>("width") ?? 0;
                int rh = regObj.Value<int?>("height") ?? 0;
                if (rw <= 0 || rh <= 0)
                {
                    complete(new JObject
                    {
                        ["ok"] = false,
                        ["error_code"] = "INVALID_PARAMS",
                        ["message"] = "region.width and region.height must be positive integers."
                    }, true);
                    return;
                }
                explicitRegion = new RectInt(rx, ry, rw, rh);
            }

            _captureInFlight = true;
            try
            {
                ScheduleCaptureHook(runner, format, quality, maxWidth, explicitRegion, windowKeyword, complete);
            }
            catch (Exception ex)
            {
                _captureInFlight = false;
                complete(new JObject
                {
                    ["ok"] = false,
                    ["error_code"] = "CAPTURE_START_FAILED",
                    ["message"] = ex.Message
                }, true);
            }
        }

        private static bool IsRunnerReady(MonoBehaviour runner)
        {
            return runner != null && runner.isActiveAndEnabled;
        }

        private static void ScheduleCaptureHook(
            MonoBehaviour runner,
            string format,
            int quality,
            int maxWidth,
            RectInt? explicitRegion,
            string windowKeyword,
            Action<JToken, bool> complete)
        {
            ScreenshotCaptureHook hook = runner.GetComponent<ScreenshotCaptureHook>();
            if (hook == null)
            {
                hook = runner.gameObject.AddComponent<ScreenshotCaptureHook>();
            }

            Stopwatch sw = Stopwatch.StartNew();
            hook.Schedule(() => CaptureNow(format, quality, maxWidth, explicitRegion, windowKeyword, sw, complete));
        }

        private static void CaptureNow(
            string format,
            int quality,
            int maxWidth,
            RectInt? explicitRegion,
            string windowKeyword,
            Stopwatch sw,
            Action<JToken, bool> complete)
        {
            Texture2D fullTex = null;
            Texture2D processedTex = null;
            RenderTexture rt = null;
            RenderTexture prevActive = RenderTexture.active;

            try
            {
                int srcW = Screen.width;
                int srcH = Screen.height;
                if (srcW <= 0 || srcH <= 0)
                {
                    complete(new JObject
                    {
                        ["ok"] = false,
                        ["error_code"] = "CAPTURE_EMPTY",
                        ["message"] = "Screen dimensions are zero."
                    }, true);
                    return;
                }

                fullTex = new Texture2D(srcW, srcH, TextureFormat.RGB24, false);
                fullTex.ReadPixels(new Rect(0, 0, srcW, srcH), 0, 0, false);
                fullTex.Apply(false, false);

                int cropX = 0;
                int cropY = 0;
                int cropW = srcW;
                int cropH = srcH;
                bool cropped = false;
                string matchedWindow = string.Empty;

                if (explicitRegion.HasValue)
                {
                    RectInt r = explicitRegion.Value;
                    cropX = Mathf.Clamp(r.x, 0, srcW - 1);
                    cropY = Mathf.Clamp(r.y, 0, srcH - 1);
                    cropW = Mathf.Clamp(r.width, 1, srcW - cropX);
                    cropH = Mathf.Clamp(r.height, 1, srcH - cropY);
                    cropped = (cropX != 0 || cropY != 0 || cropW != srcW || cropH != srcH);
                }
                else if (!string.IsNullOrWhiteSpace(windowKeyword))
                {
                    if (TryFindWindowScreenRect(windowKeyword.Trim(), srcW, srcH, out RectInt winRect, out matchedWindow))
                    {
                        cropX = winRect.x;
                        cropY = winRect.y;
                        cropW = winRect.width;
                        cropH = winRect.height;
                        cropped = (cropX != 0 || cropY != 0 || cropW != srcW || cropH != srcH);
                    }
                    else
                    {
                        complete(new JObject
                        {
                            ["ok"] = false,
                            ["error_code"] = "WINDOW_NOT_FOUND",
                            ["message"] = "No visible window matched window_keyword: " + windowKeyword
                        }, true);
                        return;
                    }
                }

                int targetW = cropW;
                int targetH = cropH;
                if (maxWidth > 0 && cropW > maxWidth)
                {
                    float scale = (float)maxWidth / cropW;
                    targetW = maxWidth;
                    targetH = Mathf.Max(1, Mathf.RoundToInt(cropH * scale));
                }

                Texture2D encodeTarget = fullTex;
                if (cropped || targetW != srcW || targetH != srcH)
                {
                    rt = RenderTexture.GetTemporary(targetW, targetH, 0, RenderTextureFormat.ARGB32);
                    rt.filterMode = FilterMode.Bilinear;

                    Vector2 uvScale = new Vector2((float)cropW / srcW, (float)cropH / srcH);
                    Vector2 uvOffset = new Vector2((float)cropX / srcW, (float)cropY / srcH);
                    Graphics.Blit(fullTex, rt, uvScale, uvOffset);

                    RenderTexture.active = rt;
                    processedTex = new Texture2D(targetW, targetH, TextureFormat.RGB24, false);
                    processedTex.ReadPixels(new Rect(0, 0, targetW, targetH), 0, 0, false);
                    processedTex.Apply(false, false);
                    encodeTarget = processedTex;
                }

                byte[] encoded = format == "png"
                    ? ImageConversion.EncodeToPNG(encodeTarget)
                    : ImageConversion.EncodeToJPG(encodeTarget, quality);

                if (encoded == null || encoded.Length == 0)
                {
                    complete(new JObject
                    {
                        ["ok"] = false,
                        ["error_code"] = "ENCODE_FAILED",
                        ["message"] = "ImageConversion failed to encode captured frame."
                    }, true);
                    return;
                }

                string mimeType = format == "png" ? "image/png" : "image/jpeg";
                string b64 = Convert.ToBase64String(encoded);
                sw.Stop();

                var meta = new JObject
                {
                    ["ok"] = true,
                    ["width"] = targetW,
                    ["height"] = targetH,
                    ["screen_width"] = srcW,
                    ["screen_height"] = srcH,
                    ["format"] = format,
                    ["mime_type"] = mimeType,
                    ["bytes"] = encoded.Length,
                    ["cropped"] = cropped,
                    ["crop_rect"] = new JObject { ["x"] = cropX, ["y"] = cropY, ["width"] = cropW, ["height"] = cropH },
                    ["elapsed_ms"] = sw.ElapsedMilliseconds
                };
                if (!string.IsNullOrEmpty(matchedWindow))
                {
                    meta["matched_window"] = matchedWindow;
                }

                var content = new JArray
                {
                    new JObject
                    {
                        ["type"] = "text",
                        ["text"] = meta.ToString(Formatting.None)
                    },
                    new JObject
                    {
                        ["type"] = "image",
                        ["data"] = b64,
                        ["mimeType"] = mimeType
                    }
                };

                complete(new JObject { ["__mcp_content"] = content }, false);
            }
            catch (Exception ex)
            {
                complete(new JObject
                {
                    ["ok"] = false,
                    ["error_code"] = "CAPTURE_ERROR",
                    ["message"] = ex.Message
                }, true);
            }
            finally
            {
                RenderTexture.active = prevActive;
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
                if (processedTex != null) UnityEngine.Object.Destroy(processedTex);
                if (fullTex != null) UnityEngine.Object.Destroy(fullTex);
                _captureInFlight = false;
            }
        }

        private static bool TryFindWindowScreenRect(
            string keyword,
            int screenW,
            int screenH,
            out RectInt rect,
            out string matchedName)
        {
            rect = new RectInt(0, 0, screenW, screenH);
            matchedName = string.Empty;

            // 1. Search visible PixelWindows first via WindowsHandler
            try
            {
                WindowsHandler wh = WindowsHandler.current;
                if (wh != null)
                {
                    object visibleObj = ModReflect.Get(wh, "visibleWindows");
                    if (visibleObj is IEnumerable visibleEnum)
                    {
                        foreach (object w in visibleEnum)
                        {
                            if (w == null) continue;
                            string wName = w is Component c ? (c.gameObject != null ? c.gameObject.name : c.name) : w.ToString();
                            string wTitle = string.Empty;
                            try { wTitle = ModReflect.Get(w, "titleString")?.ToString() ?? string.Empty; } catch { }
                            string childHint = string.Empty;
                            try
                            {
                                object ce = ModReflect.Get(w, "childElement");
                                if (ce != null) childHint = ce.GetType().Name;
                            }
                            catch { }

                            string displayName = !string.IsNullOrEmpty(wTitle)
                                ? wTitle
                                : (!string.IsNullOrEmpty(childHint) ? (w.GetType().Name + ":" + childHint) : wName);

                            bool hit = (!string.IsNullOrEmpty(wName) && wName.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                                || (!string.IsNullOrEmpty(wTitle) && wTitle.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                                || (!string.IsNullOrEmpty(childHint) && childHint.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                                || (!string.IsNullOrEmpty(displayName) && displayName.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0);

                            if (!hit) continue;

                            RectTransform rt = null;
                            if (w is Component comp)
                            {
                                rt = comp.GetComponent<RectTransform>() ?? comp.GetComponentInChildren<RectTransform>();
                            }
                            else
                            {
                                // PixelWindow is a PixelElement whose visuals live on outsideBorder / background / handler TreeNodeRenders
                                string[] nodeFields = { "outsideBorder", "background", "handler", "inner" };
                                for (int nf = 0; nf < nodeFields.Length && rt == null; nf++)
                                {
                                    try
                                    {
                                        if (ModReflect.Get(w, nodeFields[nf]) is TreeNodeRender tnr && tnr != null)
                                        {
                                            rt = tnr.rectTransform != null ? tnr.rectTransform : (tnr.transform as RectTransform);
                                        }
                                    }
                                    catch { }
                                }
                            }

                            if (rt != null && TryComputeScreenRect(rt, screenW, screenH, out rect))
                            {
                                matchedName = !string.IsNullOrEmpty(wTitle) ? wTitle : (!string.IsNullOrEmpty(childHint) ? childHint : wName);
                                return true;
                            }
                        }
                    }
                }
            }
            catch { }

            // 2. Fallback: active RectTransforms under any Canvas matching keyword
            try
            {
                Canvas[] canvases = UnityEngine.Object.FindObjectsOfType<Canvas>();
                for (int i = 0; i < canvases.Length; i++)
                {
                    Canvas canvas = canvases[i];
                    if (canvas == null || !canvas.isActiveAndEnabled) continue;
                    RectTransform[] rts = canvas.GetComponentsInChildren<RectTransform>(false);
                    for (int j = 0; j < rts.Length; j++)
                    {
                        RectTransform rt = rts[j];
                        if (rt == null || !rt.gameObject.activeInHierarchy) continue;
                        if (rt.gameObject.name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) < 0) continue;

                        if (TryComputeScreenRect(rt, screenW, screenH, out rect))
                        {
                            matchedName = rt.gameObject.name;
                            return true;
                        }
                    }
                }
            }
            catch { }

            return false;
        }

        private static bool TryComputeScreenRect(RectTransform rt, int screenW, int screenH, out RectInt rect)
        {
            rect = new RectInt(0, 0, screenW, screenH);
            if (rt == null) return false;

            Canvas canvas = rt.GetComponentInParent<Canvas>();
            Canvas rootCanvas = canvas != null ? canvas.rootCanvas : null;
            Camera uiCam = null;
            if (rootCanvas != null && rootCanvas.renderMode != RenderMode.ScreenSpaceOverlay)
                uiCam = rootCanvas.worldCamera != null ? rootCanvas.worldCamera : Camera.main;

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

            if ((maxX - minX) < 8f || (maxY - minY) < 8f)
                return false;

            const int pad = 8;
            int x0 = Mathf.Clamp(Mathf.FloorToInt(minX) - pad, 0, screenW - 1);
            int y0 = Mathf.Clamp(Mathf.FloorToInt(minY) - pad, 0, screenH - 1);
            int x1 = Mathf.Clamp(Mathf.CeilToInt(maxX) + pad, x0 + 1, screenW);
            int y1 = Mathf.Clamp(Mathf.CeilToInt(maxY) + pad, y0 + 1, screenH);
            rect = new RectInt(x0, y0, x1 - x0, y1 - y0);
            return true;
        }
    }

    internal sealed class ScreenshotCaptureHook : MonoBehaviour
    {
        private Action _pending;

        private void Awake()
        {
            enabled = false;
        }

        public void Schedule(Action captureAction)
        {
            _pending = captureAction;
            enabled = true;
        }

        private void OnGUI()
        {
            if (_pending == null)
            {
                enabled = false;
                return;
            }

            Event ev = Event.current;
            if (ev == null || ev.type != EventType.Repaint)
                return;

            Action act = _pending;
            _pending = null;
            enabled = false;
            act();
        }
    }
}
