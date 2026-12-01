using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace ProbablyStolen.MCP.Core
{
    /// <summary>
    /// Weak-reference handle table mapping live Unity objects, Interactables,
    /// GameInventories, and GameItems to short stable ref_id strings (e.g. "ui_1", "inv_3").
    /// </summary>
    public sealed class RuntimeRefStore
    {
        private sealed class Entry
        {
            public string RefId;
            public WeakReference Target;
        }

        private readonly Dictionary<string, Entry> _idToEntry = new Dictionary<string, Entry>(StringComparer.Ordinal);
        private readonly ConditionalWeakTable<object, string> _objToId = new ConditionalWeakTable<object, string>();
        private long _counter;
        private int _opsSincePrune;

        public string Register(object obj, string prefix = "ref")
        {
            if (IsDead(obj)) return string.Empty;

            if (_objToId.TryGetValue(obj, out string existingId))
            {
                if (_idToEntry.ContainsKey(existingId))
                    return existingId;
            }

            string cleanPrefix = string.IsNullOrWhiteSpace(prefix) ? "ref" : prefix;
            string id = cleanPrefix + "_" + (++_counter);

            _idToEntry[id] = new Entry
            {
                RefId = id,
                Target = new WeakReference(obj)
            };

            try
            {
                _objToId.Remove(obj);
                _objToId.Add(obj, id);
            }
            catch
            {
                // Safe fallback if value-type or concurrent edge.
            }

            if (++_opsSincePrune >= 256)
            {
                PruneDead();
            }

            return id;
        }

        public bool TryResolve(string refId, out object obj)
        {
            obj = null;
            if (string.IsNullOrWhiteSpace(refId)) return false;

            if (!_idToEntry.TryGetValue(refId, out Entry entry))
                return false;

            object target = entry.Target.Target;
            if (IsDead(target))
            {
                _idToEntry.Remove(refId);
                return false;
            }

            obj = target;
            return true;
        }

        public bool TryResolve<T>(string refId, out T typed) where T : class
        {
            typed = null;
            if (!TryResolve(refId, out object obj)) return false;
            typed = obj as T;
            return typed != null;
        }

        public int PruneDead()
        {
            _opsSincePrune = 0;
            var deadKeys = new List<string>();
            foreach (var kv in _idToEntry)
            {
                if (IsDead(kv.Value.Target.Target))
                    deadKeys.Add(kv.Key);
            }

            for (int i = 0; i < deadKeys.Count; i++)
            {
                _idToEntry.Remove(deadKeys[i]);
            }
            return deadKeys.Count;
        }

        public void Clear()
        {
            _idToEntry.Clear();
            _opsSincePrune = 0;
        }

        public int Count => _idToEntry.Count;

        private static bool IsDead(object obj)
        {
            if (obj == null) return true;
            if (obj is UnityEngine.Object uo)
            {
                try
                {
                    return uo == null;
                }
                catch
                {
                    // Outside Unity native runtime (headless unit test), treat non-null managed ref as alive.
                    return false;
                }
            }
            return false;
        }
    }
}
