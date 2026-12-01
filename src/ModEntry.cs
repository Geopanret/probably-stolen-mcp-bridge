using System;
using ProbablyStolen.MCP.Config;
using ProbablyStolen.MCP.Core;
using ProbablyStolen.MCP.Input;
using ProbablyStolen.MCP.Tools;
using ProbablyStolen.MCP.Transport;
using UnityEngine;

namespace ProbablyStolen.MCP
{
    public sealed class ModEntry : IMod
    {
        public const string ModId = McpModConfig.ModId;
        public const string ModVersion = "0.1.1";

        internal static ModLog Log { get; private set; }
        internal static McpModConfig Config { get; private set; }
        internal static EventLogBuffer Events { get; private set; }
        internal static RuntimeRefStore Refs { get; private set; }
        internal static ActionGuard Guard { get; private set; }

        private bool _enabled;
        private GameObject _runnerObject;
        private McpRunnerBehaviour _runner;

        public void Init(ModManifest manifest)
        {
            Log = new ModLog(manifest);
            Config = new McpModConfig();
            Config.Initialize();
            Events = new EventLogBuffer(512);
            Refs = new RuntimeRefStore();
            Log.Log("Initialized ProbablyStolen.MCP v" + (manifest != null ? manifest.ModVersion : ModVersion));
        }

        public void OnEnable()
        {
            if (_enabled) return;
            _enabled = true;

            if (Config == null)
            {
                Config = new McpModConfig();
                Config.Initialize();
            }

            if (Events == null) Events = new EventLogBuffer(512);
            if (Refs == null) Refs = new RuntimeRefStore();

            CreateRunner();
            VirtualInputBridge.Install(LogInfo, LogWarn);

            Guard = new ActionGuard(
                events: Events,
                getDefaultTimeout: () => Config != null ? Config.ActionTimeoutSeconds : 5.0f,
                isRuntimeAvailable: () => _runner != null,
                globalRollback: () =>
                {
                    VirtualInputBridge.AbortActiveItemDrag();
                    VirtualInputBridge.Release();
                });

            Events.Subscribe();
            ReadStateTools.Register(ModId, Events);
            ScreenshotTools.Register(ModId, () => _runner);
            DiscoveryTools.Register(ModId, Refs);
            InventoryTools.Register(ModId, Refs);
            InspectTools.Register(ModId, Refs, () => Config != null && Config.AllowInspectReflection);
            ControlInputTools.Register(ModId, Refs, Guard, Config);

            Config.ServerSettingsChanged += OnServerSettingsChanged;
            Events.Record("mcp", "ModEnabled", "info", "MCP Bridge enabled");
            LogInfo("Enabled. Loopback server enabled=" + Config.ServerEnabled + ", port=" + Config.ListenPort);
        }

        public void OnDisable()
        {
            if (!_enabled) return;
            _enabled = false;

            if (Config != null)
            {
                Config.ServerSettingsChanged -= OnServerSettingsChanged;
            }

            Guard?.ForceAbortAll();
            Guard = null;

            VirtualInputBridge.Uninstall(LogInfo);
            ScreenshotTools.Reset();
            DestroyRunner();
            McpToolRegistry.UnregisterByMod(ModId);
            Refs?.Clear();

            if (Events != null)
            {
                Events.Record("mcp", "ModDisabled", "info", "MCP Bridge disabled");
                Events.Unsubscribe();
            }

            LogInfo("Disabled and cleaned up.");
        }

        private void OnServerSettingsChanged()
        {
            if (_runner != null)
            {
                _runner.ApplyConfig(Config);
            }
        }

        private void CreateRunner()
        {
            if (_runnerObject != null) return;
            _runnerObject = new GameObject("ProbablyStolen.MCP.Runner");
            UnityEngine.Object.DontDestroyOnLoad(_runnerObject);
            _runnerObject.hideFlags = HideFlags.HideAndDontSave;
            _runner = _runnerObject.AddComponent<McpRunnerBehaviour>();
            _runner.Initialize(Config, Events);
        }

        private void DestroyRunner()
        {
            if (_runner != null)
            {
                _runner.Shutdown();
                _runner = null;
            }
            if (_runnerObject != null)
            {
                UnityEngine.Object.Destroy(_runnerObject);
                _runnerObject = null;
            }
        }

        internal static void LogInfo(string msg) => Log?.Log(msg);
        internal static void LogWarn(string msg) => Log?.Warning(msg);
        internal static void LogError(string msg) => Log?.Error(msg);
    }

    internal sealed class McpRunnerBehaviour : MonoBehaviour
    {
        private McpModConfig _config;
        private McpProtocolHandler _protocol;
        private NonBlockingHttpServer _server;

        public void Initialize(McpModConfig config, EventLogBuffer events)
        {
            _config = config;
            _protocol = new McpProtocolHandler(
                serverName: "probably-stolen-mcp-bridge",
                serverVersion: ModEntry.ModVersion,
                isControlAllowed: () => _config != null && _config.AllowControl);

            _server = new NonBlockingHttpServer(
                handleRequestAsync: HandleHttpRequestAsync,
                getBearerToken: () => _config != null ? _config.BearerToken : string.Empty,
                logInfo: ModEntry.LogInfo,
                logWarn: ModEntry.LogWarn,
                logError: ModEntry.LogError);

            ApplyConfig(config);
        }

        public void ApplyConfig(McpModConfig config)
        {
            _config = config;
            if (_server == null || _config == null) return;

            if (_config.ServerEnabled)
            {
                if (!_server.IsListening || _server.Port != _config.ListenPort)
                {
                    _server.Stop();
                    _server.Start(_config.ListenPort);
                }
            }
            else
            {
                _server.Stop();
            }
        }

        private void Update()
        {
            if (_server != null && _server.IsListening)
            {
                _server.PollOnce();
            }

            ModEntry.Guard?.TickFrame();
        }

        private void OnDestroy()
        {
            Shutdown();
        }

        public void Shutdown()
        {
            if (_server != null)
            {
                _server.Stop();
                _server = null;
            }
        }

        private void HandleHttpRequestAsync(HttpRequestData request, Action<HttpResponseData> respond)
        {
            if (_protocol == null)
            {
                respond(HttpResponseData.Json(503, "{\"error\":\"Server not initialized\"}"));
                return;
            }

            _protocol.HandleHttpAsync(request, respond);
        }
    }
}
