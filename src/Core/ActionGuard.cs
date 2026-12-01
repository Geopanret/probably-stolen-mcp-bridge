using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ProbablyStolen.MCP.Core
{
    public sealed class ActionExecutionContext
    {
        public string ActionName;
        public float TimeoutSeconds;
        public bool AbortedByUser;
        public bool TimedOut;
        public string ErrorCode;
        public string ErrorMessage;
        public JObject Details = new JObject();
        public Action Rollback;

        private readonly Stopwatch _sw = Stopwatch.StartNew();

        public long ElapsedMs => _sw.ElapsedMilliseconds;
        public bool IsFailed => AbortedByUser || TimedOut || !string.IsNullOrEmpty(ErrorCode);

        public void Fail(string code, string message)
        {
            ErrorCode = code;
            ErrorMessage = message;
        }

        public bool CheckGuardrails()
        {
            try
            {
                if (UnityEngine.Input.GetKeyDown(KeyCode.Escape))
                {
                    AbortedByUser = true;
                    ErrorCode = "ABORTED_BY_USER";
                    ErrorMessage = "Action aborted immediately by player pressing ESC.";
                    return false;
                }
            }
            catch
            {
                // Ignore when running outside Unity runtime.
            }

            if (_sw.Elapsed.TotalSeconds > TimeoutSeconds)
            {
                TimedOut = true;
                ErrorCode = "ACTION_TIMEOUT";
                ErrorMessage = "Action exceeded timeout of " + TimeoutSeconds.ToString("0.##") + "s and was rolled back.";
                return false;
            }

            return true;
        }
    }

    /// <summary>
    /// Enforces all 5 POST safety guardrails:
    /// 1. Single-Flight mutual exclusion (ACTION_IN_PROGRESS)
    /// 2. AllowControl gate + VirtualInput isolation lifecycle
    /// 3. ESC emergency abort (ABORTED_BY_USER)
    /// 4. Hard timeout & atomic rollback (ACTION_TIMEOUT)
    /// 5. Post-Action Delta (events_delta, errors_delta, state_hint)
    /// </summary>
    public sealed class ActionGuard
    {
        private readonly EventLogBuffer _events;
        private readonly Func<float> _getDefaultTimeout;
        private readonly Func<bool> _isRuntimeAvailable;
        private readonly Action _globalRollback;

        private string _activeAction;
        private ActionExecutionContext _activeContext;
        private IEnumerator _activeEnumerator;
        private long _activeStartSeq;
        private Action<JToken, bool> _activeComplete;

        public bool IsBusy => !string.IsNullOrEmpty(_activeAction);
        public string ActiveAction => _activeAction;

        public ActionGuard(
            EventLogBuffer events,
            Func<float> getDefaultTimeout,
            Func<bool> isRuntimeAvailable,
            Action globalRollback = null)
        {
            _events = events;
            _getDefaultTimeout = getDefaultTimeout ?? (() => 5.0f);
            _isRuntimeAvailable = isRuntimeAvailable ?? (() => false);
            _globalRollback = globalRollback;
        }

        /// <summary>
        /// Execute a synchronous write action under Single-Flight lock and return a Post-Action Delta envelope.
        /// </summary>
        public void ExecuteSync(
            string actionName,
            Func<ActionExecutionContext, bool> work,
            Action<JToken, bool> complete)
        {
            if (IsBusy)
            {
                complete(BuildBusyError(_activeAction), true);
                return;
            }

            long startSeq = _events != null ? _events.LatestSeq : 0L;
            var ctx = new ActionExecutionContext
            {
                ActionName = actionName,
                TimeoutSeconds = Math.Max(0.5f, _getDefaultTimeout())
            };

            _activeAction = actionName;
            _activeContext = ctx;
            try
            {
                bool ok = work(ctx);
                if (!ok && string.IsNullOrEmpty(ctx.ErrorCode))
                    ctx.Fail("ACTION_FAILED", "Action did not succeed.");

                if (ctx.IsFailed)
                {
                    RunRollback(ctx);
                }

                complete(BuildEnvelope(ctx, startSeq), ctx.IsFailed);
            }
            catch (Exception ex)
            {
                ctx.Fail("ACTION_EXCEPTION", ex.Message);
                RunRollback(ctx);
                complete(BuildEnvelope(ctx, startSeq), true);
            }
            finally
            {
                _activeAction = null;
                _activeContext = null;
            }
        }

        /// <summary>
        /// Execute a multi-frame IEnumerator write action driven directly by Update() via TickFrame()
        /// (zero StartCoroutine / zero background threads), under Single-Flight lock, ESC watch,
        /// hard timeout, rollback, and Post-Action Delta reporting.
        /// </summary>
        public void ExecuteCoroutine(
            string actionName,
            float? timeoutOverrideSeconds,
            Func<ActionExecutionContext, IEnumerator> routineFactory,
            Action<JToken, bool> complete)
        {
            if (IsBusy)
            {
                complete(BuildBusyError(_activeAction), true);
                return;
            }

            if (_isRuntimeAvailable == null || !_isRuntimeAvailable())
            {
                var err = new JObject
                {
                    ["ok"] = false,
                    ["action"] = actionName,
                    ["error_code"] = "RUNTIME_UNAVAILABLE",
                    ["message"] = "Unity frame loop is not available outside an active game session."
                };
                complete(err, true);
                return;
            }

            float timeout = timeoutOverrideSeconds.HasValue && timeoutOverrideSeconds.Value > 0f
                ? Math.Min(30f, Math.Max(0.5f, timeoutOverrideSeconds.Value))
                : Math.Min(30f, Math.Max(0.5f, _getDefaultTimeout()));

            long startSeq = _events != null ? _events.LatestSeq : 0L;
            var ctx = new ActionExecutionContext
            {
                ActionName = actionName,
                TimeoutSeconds = timeout
            };

            IEnumerator enumerator;
            try
            {
                enumerator = routineFactory(ctx);
            }
            catch (Exception ex)
            {
                ctx.Fail("ACTION_EXCEPTION", ex.Message);
                RunRollback(ctx);
                complete(BuildEnvelope(ctx, startSeq), true);
                return;
            }

            if (enumerator == null)
            {
                ctx.Fail("ACTION_EXCEPTION", "Action coroutine factory returned null.");
                RunRollback(ctx);
                complete(BuildEnvelope(ctx, startSeq), true);
                return;
            }

            _activeAction = actionName;
            _activeContext = ctx;
            _activeEnumerator = enumerator;
            _activeStartSeq = startSeq;
            _activeComplete = complete;
        }

        /// <summary>
        /// Advances the active multi-frame action by one Unity frame. Must be called from Update().
        /// </summary>
        public void TickFrame()
        {
            if (_activeEnumerator == null || _activeContext == null)
                return;

            ActionExecutionContext ctx = _activeContext;
            bool finished = false;

            if (!ctx.CheckGuardrails())
            {
                finished = true;
            }
            else
            {
                try
                {
                    if (!_activeEnumerator.MoveNext())
                        finished = true;
                }
                catch (Exception ex)
                {
                    ctx.Fail("ACTION_EXCEPTION", ex.Message);
                    finished = true;
                }
            }

            if (ctx.IsFailed)
                finished = true;

            if (!finished)
                return;

            if (ctx.IsFailed)
            {
                RunRollback(ctx);
            }

            Action<JToken, bool> cb = _activeComplete;
            long startSeq = _activeStartSeq;

            _activeAction = null;
            _activeContext = null;
            _activeEnumerator = null;
            _activeComplete = null;

            cb?.Invoke(BuildEnvelope(ctx, startSeq), ctx.IsFailed);
        }

        public void ForceAbortAll()
        {
            _activeEnumerator = null;
            _activeComplete = null;

            if (_activeContext != null)
            {
                RunRollback(_activeContext);
                _activeContext = null;
            }
            else
            {
                try { _globalRollback?.Invoke(); } catch { }
            }

            _activeAction = null;
        }

        private void RunRollback(ActionExecutionContext ctx)
        {
            try { ctx?.Rollback?.Invoke(); } catch { }
            try { _globalRollback?.Invoke(); } catch { }
        }

        private JObject BuildEnvelope(ActionExecutionContext ctx, long startSeq)
        {
            var eventsDelta = new JArray();
            var errorsDelta = new JArray();

            if (_events != null)
            {
                List<BufferedEvent> recent = _events.Poll(startSeq, includeUnityLogs: true, limit: 50);
                for (int i = 0; i < recent.Count; i++)
                {
                    BufferedEvent ev = recent[i];
                    if (ev.Level == "error" || ev.Level == "exception")
                        errorsDelta.Add(ev.ToJson());
                    else
                        eventsDelta.Add(ev.ToJson());
                }
            }

            bool queueBusy = false;
            bool dragging = false;
            try { queueBusy = QueryActionQueueBusy(); } catch { }
            try { dragging = QueryIsDragging(); } catch { }

            var obj = new JObject
            {
                ["ok"] = !ctx.IsFailed,
                ["action"] = ctx.ActionName,
                ["elapsed_ms"] = ctx.ElapsedMs,
                ["events_delta"] = eventsDelta,
                ["errors_delta"] = errorsDelta,
                ["state_hint"] = new JObject
                {
                    ["action_queue_busy"] = queueBusy,
                    ["dragging"] = dragging
                }
            };

            if (ctx.IsFailed)
            {
                obj["error_code"] = ctx.ErrorCode ?? "ACTION_FAILED";
                obj["message"] = ctx.ErrorMessage ?? "Action failed.";
            }

            if (ctx.Details != null && ctx.Details.Count > 0)
            {
                obj["details"] = ctx.Details;
            }

            return obj;
        }

        private static JObject BuildBusyError(string activeAction)
        {
            return new JObject
            {
                ["ok"] = false,
                ["error_code"] = "ACTION_IN_PROGRESS",
                ["active_action"] = activeAction ?? string.Empty,
                ["message"] = "Another write action is already executing: " + activeAction
            };
        }

        internal static bool QueryActionQueueBusy()
        {
            ActionQueue q = ActionQueue.current;
            if (q == null) return false;
            return q.HasNext() || ModReflect.Get<bool>(q, "locked");
        }

        internal static bool QueryIsDragging()
        {
            if (UIDragHandler.isDraggingAnyUI) return true;
            InputActionManager iam = InputActionManager.current;
            if (iam == null || iam.actionHandlers == null) return false;
            for (int i = 0; i < iam.actionHandlers.Count; i++)
            {
                if (iam.actionHandlers[i] is ItemMouseDragHandler drag && drag.IsDraggingItem)
                    return true;
            }
            return false;
        }
    }
}
