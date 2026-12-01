using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ProbablyStolen.MCP.Core
{
    public sealed class BufferedEvent
    {
        public long Seq;
        public string TimestampUtc;
        public string Category; // "lifecycle" | "unity_log" | "mcp"
        public string Type;
        public string Level;    // "info" | "warning" | "error" | "exception"
        public string Message;
        public string StackTrace;
        public JObject Data;

        public JObject ToJson()
        {
            var obj = new JObject
            {
                ["seq"] = Seq,
                ["ts_utc"] = TimestampUtc,
                ["category"] = Category,
                ["type"] = Type,
                ["level"] = Level,
                ["message"] = Message ?? string.Empty
            };

            if (!string.IsNullOrEmpty(StackTrace))
                obj["stack_trace"] = StackTrace;

            if (Data != null)
                obj["data"] = Data;

            return obj;
        }
    }

    /// <summary>
    /// Dual-channel ring buffer: keeps lifecycle/MCP events isolated from noisy Unity Console logs
    /// so thousands of startup sprite logs never evict important ModHook or MCP events.
    /// </summary>
    public sealed class EventLogBuffer
    {
        private sealed class Ring
        {
            private readonly BufferedEvent[] _items;
            private int _head;
            private int _count;

            public Ring(int capacity)
            {
                _items = new BufferedEvent[capacity > 16 ? capacity : 64];
            }

            public void Push(BufferedEvent ev)
            {
                if (_count == _items.Length)
                {
                    _items[_head] = ev;
                    _head = (_head + 1) % _items.Length;
                }
                else
                {
                    _items[(_head + _count) % _items.Length] = ev;
                    _count++;
                }
            }

            public void CollectSince(long sinceSeq, List<BufferedEvent> dest)
            {
                for (int i = 0; i < _count; i++)
                {
                    BufferedEvent ev = _items[(_head + i) % _items.Length];
                    if (ev != null && ev.Seq > sinceSeq)
                        dest.Add(ev);
                }
            }
        }

        private readonly Ring _lifecycleRing;
        private readonly Ring _unityLogRing;
        private long _nextSeq = 1;
        private bool _subscribed;
        private bool _reentryGuard;

        public long LatestSeq => _nextSeq - 1;

        public EventLogBuffer(int unityCapacity = 512, int lifecycleCapacity = 256)
        {
            _unityLogRing = new Ring(unityCapacity);
            _lifecycleRing = new Ring(lifecycleCapacity);
        }

        public void Subscribe()
        {
            if (_subscribed) return;
            _subscribed = true;

            Application.logMessageReceived += OnUnityLogMessage;

            ModHook.OnNewGameStarted += OnNewGameStarted;
            ModHook.OnGameLoadedLate += OnGameLoadedLate;
            ModHook.OnShutterOpenedEarly += OnShutterOpenedEarly;
            ModHook.OnShutterOpenedLate += OnShutterOpenedLate;
            ModHook.OnShutterClosedEarly += OnShutterClosedEarly;
            ModHook.OnShutterClosedLate += OnShutterClosedLate;
            ModHook.OnGoingSleepEarly += OnGoingSleepEarly;
            ModHook.OnGoingSleepLate += OnGoingSleepLate;
            ModHook.OnWakingUpEarly += OnWakingUpEarly;
            ModHook.OnWakingUpLate += OnWakingUpLate;
            ModHook.OnLeavingStoreEarly += OnLeavingStoreEarly;
            ModHook.OnReturningStoreLate += OnReturningStoreLate;
            ModHook.OnHandlingNightlyServicesLate += OnHandlingNightlyServicesLate;
            ModHook.OnGenerateCustomerNormal += OnGenerateCustomerNormal;
            ModHook.OnModConfigApplied += OnModConfigApplied;
            ModHook.OnPaperOpened += OnPaperOpened;
            ModHook.OnAfterhourEventStarted += OnAfterhourEventStarted;
            ModHook.OnAfterhourEventEnded += OnAfterhourEventEnded;
        }

        public void Unsubscribe()
        {
            if (!_subscribed) return;
            _subscribed = false;

            Application.logMessageReceived -= OnUnityLogMessage;

            ModHook.OnNewGameStarted -= OnNewGameStarted;
            ModHook.OnGameLoadedLate -= OnGameLoadedLate;
            ModHook.OnShutterOpenedEarly -= OnShutterOpenedEarly;
            ModHook.OnShutterOpenedLate -= OnShutterOpenedLate;
            ModHook.OnShutterClosedEarly -= OnShutterClosedEarly;
            ModHook.OnShutterClosedLate -= OnShutterClosedLate;
            ModHook.OnGoingSleepEarly -= OnGoingSleepEarly;
            ModHook.OnGoingSleepLate -= OnGoingSleepLate;
            ModHook.OnWakingUpEarly -= OnWakingUpEarly;
            ModHook.OnWakingUpLate -= OnWakingUpLate;
            ModHook.OnLeavingStoreEarly -= OnLeavingStoreEarly;
            ModHook.OnReturningStoreLate -= OnReturningStoreLate;
            ModHook.OnHandlingNightlyServicesLate -= OnHandlingNightlyServicesLate;
            ModHook.OnGenerateCustomerNormal -= OnGenerateCustomerNormal;
            ModHook.OnModConfigApplied -= OnModConfigApplied;
            ModHook.OnPaperOpened -= OnPaperOpened;
            ModHook.OnAfterhourEventStarted -= OnAfterhourEventStarted;
            ModHook.OnAfterhourEventEnded -= OnAfterhourEventEnded;
        }

        public void Record(string category, string type, string level, string message, string stackTrace = null, JObject data = null)
        {
            if (_reentryGuard) return;
            _reentryGuard = true;
            try
            {
                string cat = category ?? "mcp";
                var entry = new BufferedEvent
                {
                    Seq = _nextSeq++,
                    TimestampUtc = DateTime.UtcNow.ToString("o"),
                    Category = cat,
                    Type = type ?? "event",
                    Level = level ?? "info",
                    Message = Truncate(message, 1024),
                    StackTrace = Truncate(stackTrace, 2048),
                    Data = data
                };

                if (string.Equals(cat, "unity_log", StringComparison.Ordinal))
                    _unityLogRing.Push(entry);
                else
                    _lifecycleRing.Push(entry);
            }
            finally
            {
                _reentryGuard = false;
            }
        }

        public List<BufferedEvent> Poll(long sinceSeq, bool includeUnityLogs, int limit)
        {
            if (limit <= 0) limit = 50;
            if (limit > 200) limit = 200;

            var merged = new List<BufferedEvent>();
            _lifecycleRing.CollectSince(sinceSeq, merged);
            if (includeUnityLogs)
                _unityLogRing.CollectSince(sinceSeq, merged);

            merged.Sort((a, b) => a.Seq.CompareTo(b.Seq));
            if (merged.Count > limit)
                merged.RemoveRange(limit, merged.Count - limit);

            return merged;
        }

        private void OnUnityLogMessage(string condition, string stackTrace, LogType type)
        {
            string level;
            bool includeStack = false;
            switch (type)
            {
                case LogType.Warning:
                    level = "warning";
                    break;
                case LogType.Error:
                case LogType.Assert:
                    level = "error";
                    includeStack = true;
                    break;
                case LogType.Exception:
                    level = "exception";
                    includeStack = true;
                    break;
                default:
                    level = "info";
                    break;
            }

            Record("unity_log", "UnityLog." + type, level, condition, includeStack ? stackTrace : null);
        }

        private void OnNewGameStarted(string scenarioId)
        {
            Record("lifecycle", "OnNewGameStarted", "info", "New game started",
                data: new JObject { ["scenario_id"] = scenarioId ?? string.Empty });
        }

        private void OnGameLoadedLate() => Record("lifecycle", "OnGameLoadedLate", "info", "Game loaded");
        private void OnShutterOpenedEarly() => Record("lifecycle", "OnShutterOpenedEarly", "info", "Shutter opening");
        private void OnShutterOpenedLate() => Record("lifecycle", "OnShutterOpenedLate", "info", "Shutter opened");
        private void OnShutterClosedEarly() => Record("lifecycle", "OnShutterClosedEarly", "info", "Shutter closing");
        private void OnShutterClosedLate() => Record("lifecycle", "OnShutterClosedLate", "info", "Shutter closed");
        private void OnGoingSleepEarly() => Record("lifecycle", "OnGoingSleepEarly", "info", "Going to sleep");
        private void OnGoingSleepLate() => Record("lifecycle", "OnGoingSleepLate", "info", "Went to sleep");
        private void OnWakingUpEarly() => Record("lifecycle", "OnWakingUpEarly", "info", "Waking up");
        private void OnWakingUpLate() => Record("lifecycle", "OnWakingUpLate", "info", "Woke up");
        private void OnLeavingStoreEarly() => Record("lifecycle", "OnLeavingStoreEarly", "info", "Leaving store");
        private void OnReturningStoreLate() => Record("lifecycle", "OnReturningStoreLate", "info", "Returned to store");
        private void OnHandlingNightlyServicesLate() => Record("lifecycle", "OnHandlingNightlyServicesLate", "info", "Nightly services handled");

        private void OnGenerateCustomerNormal(StoreClientManager _)
        {
            Record("lifecycle", "OnGenerateCustomerNormal", "info", "Customer generated");
        }

        private void OnModConfigApplied(string modId)
        {
            Record("lifecycle", "OnModConfigApplied", "info", "Mod config applied",
                data: new JObject { ["mod_id"] = modId ?? string.Empty });
        }

        private void OnPaperOpened(string bookId, PaperUI _)
        {
            Record("lifecycle", "OnPaperOpened", "info", "Paper opened",
                data: new JObject { ["book_id"] = bookId ?? string.Empty });
        }

        private void OnAfterhourEventStarted(string locationId, string eventId)
        {
            Record("lifecycle", "OnAfterhourEventStarted", "info", "Afterhour event started",
                data: new JObject
                {
                    ["location_id"] = locationId ?? string.Empty,
                    ["event_id"] = eventId ?? string.Empty
                });
        }

        private void OnAfterhourEventEnded(string locationId, string eventId)
        {
            Record("lifecycle", "OnAfterhourEventEnded", "info", "Afterhour event ended",
                data: new JObject
                {
                    ["location_id"] = locationId ?? string.Empty,
                    ["event_id"] = eventId ?? string.Empty
                });
        }

        private static string Truncate(string value, int maxLen)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= maxLen) return value;
            return value.Substring(0, maxLen) + "...(truncated)";
        }
    }
}
