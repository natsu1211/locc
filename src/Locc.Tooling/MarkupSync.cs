using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace Locc.Tooling
{
    internal static class MarkupSync
    {
        internal static string[] Check(JsonObject body, IReadOnlyDictionary<string, TagRule> rules, string[]? expected)
        {
            foreach (var pattern in Patterns(body))
            {
                var required = new List<string>();
                var semantic = new HashSet<string>(StringComparer.Ordinal);
                foreach (var part in pattern)
                {
                    if (part is not JsonObject tag || tag["markup"] == null || tag["kind"]!.GetValue<string>() == "close")
                    {
                        continue;
                    }
                    var name = tag["markup"]!.GetValue<string>();
                    var value = tag["options"]?["name"] ?? tag["options"]?["value"];
                    var identity = name + "=" + value?.GetValue<string>();
                    switch (rules[name].Sync)
                    {
                        case "required":
                            required.Add(identity);
                            break;
                        case "semantic":
                            semantic.Add(identity);
                            break;
                    }
                }
                var actual = required.Concat(semantic).Order(StringComparer.Ordinal).ToArray();
                expected ??= actual;
                if (!actual.SequenceEqual(expected))
                {
                    throw new CompileError("E-MARKUP", 0, "Required or semantic markup differs across patterns.");
                }
            }
            return expected ?? Array.Empty<string>();
        }

        internal static IEnumerable<JsonArray> Patterns(JsonObject body)
        {
            if (body["variants"] is JsonArray variants)
            {
                foreach (var variant in variants)
                {
                    yield return variant!["parts"]!.AsArray();
                }
            }
            else
            {
                yield return body["parts"]?.AsArray() ?? new JsonArray();
            }
        }
    }
}
