using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ProbablyStolen.MCP.Core;

namespace ProbablyStolen.MCP.Transport
{
    /// <summary>
    /// MCP Streamable HTTP (JSON-RPC 2.0) protocol handler.
    /// Supports both synchronous GET tools and coroutine-backed asynchronous POST tools.
    /// </summary>
    public sealed class McpProtocolHandler
    {
        public const string ProtocolVersion = "2025-03-26";

        private readonly string _serverName;
        private readonly string _serverVersion;
        private readonly Func<bool> _isControlAllowed;
        private readonly string _sessionId;
        private DateTime _lastMcpActivityUtc;

        public McpProtocolHandler(
            string serverName,
            string serverVersion,
            Func<bool> isControlAllowed)
        {
            _serverName = serverName ?? "probably-stolen-mcp-bridge";
            _serverVersion = serverVersion ?? "0.1.0";
            _isControlAllowed = isControlAllowed ?? (() => false);
            _sessionId = Guid.NewGuid().ToString("N");
            _lastMcpActivityUtc = DateTime.UtcNow;
        }

        public HttpResponseData HandleHttp(HttpRequestData req)
        {
            HttpResponseData syncResult = null;
            HandleHttpAsync(req, r => syncResult = r);
            return syncResult ?? HttpResponseData.Empty(202);
        }

        public void HandleHttpAsync(HttpRequestData req, Action<HttpResponseData> respond)
        {
            string path = (req.Path ?? "/").TrimEnd('/');
            if (string.IsNullOrEmpty(path)) path = "/";

            if (path.Equals("/health", StringComparison.OrdinalIgnoreCase))
            {
                double idleSeconds = Math.Max(0.0, (DateTime.UtcNow - _lastMcpActivityUtc).TotalSeconds);
                var health = new JObject
                {
                    ["ok"] = true,
                    ["server"] = _serverName,
                    ["version"] = _serverVersion,
                    ["protocolVersion"] = ProtocolVersion,
                    ["allow_control"] = _isControlAllowed(),
                    ["idle_seconds"] = Math.Round(idleSeconds, 1),
                    ["last_mcp_activity_utc"] = _lastMcpActivityUtc.ToString("o")
                };
                respond(HttpResponseData.Json(200, health.ToString(Formatting.None)));
                return;
            }

            if (!path.Equals("/mcp", StringComparison.OrdinalIgnoreCase))
            {
                respond(HttpResponseData.Json(404, "{\"error\":\"Not found. Use POST /mcp or GET /health.\"}"));
                return;
            }

            if (string.Equals(req.Method, "GET", StringComparison.OrdinalIgnoreCase))
            {
                respond(HttpResponseData.Json(405, "{\"error\":\"SSE stream not enabled; send JSON-RPC requests via POST /mcp.\"}"));
                return;
            }

            if (string.Equals(req.Method, "DELETE", StringComparison.OrdinalIgnoreCase))
            {
                respond(HttpResponseData.Empty(200));
                return;
            }

            if (!string.Equals(req.Method, "POST", StringComparison.OrdinalIgnoreCase))
            {
                respond(HttpResponseData.Json(405, "{\"error\":\"Method not allowed\"}"));
                return;
            }

            _lastMcpActivityUtc = DateTime.UtcNow;
            HandleJsonRpcAsync(req.Body, respond);
        }

        private void HandleJsonRpcAsync(string rawBody, Action<HttpResponseData> respond)
        {
            if (string.IsNullOrWhiteSpace(rawBody))
            {
                respond(JsonRpcErrorResponse(null, -32700, "Empty request body"));
                return;
            }

            JToken parsed;
            try
            {
                parsed = JToken.Parse(rawBody);
            }
            catch (Exception ex)
            {
                respond(JsonRpcErrorResponse(null, -32700, "Parse error: " + ex.Message));
                return;
            }

            if (!(parsed is JObject rpc))
            {
                respond(JsonRpcErrorResponse(null, -32600, "Invalid Request: expected JSON object"));
                return;
            }

            JToken idToken = rpc["id"];
            string method = rpc.Value<string>("method");
            JObject paramsObj = rpc["params"] as JObject ?? new JObject();

            if (string.IsNullOrEmpty(method))
            {
                respond(JsonRpcErrorResponse(idToken, -32600, "Invalid Request: missing method"));
                return;
            }

            bool isNotification = idToken == null || idToken.Type == JTokenType.Null;
            if (method.StartsWith("notifications/", StringComparison.Ordinal))
            {
                respond(HttpResponseData.Empty(202));
                return;
            }

            switch (method)
            {
                case "initialize":
                    respond(HandleInitialize(idToken));
                    return;

                case "ping":
                    respond(JsonRpcResultResponse(idToken, new JObject()));
                    return;

                case "tools/list":
                    respond(JsonRpcResultResponse(idToken, new JObject
                    {
                        ["tools"] = McpToolRegistry.BuildToolsListJson()
                    }));
                    return;

                case "tools/call":
                    HandleToolsCallAsync(idToken, paramsObj, respond);
                    return;

                default:
                    respond(isNotification
                        ? HttpResponseData.Empty(202)
                        : JsonRpcErrorResponse(idToken, -32601, "Method not found: " + method));
                    return;
            }
        }

        private HttpResponseData HandleInitialize(JToken idToken)
        {
            var result = new JObject
            {
                ["protocolVersion"] = ProtocolVersion,
                ["capabilities"] = new JObject
                {
                    ["tools"] = new JObject
                    {
                        ["listChanged"] = false
                    }
                },
                ["serverInfo"] = new JObject
                {
                    ["name"] = _serverName,
                    ["version"] = _serverVersion
                }
            };

            HttpResponseData resp = JsonRpcResultResponse(idToken, result);
            resp.ExtraHeaders["Mcp-Session-Id"] = _sessionId;
            return resp;
        }

        private void HandleToolsCallAsync(JToken idToken, JObject paramsObj, Action<HttpResponseData> respond)
        {
            string toolName = paramsObj.Value<string>("name");
            JObject args = paramsObj["arguments"] as JObject ?? new JObject();

            if (string.IsNullOrWhiteSpace(toolName))
            {
                respond(JsonRpcErrorResponse(idToken, -32602, "Invalid params: missing tool name"));
                return;
            }

            if (!McpToolRegistry.TryGetTool(toolName, out McpToolDefinition def))
            {
                respond(JsonRpcErrorResponse(idToken, -32602, "Unknown tool: " + toolName));
                return;
            }

            if (def.IsWriteAction && !_isControlAllowed())
            {
                var denied = new JObject
                {
                    ["ok"] = false,
                    ["error_code"] = "CONTROL_DISABLED",
                    ["message"] = "Write/control actions are disabled. Enable 'Allow Control' in ModConfig for ps_mcp_bridge."
                };
                respond(ToolCallResponse(idToken, denied, isError: true));
                return;
            }

            if (def.AsyncHandler != null)
            {
                bool completed = false;
                try
                {
                    def.AsyncHandler(args, (payload, isError) =>
                    {
                        if (completed) return;
                        completed = true;
                        respond(ToolCallResponse(idToken, payload ?? new JObject { ["ok"] = !isError }, isError));
                    });
                }
                catch (Exception ex)
                {
                    if (!completed)
                    {
                        completed = true;
                        var errObj = new JObject
                        {
                            ["ok"] = false,
                            ["error_code"] = "TOOL_EXECUTION_ERROR",
                            ["tool"] = toolName,
                            ["message"] = ex.Message
                        };
                        respond(ToolCallResponse(idToken, errObj, isError: true));
                    }
                }
                return;
            }

            try
            {
                object output = def.SyncHandler(args);
                JToken payload = output as JToken ?? (output != null ? JToken.FromObject(output) : new JObject { ["ok"] = true });
                respond(ToolCallResponse(idToken, payload, isError: false));
            }
            catch (Exception ex)
            {
                var errObj = new JObject
                {
                    ["ok"] = false,
                    ["error_code"] = "TOOL_EXECUTION_ERROR",
                    ["tool"] = toolName,
                    ["message"] = ex.Message
                };
                respond(ToolCallResponse(idToken, errObj, isError: true));
            }
        }

        private HttpResponseData ToolCallResponse(JToken idToken, JToken payload, bool isError)
        {
            JArray contentArray;
            if (!isError && payload is JObject obj && obj["__mcp_content"] is JArray customContent)
            {
                contentArray = customContent;
            }
            else
            {
                contentArray = new JArray
                {
                    new JObject
                    {
                        ["type"] = "text",
                        ["text"] = payload.ToString(Formatting.None)
                    }
                };
            }

            var result = new JObject
            {
                ["content"] = contentArray,
                ["isError"] = isError
            };

            HttpResponseData resp = JsonRpcResultResponse(idToken, result);
            resp.ExtraHeaders["Mcp-Session-Id"] = _sessionId;
            return resp;
        }

        private static HttpResponseData JsonRpcResultResponse(JToken idToken, JToken result)
        {
            var env = new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = idToken != null ? idToken.DeepClone() : JValue.CreateNull(),
                ["result"] = result ?? new JObject()
            };
            return HttpResponseData.Json(200, env.ToString(Formatting.None));
        }

        private static HttpResponseData JsonRpcErrorResponse(JToken idToken, int code, string message)
        {
            var env = new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = idToken != null ? idToken.DeepClone() : JValue.CreateNull(),
                ["error"] = new JObject
                {
                    ["code"] = code,
                    ["message"] = message ?? "Unknown error"
                }
            };
            return HttpResponseData.Json(200, env.ToString(Formatting.None));
        }
    }
}
