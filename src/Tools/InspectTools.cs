using System;
using System.Collections;
using Newtonsoft.Json.Linq;
using ProbablyStolen.MCP.Core;

namespace ProbablyStolen.MCP.Tools
{
    /// <summary>
    /// Read-only object/singleton inspector backed strictly by official ModReflect
    /// (zero System.Reflection calls, 100% ModScanner compliant) and gated by AllowInspectReflection.
    /// </summary>
    public static class InspectTools
    {
        private static readonly string[] SingletonMemberNames = { "current", "Instance", "currentInstance", "instance" };

        public static void Register(string modId, RuntimeRefStore refs, Func<bool> isInspectAllowed)
        {
            McpToolRegistry.RegisterTool(
                modId: modId,
                name: "ps_inspect_object",
                description: "Read-only inspection of a game singleton type name (e.g. 'PlayerStore', 'GameMaster') or RuntimeRefStore ref_id using official ModReflect. Requires AllowInspectReflection=true in ModConfig.",
                inputSchemaJson: "{"
                    + "\"type\":\"object\","
                    + "\"properties\":{"
                    + "\"target_type_or_ref\":{\"type\":\"string\",\"description\":\"Game type name (e.g. 'PlayerStore', 'GameMaster') or a ref_id returned by query/inventory tools.\"},"
                    + "\"member_filter\":{\"type\":\"string\",\"description\":\"Comma-separated field/property names to read (e.g. 'playerCash,storeName,isPowerOn').\"}"
                    + "},"
                    + "\"required\":[\"target_type_or_ref\"],"
                    + "\"additionalProperties\":false"
                    + "}",
                isWriteAction: false,
                handler: args => InspectObject(refs, isInspectAllowed, args));
        }

        private static JObject InspectObject(RuntimeRefStore refs, Func<bool> isInspectAllowed, JObject args)
        {
            if (isInspectAllowed == null || !isInspectAllowed())
            {
                return new JObject
                {
                    ["ok"] = false,
                    ["error_code"] = "INSPECT_REFLECTION_DISABLED",
                    ["message"] = "ModReflect object inspection is disabled. Enable 'Allow ModReflect Object Inspection' in ModConfig for ps_mcp_bridge."
                };
            }

            string target = args != null ? (args.Value<string>("target_type_or_ref") ?? string.Empty).Trim() : string.Empty;
            string memberFilter = args != null ? (args.Value<string>("member_filter") ?? string.Empty).Trim() : string.Empty;

            if (string.IsNullOrEmpty(target))
            {
                return new JObject
                {
                    ["ok"] = false,
                    ["error_code"] = "INVALID_PARAMS",
                    ["message"] = "target_type_or_ref is required."
                };
            }

            object instance = null;
            Type targetType = null;
            string resolvedVia = string.Empty;

            if (refs != null && refs.TryResolve(target, out object refObj))
            {
                instance = refObj;
                targetType = refObj.GetType();
                resolvedVia = "ref_id";
            }
            else
            {
                targetType = ModReflect.FindType(target);
                if (targetType == null)
                {
                    return new JObject
                    {
                        ["ok"] = false,
                        ["error_code"] = "TARGET_NOT_FOUND",
                        ["message"] = "Could not resolve ref_id or game type: " + target
                    };
                }

                resolvedVia = "static_type";
                for (int i = 0; i < SingletonMemberNames.Length; i++)
                {
                    try
                    {
                        object candidate = ModReflect.GetStatic(targetType, SingletonMemberNames[i]);
                        if (candidate != null)
                        {
                            instance = candidate;
                            resolvedVia = "singleton:" + SingletonMemberNames[i];
                            break;
                        }
                    }
                    catch
                    {
                        // Member not present on this type; continue probing.
                    }
                }
            }

            var membersOut = new JObject();
            var missingMembers = new JArray();

            if (!string.IsNullOrEmpty(memberFilter))
            {
                string[] requested = memberFilter.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                int maxMembers = requested.Length > 32 ? 32 : requested.Length;

                for (int i = 0; i < maxMembers; i++)
                {
                    string memberName = requested[i].Trim();
                    if (string.IsNullOrEmpty(memberName)) continue;

                    bool found = false;
                    object value = null;

                    if (instance != null)
                    {
                        try
                        {
                            if (ModReflect.Has(instance, memberName))
                            {
                                value = ModReflect.Get(instance, memberName);
                                found = true;
                            }
                        }
                        catch { }
                    }

                    if (!found && targetType != null)
                    {
                        try
                        {
                            value = ModReflect.GetStatic(targetType, memberName);
                            found = true;
                        }
                        catch { }
                    }

                    if (found)
                    {
                        membersOut[memberName] = SummarizeValue(refs, value, depth: 0);
                    }
                    else
                    {
                        missingMembers.Add(memberName);
                    }
                }
            }

            var result = new JObject
            {
                ["ok"] = true,
                ["target"] = target,
                ["resolved_via"] = resolvedVia,
                ["type_name"] = targetType != null ? targetType.FullName : string.Empty,
                ["has_instance"] = instance != null,
                ["members"] = membersOut
            };

            if (instance != null && refs != null)
            {
                result["ref_id"] = refs.Register(instance, "obj");
            }

            if (missingMembers.Count > 0)
            {
                result["missing_members"] = missingMembers;
            }

            if (string.IsNullOrEmpty(memberFilter))
            {
                result["hint"] = "Pass comma-separated field/property names in member_filter to read values safely via ModReflect.";
            }

            return result;
        }

        private static JToken SummarizeValue(RuntimeRefStore refs, object value, int depth)
        {
            if (value == null) return JValue.CreateNull();

            if (value is string s) return new JValue(s.Length > 256 ? s.Substring(0, 256) + "..." : s);
            if (value is bool b) return new JValue(b);
            if (value is int i) return new JValue(i);
            if (value is long l) return new JValue(l);
            if (value is float f) return new JValue(f);
            if (value is double d) return new JValue(d);
            if (value is decimal dec) return new JValue(dec);
            if (value is Enum e) return new JValue(e.ToString());
            if (value is DateTime dt) return new JValue(dt.ToString("o"));

            if (depth < 1 && value is IEnumerable enumerable)
            {
                var arr = new JArray();
                int count = 0;
                foreach (object item in enumerable)
                {
                    if (count >= 16)
                    {
                        arr.Add("...(truncated)");
                        break;
                    }
                    arr.Add(SummarizeValue(refs, item, depth + 1));
                    count++;
                }
                return arr;
            }

            var obj = new JObject
            {
                ["type"] = value.GetType().Name,
                ["summary"] = value.ToString()
            };
            if (refs != null)
            {
                obj["ref_id"] = refs.Register(value, "obj");
            }
            return obj;
        }
    }
}
