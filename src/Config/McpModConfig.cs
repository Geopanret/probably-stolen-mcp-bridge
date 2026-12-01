using System;

namespace ProbablyStolen.MCP.Config
{
    public sealed class McpModConfig
    {
        public const string ModId = "ps_mcp_bridge";
        public const string SectionGeneral = "MCP Server";
        public const string SectionSafety = "Safety & Control";
        public const string SectionAutomation = "Virtual Input & Timing";

        private ConfigEntry<bool> _serverEnabled;
        private ConfigEntry<int> _listenPort;
        private ConfigEntry<bool> _allowControl;
        private ConfigEntry<bool> _allowInspectReflection;
        private ConfigEntry<string> _bearerToken;
        private ConfigEntry<float> _dragDurationSeconds;
        private ConfigEntry<bool> _autoPauseWhenIdle;
        private ConfigEntry<float> _actionTimeoutSeconds;

        public event Action ServerSettingsChanged;

        public bool ServerEnabled => _serverEnabled != null ? _serverEnabled.Value : true;
        public int ListenPort => _listenPort != null ? ClampPort(_listenPort.Value) : 17325;
        public bool AllowControl => _allowControl != null && _allowControl.Value;
        public bool AllowInspectReflection => _allowInspectReflection != null && _allowInspectReflection.Value;
        public string BearerToken => _bearerToken != null ? (_bearerToken.Value ?? string.Empty).Trim() : string.Empty;
        public float DragDurationSeconds => _dragDurationSeconds != null ? _dragDurationSeconds.Value : 0.25f;
        public bool AutoPauseWhenIdle => _autoPauseWhenIdle != null && _autoPauseWhenIdle.Value;
        public float ActionTimeoutSeconds => _actionTimeoutSeconds != null ? _actionTimeoutSeconds.Value : 5.0f;

        public void Initialize()
        {
            ModConfig cfg = ModConfig.For(ModId);

            _serverEnabled = cfg.Define(
                "ServerEnabled",
                true,
                SectionGeneral,
                () => Text("cfg_server_enabled", "Enable Local MCP Server"),
                () => Text("cfg_server_enabled_tip", "Start the loopback-only (127.0.0.1) Streamable HTTP MCP server."));

            _listenPort = cfg.Define(
                "ListenPort",
                17325,
                SectionGeneral,
                () => Text("cfg_listen_port", "Listen Port (127.0.0.1)"),
                1024,
                65535,
                () => Text("cfg_listen_port_tip", "Local TCP port bound strictly to 127.0.0.1 (1024-65535)."));

            _allowControl = cfg.Define(
                "AllowControl",
                false,
                SectionSafety,
                () => Text("cfg_allow_control", "Allow Control (Write / Input Actions)"),
                () => Text("cfg_allow_control_tip", "Safety master switch. Off by default (read-only)."));

            _allowInspectReflection = cfg.Define(
                "AllowInspectReflection",
                false,
                SectionSafety,
                () => Text("cfg_allow_inspect_reflection", "Allow ModReflect Object Inspection"),
                () => Text("cfg_allow_inspect_reflection_tip", "Allow read-only inspection via official ModReflect."));

            _bearerToken = cfg.Define(
                "BearerToken",
                string.Empty,
                SectionSafety,
                () => Text("cfg_bearer_token", "Optional Bearer Token"),
                null,
                () => Text("cfg_bearer_token_tip", "If non-empty, requests must send Authorization: Bearer <token>."));

            _dragDurationSeconds = cfg.Define(
                "DragDurationSeconds",
                0.25f,
                SectionAutomation,
                () => Text("cfg_drag_duration", "Virtual Drag Duration (sec)"),
                0.05f,
                1.5f,
                () => Text("cfg_drag_duration_tip", "Default duration for simulated dragging (0.05-1.5s)."));

            _autoPauseWhenIdle = cfg.Define(
                "AutoPauseWhenIdle",
                false,
                SectionAutomation,
                () => Text("cfg_auto_pause_idle", "Auto-Pause When Idle (Experimental)"),
                () => Text("cfg_auto_pause_idle_tip", "Experimental: pause time scale while waiting for next AI command."));

            _actionTimeoutSeconds = cfg.Define(
                "ActionTimeoutSeconds",
                5.0f,
                SectionAutomation,
                () => Text("cfg_action_timeout", "Action Timeout (sec)"),
                1.0f,
                30.0f,
                () => Text("cfg_action_timeout_tip", "Maximum timeout for a single write/drag/wait action."));

            _serverEnabled.OnChanged += OnServerEnabledChanged;
            _listenPort.OnChanged += OnListenPortChanged;
        }

        public void Dispose()
        {
            if (_serverEnabled != null) _serverEnabled.OnChanged -= OnServerEnabledChanged;
            if (_listenPort != null) _listenPort.OnChanged -= OnListenPortChanged;
        }

        private void OnServerEnabledChanged(bool _)
        {
            ServerSettingsChanged?.Invoke();
        }

        private void OnListenPortChanged(int _)
        {
            ServerSettingsChanged?.Invoke();
        }

        private static int ClampPort(int port)
        {
            if (port < 1024) return 1024;
            if (port > 65535) return 65535;
            return port;
        }

        private static string Text(string key, string fallback)
        {
            try
            {
                string localized = ModHelper.GetLocalized(ModId, key);
                if (!string.IsNullOrEmpty(localized) && !string.Equals(localized, key, StringComparison.Ordinal))
                    return localized;
            }
            catch
            {
                // Fallback to English literal if called before localization tables are loaded.
            }
            return fallback;
        }
    }
}
