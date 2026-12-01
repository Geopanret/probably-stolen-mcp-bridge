using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ProbablyStolen.MCP.Input
{
    /// <summary>
    /// Isolates physical mouse/keyboard input during short virtual input/drag coroutines
    /// via a single targeted Harmony Prefix on InputActionManager.Update().
    /// Inactive by default (zero impact on player gameplay); uninstalled precisely by HarmonyId on OnDisable.
    /// </summary>
    public static class VirtualInputBridge
    {
        public const string HarmonyId = "ps_mcp_bridge.virtual_input";

        private static Harmony _harmony;
        private static bool _installed;

        private static bool _active;
        private static Vector3 _mousePosition;
        private static Vector3 _lastMousePosition;
        private static readonly HashSet<KeyCode> _heldKeys = new HashSet<KeyCode>();
        private static readonly HashSet<KeyCode> _pendingPress = new HashSet<KeyCode>();
        private static readonly HashSet<KeyCode> _pendingRelease = new HashSet<KeyCode>();
        private static Vector2 _pendingScroll = Vector2.zero;

        public static bool IsInstalled => _installed;
        public static bool IsActive => _active;
        public static Vector3 CurrentMousePosition => _mousePosition;

        public static bool Install(Action<string> logInfo = null, Action<string> logWarn = null)
        {
            if (_installed) return true;
            try
            {
                MethodBase target = ModReflect.Target(typeof(InputActionManager), "Update", Type.EmptyTypes);
                if (target == null)
                {
                    logWarn?.Invoke("VirtualInputBridge: InputActionManager.Update target not found.");
                    return false;
                }

                _harmony = new Harmony(HarmonyId);
                var prefix = new HarmonyMethod(typeof(VirtualInputBridge), nameof(InputActionManager_Update_Prefix));
                _harmony.Patch(target, prefix: prefix);

                // Best-effort override of UnityEngine.Input.mousePosition and Input.GetKey(KeyCode)
                // (wrapped independently so native InternalCall restrictions never block InputActionManager.Update).
                try
                {
                    MethodBase mousePosGetter = ModReflect.Target(typeof(UnityEngine.Input), "get_mousePosition", Type.EmptyTypes);
                    if (mousePosGetter != null)
                    {
                        var mousePrefix = new HarmonyMethod(typeof(VirtualInputBridge), nameof(Input_GetMousePosition_Prefix));
                        _harmony.Patch(mousePosGetter, prefix: mousePrefix);
                    }
                }
                catch (Exception ex)
                {
                    logWarn?.Invoke("VirtualInputBridge: Input.mousePosition patch skipped: " + ex.Message);
                }

                try
                {
                    MethodBase getKeyMethod = ModReflect.Target(typeof(UnityEngine.Input), "GetKey", new[] { typeof(KeyCode) });
                    if (getKeyMethod != null)
                    {
                        var getKeyPrefix = new HarmonyMethod(typeof(VirtualInputBridge), nameof(Input_GetKey_Prefix));
                        _harmony.Patch(getKeyMethod, prefix: getKeyPrefix);
                    }
                }
                catch (Exception ex)
                {
                    logWarn?.Invoke("VirtualInputBridge: Input.GetKey patch skipped: " + ex.Message);
                }

                _installed = true;
                logInfo?.Invoke("VirtualInputBridge Harmony hook installed (" + HarmonyId + ").");
                return true;
            }
            catch (Exception ex)
            {
                logWarn?.Invoke("VirtualInputBridge install failed: " + ex.Message);
                return false;
            }
        }

        public static void Uninstall(Action<string> logInfo = null)
        {
            Release();
            if (!_installed || _harmony == null) return;
            try
            {
                _harmony.UnpatchAll(HarmonyId);
                logInfo?.Invoke("VirtualInputBridge Harmony hook uninstalled (" + HarmonyId + ").");
            }
            catch
            {
                // Ignore unload errors during shutdown.
            }
            finally
            {
                _harmony = null;
                _installed = false;
            }
        }

        public static void Acquire(Vector3 startMousePos)
        {
            _active = true;
            _mousePosition = startMousePos;
            _lastMousePosition = startMousePos;
            _heldKeys.Clear();
            _pendingPress.Clear();
            _pendingRelease.Clear();
            _pendingScroll = Vector2.zero;
        }

        public static void MoveTo(Vector3 mousePos)
        {
            _mousePosition = mousePos;
        }

        public static void HoldKey(KeyCode key)
        {
            _heldKeys.Add(key);
        }

        public static void PressKey(KeyCode key)
        {
            _heldKeys.Add(key);
            _pendingPress.Add(key);
        }

        public static void ReleaseKey(KeyCode key)
        {
            _heldKeys.Remove(key);
            _pendingRelease.Add(key);
        }

        public static void Scroll(Vector2 delta)
        {
            _pendingScroll += delta;
        }

        public static void Release()
        {
            _active = false;
            _heldKeys.Clear();
            _pendingPress.Clear();
            _pendingRelease.Clear();
            _pendingScroll = Vector2.zero;
        }

        public static ItemMouseDragHandler FindItemDragHandler()
        {
            InputActionManager iam = InputActionManager.current;
            if (iam == null || iam.actionHandlers == null) return null;
            for (int i = 0; i < iam.actionHandlers.Count; i++)
            {
                if (iam.actionHandlers[i] is ItemMouseDragHandler drag)
                    return drag;
            }
            return null;
        }

        public static void AbortActiveItemDrag()
        {
            try
            {
                ItemMouseDragHandler drag = FindItemDragHandler();
                if (drag != null)
                {
                    if (drag.IsDraggingItem)
                        ModReflect.Call(drag, "AbortDrag");
                    ModReflect.Call(drag, "ClearMayHighlights");
                }
            }
            catch
            {
                // Best-effort rollback.
            }
        }

        private static bool Input_GetMousePosition_Prefix(ref Vector3 __result)
        {
            if (!_active) return true;
            __result = _mousePosition;
            return false;
        }

        private static bool Input_GetKey_Prefix(KeyCode key, ref bool __result)
        {
            if (!_active || key == KeyCode.Escape) return true;
            __result = _heldKeys.Contains(key);
            return false;
        }

        private static bool InputActionManager_Update_Prefix(InputActionManager __instance)
        {
            if (!_active || __instance == null)
                return true;

            try
            {
                Vector3 delta = _mousePosition - _lastMousePosition;
                _lastMousePosition = _mousePosition;
                ModReflect.Set(__instance, "lastMousePosition", _mousePosition);

                var handlers = __instance.actionHandlers;
                if (handlers != null)
                {
                    bool hasPress = _pendingPress.Count > 0;
                    bool hasRelease = _pendingRelease.Count > 0;
                    bool hasMove = delta.sqrMagnitude > 0.0001f;
                    bool hasScroll = _pendingScroll.sqrMagnitude > 0.0001f;

                    HashSet<KeyCode> pressCopy = hasPress ? new HashSet<KeyCode>(_pendingPress) : null;
                    HashSet<KeyCode> releaseCopy = hasRelease ? new HashSet<KeyCode>(_pendingRelease) : null;
                    Vector2 scrollCopy = _pendingScroll;

                    _pendingPress.Clear();
                    _pendingRelease.Clear();
                    _pendingScroll = Vector2.zero;

                    var gameAssembly = typeof(InputActionManager).Assembly;
                    for (int i = 0; i < handlers.Count; i++)
                    {
                        var h = handlers[i];
                        if (h == null) continue;
                        // Skip third-party mod handlers so ModReflect never logs out-of-reach warnings
                        if (h.GetType().Assembly != gameAssembly) continue;

                        if (hasMove) ModReflect.Call(h, "OnEventMouseMove", new object[] { _mousePosition, delta });
                        if (hasPress) ModReflect.Call(h, "OnEventPress", new object[] { pressCopy });
                        if (hasScroll) ModReflect.Call(h, "OnEventMouseScroll", new object[] { scrollCopy });
                        if (hasRelease) ModReflect.Call(h, "OnEventRelease", new object[] { releaseCopy });
                        ModReflect.Call(h, "OnEventUpdate");
                    }
                }
            }
            catch
            {
                // Release virtual lock if an unexpected game error occurs.
                Release();
            }

            return false;
        }
    }
}
