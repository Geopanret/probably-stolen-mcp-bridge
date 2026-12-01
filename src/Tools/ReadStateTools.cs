using System;
using System.Collections;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using ProbablyStolen.MCP.Core;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ProbablyStolen.MCP.Tools
{
    public static class ReadStateTools
    {
        public static void Register(string modId, EventLogBuffer events)
        {
            McpToolRegistry.RegisterTool(
                modId: modId,
                name: "ps_get_game_state",
                description: "Get current Probably Stolen game state: scene phase (Menu/Store/Raid/Combat), active_scene, timeScale, ActionQueue status, visible windows, world tags, and loaded mods summary.",
                inputSchemaJson: "{"
                    + "\"type\":\"object\","
                    + "\"properties\":{"
                    + "\"include_all_mods\":{\"type\":\"boolean\",\"description\":\"Include full list of disabled mods (default false to save tokens).\",\"default\":false},"
                    + "\"mod_ids\":{\"type\":\"array\",\"items\":{\"type\":\"string\"},\"description\":\"Optional list of mod IDs to inspect detailed load_order, enabled, loaded, load_error, source, workshop_id, version, and trust_state.\"}"
                    + "},"
                    + "\"additionalProperties\":false"
                    + "}",
                isWriteAction: false,
                handler: args => GetGameState(events, args));

            McpToolRegistry.RegisterTool(
                modId: modId,
                name: "ps_poll_events",
                description: "Poll buffered ModHook lifecycle events and Unity Console logs/warnings/errors since a monotonic sequence number.",
                inputSchemaJson: "{"
                    + "\"type\":\"object\","
                    + "\"properties\":{"
                    + "\"since_seq\":{\"type\":\"integer\",\"description\":\"Return events with seq > since_seq (default 0).\",\"default\":0},"
                    + "\"include_unity_logs\":{\"type\":\"boolean\",\"description\":\"Include Unity Console logs/warnings/errors (default true).\",\"default\":true},"
                    + "\"limit\":{\"type\":\"integer\",\"description\":\"Maximum number of events to return (1-200, default 50).\",\"default\":50}"
                    + "},"
                    + "\"additionalProperties\":false"
                    + "}",
                isWriteAction: false,
                handler: args => PollEvents(events, args));
        }

        private static JObject GetGameState(EventLogBuffer events, JObject args)
        {
            bool includeAllMods = args != null && (args.Value<bool?>("include_all_mods") ?? false);
            var modFilter = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (args != null && args["mod_ids"] is JArray filterArr)
            {
                for (int i = 0; i < filterArr.Count; i++)
                {
                    string s = filterArr[i]?.ToString();
                    if (!string.IsNullOrWhiteSpace(s)) modFilter.Add(s.Trim());
                }
            }

            string phase = "Unknown";
            string activeScene = string.Empty;
            bool inRaid = false;
            bool inCombat = false;
            bool isDebugMode = false;
            int raidCounter = 0;
            var activeWorldTags = new JArray();

            try { activeScene = ReadActiveSceneName(); } catch { }

            try
            {
                ReadGameMasterState(ref phase, ref inRaid, ref inCombat, ref isDebugMode, ref raidCounter, activeWorldTags);
            }
            catch
            {
                // Keep safe defaults if queried outside an active Unity runtime/scene.
            }

            // Fallback phase inference using PlayerStore.HasInstance and active Unity scene name
            if (phase == "Unknown")
            {
                bool hasStore = false;
                try { hasStore = ReadHasPlayerStore(); } catch { }

                if (hasStore)
                {
                    phase = "Store";
                }
                else if (!string.IsNullOrEmpty(activeScene))
                {
                    if (activeScene.IndexOf("menu", StringComparison.OrdinalIgnoreCase) >= 0
                        || activeScene.IndexOf("title", StringComparison.OrdinalIgnoreCase) >= 0)
                        phase = "Menu";
                    else if (activeScene.IndexOf("store", StringComparison.OrdinalIgnoreCase) >= 0
                        || activeScene.IndexOf("shop", StringComparison.OrdinalIgnoreCase) >= 0
                        || activeScene.IndexOf("game", StringComparison.OrdinalIgnoreCase) >= 0)
                        phase = "Store";
                }
            }

            float timeScale = 1.0f;
            try { timeScale = ReadTimeScale(); } catch { }

            JObject queueObj;
            try { queueObj = ReadActionQueueState(); }
            catch { queueObj = new JObject { ["has_next"] = false, ["locked"] = false, ["busy"] = false }; }

            JArray visibleWindows;
            try { visibleWindows = ReadVisibleWindows(); }
            catch { visibleWindows = new JArray(); }

            JObject modsSummary = new JObject { ["total"] = 0, ["enabled_count"] = 0, ["enabled_ids"] = new JArray() };
            JArray allMods = null;
            JArray matchedMods = modFilter.Count > 0 ? new JArray() : null;
            try { ReadLoadedMods(includeAllMods, modFilter, modsSummary, out allMods, matchedMods); } catch { }

            JObject gameVersion = ReadGameVersion();

            var resp = new JObject
            {
                ["ok"] = true,
                ["phase"] = phase,
                ["active_scene"] = activeScene,
                ["game_version"] = gameVersion,
                ["in_raid"] = inRaid,
                ["in_combat"] = inCombat,
                ["raid_counter"] = raidCounter,
                ["is_debug_mode"] = isDebugMode,
                ["time_scale"] = timeScale,
                ["action_queue"] = queueObj,
                ["visible_windows"] = visibleWindows,
                ["world_tags"] = activeWorldTags,
                ["loaded_mods_summary"] = modsSummary,
                ["server"] = new JObject
                {
                    ["mod_version"] = ModEntry.ModVersion,
                    ["allow_control"] = ModEntry.Config != null && ModEntry.Config.AllowControl,
                    ["allow_inspect_reflection"] = ModEntry.Config != null && ModEntry.Config.AllowInspectReflection,
                    ["latest_event_seq"] = events != null ? events.LatestSeq : 0
                }
            };

            if (matchedMods != null)
                resp["mod_details"] = matchedMods;
            if (includeAllMods && allMods != null)
                resp["loaded_mods"] = allMods;

            return resp;
        }

        private static JObject ReadGameVersion()
        {
            string internalVer = string.Empty;
            string buildType = string.Empty;
            string appVer = string.Empty;
            string unityVer = string.Empty;

            try { internalVer = ModReflect.GetStatic<string>(typeof(PlayerStore), "VERSION_NUMBER") ?? string.Empty; } catch { }
            try { buildType = ModReflect.GetStatic<string>(typeof(PlayerStore), "BUILD_TYPE") ?? string.Empty; } catch { }
            try { appVer = ReadAppVersion(); } catch { }
            try { unityVer = ReadUnityVersion(); } catch { }

            return new JObject
            {
                ["internal_version"] = internalVer,
                ["build_type"] = buildType,
                ["app_version"] = appVer,
                ["unity_version"] = unityVer
            };
        }

        private static string ReadAppVersion() => Application.version ?? string.Empty;
        private static string ReadUnityVersion() => Application.unityVersion ?? string.Empty;

        private static string ReadActiveSceneName()
        {
            Scene s = SceneManager.GetActiveScene();
            return s.IsValid() ? (s.name ?? string.Empty) : string.Empty;
        }

        private static bool ReadHasPlayerStore()
        {
            return PlayerStore.HasInstance;
        }

        private static float ReadTimeScale()
        {
            return Time.timeScale;
        }

        private static void ReadGameMasterState(
            ref string phase,
            ref bool inRaid,
            ref bool inCombat,
            ref bool isDebugMode,
            ref int raidCounter,
            JArray activeWorldTags)
        {
            GameMaster gm = GameMaster.current;
            if (gm == null) return;

            inRaid = gm.InRaid();
            inCombat = gm.InCombat();
            isDebugMode = gm.isDebugMode;
            raidCounter = gm.raidCounter;

            if (inCombat) phase = "Combat";
            else if (inRaid) phase = "Raid";
            else if (gm.shipScene != null || gm.shipManager != null) phase = "Store";
            else if (gm.menuScene != null || gm.menuManager != null) phase = "Menu";

            if (gm.worldTags != null && gm.worldTags.dict != null)
            {
                int tagLimit = 64;
                foreach (var kv in gm.worldTags.dict)
                {
                    if (gm.worldTags.IsTag(kv.Key))
                    {
                        activeWorldTags.Add(kv.Key);
                        if (activeWorldTags.Count >= tagLimit) break;
                    }
                }
            }
        }

        private static JObject ReadActionQueueState()
        {
            bool hasNext = false;
            bool locked = false;
            try
            {
                ActionQueue q = ActionQueue.current;
                if (q != null)
                {
                    hasNext = q.HasNext();
                    locked = ModReflect.Get<bool>(q, "locked");
                }
            }
            catch { }

            return new JObject
            {
                ["has_next"] = hasNext,
                ["locked"] = locked,
                ["busy"] = hasNext || locked
            };
        }

        private static JArray ReadVisibleWindows()
        {
            var arr = new JArray();
            try
            {
                WindowsHandler wh = WindowsHandler.current;
                if (wh == null) return arr;

                object windowsObj = ModReflect.Get(wh, "visibleWindows");
                if (windowsObj is IEnumerable enumerable)
                {
                    foreach (object w in enumerable)
                    {
                        if (w == null) continue;
                        if (w is Component comp)
                        {
                            arr.Add(new JObject
                            {
                                ["name"] = comp.gameObject != null ? comp.gameObject.name : comp.name,
                                ["type"] = comp.GetType().Name,
                                ["active"] = comp.gameObject != null && comp.gameObject.activeInHierarchy
                            });
                        }
                        else
                        {
                            string title = string.Empty;
                            try { title = ModReflect.Get(w, "titleString")?.ToString() ?? string.Empty; } catch { }
                            string childHint = string.Empty;
                            try
                            {
                                object ce = ModReflect.Get(w, "childElement");
                                if (ce != null) childHint = ce.GetType().Name;
                            }
                            catch { }

                            string displayName = !string.IsNullOrEmpty(title)
                                ? title
                                : (!string.IsNullOrEmpty(childHint) ? (w.GetType().Name + ":" + childHint) : w.ToString());

                            arr.Add(new JObject
                            {
                                ["name"] = displayName,
                                ["title"] = title,
                                ["type"] = w.GetType().Name
                            });
                        }
                    }
                }
            }
            catch { }

            return arr;
        }

        private static void ReadLoadedMods(
            bool includeAll,
            HashSet<string> modFilter,
            JObject summary,
            out JArray allMods,
            JArray matchedMods)
        {
            allMods = includeAll ? new JArray() : null;
            var mods = ModLoader.Mods;
            if (mods == null) return;

            var enabledIds = new JArray();
            int enabledCount = 0;

            for (int i = 0; i < mods.Count; i++)
            {
                LoadedMod mod = mods[i];
                if (mod == null || mod.Manifest == null) continue;

                string id = mod.Manifest.ID ?? string.Empty;
                if (mod.IsEnabled)
                {
                    enabledCount++;
                    enabledIds.Add(id);
                }

                bool isMatched = modFilter != null && modFilter.Count > 0 && modFilter.Contains(id);
                if (includeAll || isMatched)
                {
                    bool loaded = mod.IsEnabled && mod.Instance != null && string.IsNullOrEmpty(mod.LoadError);
                    var detail = new JObject
                    {
                        ["load_order"] = i,
                        ["id"] = id,
                        ["name"] = mod.Manifest.Name ?? string.Empty,
                        ["version"] = mod.Manifest.ModVersion ?? string.Empty,
                        ["enabled"] = mod.IsEnabled,
                        ["loaded"] = loaded,
                        ["has_instance"] = mod.Instance != null,
                        ["load_error"] = mod.LoadError ?? string.Empty,
                        ["source"] = mod.Source.ToString(),
                        ["workshop_id"] = mod.WorkshopId > 0 ? mod.WorkshopId.ToString() : string.Empty,
                        ["trust_state"] = mod.TrustState.ToString()
                    };

                    if (isMatched && matchedMods != null)
                        matchedMods.Add(detail);
                    if (includeAll && allMods != null)
                        allMods.Add(isMatched ? (JObject)detail.DeepClone() : detail);
                }
            }

            summary["total"] = mods.Count;
            summary["enabled_count"] = enabledCount;
            summary["enabled_ids"] = enabledIds;
        }

        private static JObject PollEvents(EventLogBuffer events, JObject args)
        {
            long sinceSeq = args != null ? (args.Value<long?>("since_seq") ?? 0L) : 0L;
            bool includeUnityLogs = args == null || (args.Value<bool?>("include_unity_logs") ?? true);
            int limit = args != null ? (args.Value<int?>("limit") ?? 50) : 50;

            var list = events != null
                ? events.Poll(sinceSeq, includeUnityLogs, limit)
                : new List<BufferedEvent>();

            var arr = new JArray();
            for (int i = 0; i < list.Count; i++)
            {
                arr.Add(list[i].ToJson());
            }

            return new JObject
            {
                ["ok"] = true,
                ["since_seq"] = sinceSeq,
                ["latest_seq"] = events != null ? events.LatestSeq : 0L,
                ["count"] = arr.Count,
                ["events"] = arr
            };
        }
    }
}
