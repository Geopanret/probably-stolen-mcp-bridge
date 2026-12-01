using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace ProbablyStolen.MCP.Core
{
    public sealed class McpToolDefinition
    {
        public string ModId;
        public string Name;
        public string Description;
        public JObject InputSchema;
        public bool IsWriteAction;
        public Func<JObject, object> SyncHandler;
        public Action<JObject, Action<JToken, bool>> AsyncHandler;
    }

    public static class McpToolRegistry
    {
        private static readonly Dictionary<string, McpToolDefinition> Tools =
            new Dictionary<string, McpToolDefinition>(StringComparer.Ordinal);
        private static readonly List<string> RegistrationOrder = new List<string>();

        /// <summary>
        /// Public extension API allowing built-in modules and third-party Workshop mods
        /// to register synchronous MCP tools. Write tools are automatically gated by AllowControl.
        /// </summary>
        public static void RegisterTool(
            string modId,
            string name,
            string description,
            string inputSchemaJson,
            bool isWriteAction,
            Func<JObject, object> handler)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("Tool name cannot be empty.", nameof(name));
            if (handler == null)
                throw new ArgumentNullException(nameof(handler));

            RegisterInternal(modId, name, description, inputSchemaJson, isWriteAction, handler, null);
        }

        /// <summary>
        /// Register an asynchronous main-thread MCP tool (e.g. coroutine-driven input/drag).
        /// The handler must invoke complete(payload, isError) once finished.
        /// </summary>
        public static void RegisterAsyncTool(
            string modId,
            string name,
            string description,
            string inputSchemaJson,
            bool isWriteAction,
            Action<JObject, Action<JToken, bool>> asyncHandler)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("Tool name cannot be empty.", nameof(name));
            if (asyncHandler == null)
                throw new ArgumentNullException(nameof(asyncHandler));

            RegisterInternal(modId, name, description, inputSchemaJson, isWriteAction, null, asyncHandler);
        }

        private static void RegisterInternal(
            string modId,
            string name,
            string description,
            string inputSchemaJson,
            bool isWriteAction,
            Func<JObject, object> syncHandler,
            Action<JObject, Action<JToken, bool>> asyncHandler)
        {
            JObject schema = string.IsNullOrWhiteSpace(inputSchemaJson)
                ? new JObject { ["type"] = "object", ["properties"] = new JObject() }
                : JObject.Parse(inputSchemaJson);

            if (!Tools.ContainsKey(name))
                RegistrationOrder.Add(name);

            Tools[name] = new McpToolDefinition
            {
                ModId = string.IsNullOrWhiteSpace(modId) ? "unknown" : modId,
                Name = name,
                Description = description ?? string.Empty,
                InputSchema = schema,
                IsWriteAction = isWriteAction,
                SyncHandler = syncHandler,
                AsyncHandler = asyncHandler
            };
        }

        public static bool UnregisterTool(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            bool removed = Tools.Remove(name);
            if (removed)
                RegistrationOrder.Remove(name);
            return removed;
        }

        public static void UnregisterByMod(string modId)
        {
            if (string.IsNullOrWhiteSpace(modId)) return;
            var toRemove = new List<string>();
            foreach (var kv in Tools)
            {
                if (string.Equals(kv.Value.ModId, modId, StringComparison.Ordinal))
                    toRemove.Add(kv.Key);
            }

            for (int i = 0; i < toRemove.Count; i++)
            {
                Tools.Remove(toRemove[i]);
                RegistrationOrder.Remove(toRemove[i]);
            }
        }

        public static bool TryGetTool(string name, out McpToolDefinition definition)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                definition = null;
                return false;
            }
            return Tools.TryGetValue(name, out definition);
        }

        public static JArray BuildToolsListJson()
        {
            var arr = new JArray();
            for (int i = 0; i < RegistrationOrder.Count; i++)
            {
                if (!Tools.TryGetValue(RegistrationOrder[i], out McpToolDefinition def))
                    continue;

                var item = new JObject
                {
                    ["name"] = def.Name,
                    ["description"] = def.Description,
                    ["inputSchema"] = def.InputSchema != null ? def.InputSchema.DeepClone() : new JObject { ["type"] = "object" },
                    ["annotations"] = new JObject
                    {
                        ["readOnlyHint"] = !def.IsWriteAction,
                        ["destructiveHint"] = def.IsWriteAction
                    }
                };

                arr.Add(item);
            }
            return arr;
        }
    }
}
