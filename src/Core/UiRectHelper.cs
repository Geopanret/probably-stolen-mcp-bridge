using UnityEngine;

namespace ProbablyStolen.MCP.Core
{
    /// <summary>
    /// Shared screen-space RectTransform bounds helper using Canvas.rootCanvas
    /// so nested Canvases resolve the true renderMode/worldCamera without screen offset bugs.
    /// </summary>
    internal static class UiRectHelper
    {
        public static bool TryGetScreenCenter(RectTransform rt, out Vector2 center, bool fallbackToChildren = false)
        {
            center = Vector2.zero;
            if (!TryGetScreenBounds(rt, out float minX, out float minY, out float maxX, out float maxY, fallbackToChildren))
                return false;
            center = new Vector2((minX + maxX) * 0.5f, (minY + maxY) * 0.5f);
            return true;
        }

        public static bool TryGetScreenBounds(
            RectTransform rt,
            out float minX,
            out float minY,
            out float maxX,
            out float maxY,
            bool fallbackToChildren = false)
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

            if (fallbackToChildren && ((maxX - minX) <= 1f || (maxY - minY) <= 1f))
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
    }
}
