using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using ProbablyStolen.MCP.Core;
using ProbablyStolen.MCP.Tools;
using ProbablyStolen.MCP.Transport;

namespace ProbablyStolen.MCP.SelfTest
{
    public static class Program
    {
        public static int Main(string[] args)
        {
            if (args.Length < 2)
            {
                Console.Error.WriteLine("Usage: M1SelfTest <gameManagedDir> <stageModFolder>");
                return 2;
            }

            string managedDir = args[0];
            string stageDir = args[1];
            string modDll = Path.Combine(stageDir, "ProbablyStolen.MCP.dll");

            Console.WriteLine("=== [1/2] Official ModScanner Whole-Folder Verification (M1+M2+M3) ===");
            if (!RunModScanner(managedDir, stageDir, modDll))
                return 1;

            Console.WriteLine();
            Console.WriteLine("=== [2/2] Loopback Streamable HTTP MCP Protocol Verification (M1+M2+M3) ===");
            if (!RunLoopbackMcpTest())
                return 1;

            Console.WriteLine();
            Console.WriteLine("ALL M1+M2+M3 SELF-TESTS PASSED.");
            return 0;
        }

        private static bool RunModScanner(string managedDir, string stageDir, string modDll)
        {
            var allowedRefs = new List<string>();
            foreach (string file in System.IO.Directory.GetFiles(managedDir, "*.dll"))
            {
                allowedRefs.Add(Path.GetFileNameWithoutExtension(file));
            }

            // localFolder = false exercises the strictest Workshop folder rules
            var result = ModScanner.Scan(new[] { modDll }, allowedRefs, stageDir, false);
            Console.WriteLine("MethodsScanned: " + result.MethodsScanned);
            Console.WriteLine("Refused: " + result.Refused);
            Console.WriteLine("Error: " + (result.Error ?? "<none>"));
            Console.WriteLine("Capabilities: [" + string.Join(", ", result.Capabilities) + "]");
            Console.WriteLine("DeprecatedCapabilities: [" + string.Join(", ", result.DeprecatedCapabilities) + "]");
            Console.WriteLine("HardFlags: " + result.HardFlags.Count);
            Console.WriteLine("Findings: " + result.Findings.Count);

            if (result.Refused || !string.IsNullOrEmpty(result.Error) || result.HardFlags.Count > 0
                || result.UsesDeprecatedCapability || result.UsesDeprecatedReflection)
            {
                Console.Error.WriteLine("FAIL: ModScanner reported violation(s):\n" + result.FormatFindings(30));
                return false;
            }

            foreach (string cap in result.Capabilities)
            {
                if (!string.Equals(cap, "network", StringComparison.Ordinal))
                {
                    Console.Error.WriteLine("FAIL: Unexpected capability detected: " + cap);
                    return false;
                }
            }

            Console.WriteLine("PASS: ModScanner whole-folder Workshop scan passed (only 'network', 0 hard flags, 0 deprecated).");
            return true;
        }

        private static bool RunLoopbackMcpTest()
        {
            var events = new EventLogBuffer(64);
            var refs = new RuntimeRefStore();
            bool inspectAllowed = false;
            bool controlAllowed = false;

            var guard = new ActionGuard(
                events: events,
                getDefaultTimeout: () => 5.0f,
                isRuntimeAvailable: () => false);

            events.Record("mcp", "SelfTestBoot", "info", "M1+M2+M3 self-test started");
            events.Record("unity_log", "UnityLog.Warning", "warning", "Sample warning for poll test");

            ReadStateTools.Register("ps_mcp_bridge", events);
            ScreenshotTools.Register("ps_mcp_bridge", () => null);
            DiscoveryTools.Register("ps_mcp_bridge", refs);
            InventoryTools.Register("ps_mcp_bridge", refs);
            InspectTools.Register("ps_mcp_bridge", refs, () => inspectAllowed);
            ControlInputTools.Register("ps_mcp_bridge", refs, guard, config: null);

            // Synthetic guarded sync tool to verify Post-Action Delta + Single-Flight lock
            McpToolRegistry.RegisterAsyncTool(
                modId: "ps_mcp_bridge",
                name: "ps_test_guarded_action",
                description: "Synthetic guarded action for M3 Single-Flight & Delta self-test.",
                inputSchemaJson: "{\"type\":\"object\",\"properties\":{\"delay_ms\":{\"type\":\"integer\"}}}",
                isWriteAction: true,
                asyncHandler: (args, complete) =>
                {
                    int delayMs = args.Value<int?>("delay_ms") ?? 0;
                    guard.ExecuteSync("ps_test_guarded_action", ctx =>
                    {
                        events.Record("mcp", "SyntheticActionRan", "info", "Executed synthetic guarded action");
                        if (delayMs > 0) Thread.Sleep(delayMs);
                        ctx.Details = new JObject { ["note"] = "delta_ok" };
                        return true;
                    }, complete);
                });

            var sampleSlot = new SlotMarker { index = 7, numTransfer = 3, priority = 2 };
            string sampleRefId = refs.Register(sampleSlot, "obj");

            var protocol = new McpProtocolHandler("probably-stolen-mcp-bridge", "0.1.0", () => controlAllowed);
            var server = new NonBlockingHttpServer(
                handleRequestAsync: (req, respond) => protocol.HandleHttpAsync(req, respond),
                getBearerToken: () => string.Empty,
                logInfo: m => Console.WriteLine("[Server] " + m),
                logWarn: m => Console.WriteLine("[Server WARN] " + m),
                logError: m => Console.Error.WriteLine("[Server ERR] " + m));

            if (!server.Start(0))
            {
                Console.Error.WriteLine("FAIL: Could not start NonBlockingHttpServer.");
                return false;
            }

            int port = server.Port;
            string baseUrl = "http://127.0.0.1:" + port;
            bool running = true;

            var pumpThread = new Thread(() =>
            {
                while (running)
                {
                    server.PollOnce();
                    Thread.Sleep(5);
                }
            });
            pumpThread.IsBackground = true;
            pumpThread.Start();

            try
            {
                using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) })
                {
                    // 1. GET /health
                    var healthResp = http.GetAsync(baseUrl + "/health").GetAwaiter().GetResult();
                    if ((int)healthResp.StatusCode != 200) return false;

                    // 2. initialize + notifications/initialized
                    var initJson = PostMcp(http, baseUrl + "/mcp", "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-03-26\",\"capabilities\":{},\"clientInfo\":{\"name\":\"selftest\",\"version\":\"1.0\"}}}", out int initStatus);
                    if (initStatus != 200 || initJson["result"]?["serverInfo"]?["name"]?.ToString() != "probably-stolen-mcp-bridge")
                        return false;
                    PostMcpRaw(http, baseUrl + "/mcp", "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}", out int notifStatus);
                    if (notifStatus != 202) return false;

                    // 3. tools/list (9 GET + 9 POST + 1 synthetic test tool = 19)
                    var listJson = PostMcp(http, baseUrl + "/mcp", "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\",\"params\":{}}", out int listStatus);
                    var tools = listJson["result"]?["tools"] as JArray;
                    Console.WriteLine("tools/list -> " + listStatus + " count=" + (tools != null ? tools.Count : 0));
                    if (listStatus != 200 || tools == null || tools.Count != 19) return false;

                    // 4. M1 GET checks (+ screenshot read-only runtime check)
                    var stateObj = CallTool(http, baseUrl, 3, "ps_get_game_state", "{}", out bool stateErr);
                    if (stateErr || stateObj?.Value<bool>("ok") != true) return false;

                    var shotObj = CallTool(http, baseUrl, 12, "ps_capture_screenshot", "{\"format\":\"jpeg\",\"max_width\":640}", out bool shotErr);
                    Console.WriteLine("ps_capture_screenshot (AllowControl=false, no Unity runner) -> " + shotObj);
                    if (!shotErr || shotObj?.Value<string>("error_code") != "RUNTIME_UNAVAILABLE") return false;

                    var pollObj = CallTool(http, baseUrl, 4, "ps_poll_events", "{\"since_seq\":0,\"include_unity_logs\":true,\"limit\":10}", out bool pollErr);
                    if (pollErr || pollObj?.Value<int>("count") != 2) return false;

                    // 5. M2 GET + ModReflect gate checks
                    var inspectDenied = CallTool(http, baseUrl, 5, "ps_inspect_object", "{\"target_type_or_ref\":\"" + sampleRefId + "\",\"member_filter\":\"index,numTransfer\"}", out _);
                    if (inspectDenied?.Value<string>("error_code") != "INSPECT_REFLECTION_DISABLED") return false;

                    inspectAllowed = true;
                    var inspectOk = CallTool(http, baseUrl, 6, "ps_inspect_object", "{\"target_type_or_ref\":\"" + sampleRefId + "\",\"member_filter\":\"index,numTransfer,priority\"}", out bool inspectErr);
                    if (inspectErr || inspectOk?["members"]?.Value<int>("index") != 7) return false;

                    // 6. M3 AllowControl=false MUST block all POST tools
                    var dragDenied = CallTool(http, baseUrl, 7, "ps_drag_item", "{\"item_unique_id\":1,\"screen_x\":100,\"screen_y\":100}", out bool dragDeniedErr);
                    Console.WriteLine("ps_drag_item (AllowControl=false) -> " + dragDenied);
                    if (!dragDeniedErr || dragDenied?.Value<string>("error_code") != "CONTROL_DISABLED") return false;

                    var ptrDenied = CallTool(http, baseUrl, 8, "ps_pointer_action", "{\"x\":100,\"y\":100,\"mode\":\"click\"}", out bool ptrDeniedErr);
                    if (!ptrDeniedErr || ptrDenied?.Value<string>("error_code") != "CONTROL_DISABLED") return false;

                    // 7. M3 AllowControl=true: verify Post-Action Delta envelope & param validation
                    controlAllowed = true;
                    var guardedOk = CallTool(http, baseUrl, 9, "ps_test_guarded_action", "{\"delay_ms\":10}", out bool guardedErr);
                    Console.WriteLine("ps_test_guarded_action (AllowControl=true) -> " + guardedOk);
                    if (guardedErr || guardedOk?.Value<bool>("ok") != true) return false;
                    if (guardedOk?["events_delta"] == null || ((JArray)guardedOk["events_delta"]).Count != 1) return false;
                    if (guardedOk?["state_hint"] == null) return false;

                    var badKey = CallTool(http, baseUrl, 10, "ps_press_key", "{\"key_code\":\"NotARealKey\"}", out bool badKeyErr);
                    Console.WriteLine("ps_press_key (invalid key) -> " + badKey);
                    if (!badKeyErr || badKey?.Value<string>("error_code") != "INVALID_KEY_CODE") return false;

                    var badScale = CallTool(http, baseUrl, 11, "ps_set_time_scale", "{}", out bool badScaleErr);
                    if (!badScaleErr || badScale?.Value<string>("error_code") != "INVALID_PARAMS") return false;

                    // 8. M3 Single-Flight lock check (direct guard re-entry)
                    string secondErrorCode = null;
                    guard.ExecuteSync("outer_lock_test", _ =>
                    {
                        guard.ExecuteSync("inner_concurrent_test", __ => true, (payload, isErr) =>
                        {
                            secondErrorCode = payload?["error_code"]?.ToString();
                        });
                        return true;
                    }, (_, __) => { });
                    Console.WriteLine("Single-Flight concurrent check -> error_code=" + secondErrorCode);
                    if (secondErrorCode != "ACTION_IN_PROGRESS") return false;
                }

                Console.WriteLine("PASS: All M1+M2+M3 Streamable HTTP MCP loopback checks succeeded.");
                return true;
            }
            finally
            {
                running = false;
                pumpThread.Join(1000);
                server.Stop();
                McpToolRegistry.UnregisterByMod("ps_mcp_bridge");
            }
        }

        private static JObject CallTool(HttpClient http, string baseUrl, int id, string toolName, string argsJson, out bool isError)
        {
            isError = false;
            string req = "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"tools/call\",\"params\":{\"name\":\"" + toolName + "\",\"arguments\":" + argsJson + "}}";
            var env = PostMcp(http, baseUrl + "/mcp", req, out int status);
            if (status != 200 || env["result"] == null) return null;
            isError = env["result"]?.Value<bool>("isError") ?? false;
            string text = env["result"]?["content"]?[0]?["text"]?.ToString();
            return string.IsNullOrEmpty(text) ? null : JObject.Parse(text);
        }

        private static JObject PostMcp(HttpClient http, string url, string json, out int statusCode)
        {
            string body = PostMcpRaw(http, url, json, out statusCode);
            return JObject.Parse(body);
        }

        private static string PostMcpRaw(HttpClient http, string url, string json, out int statusCode)
        {
            using (var content = new StringContent(json, Encoding.UTF8, "application/json"))
            {
                var resp = http.PostAsync(url, content).GetAwaiter().GetResult();
                statusCode = (int)resp.StatusCode;
                return resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            }
        }
    }
}
