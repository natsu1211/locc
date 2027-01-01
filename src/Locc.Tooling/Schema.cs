using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Locc.Tooling
{
    internal static class Schema
    {
        internal static void Fields(this JsonElement element, params string[] allowed)
        {
            Require(element.ValueKind == JsonValueKind.Object, "Expected an object.");
            foreach (var field in element.EnumerateObject())
            {
                if (!allowed.Contains(field.Name, StringComparer.Ordinal))
                {
                    throw new ProjectError("E-SCHEMA", $"Unknown field '{field.Name}'.");
                }
            }
        }

        internal static JsonElement Field(this JsonElement parent, string name, JsonValueKind kind)
        {
            if (!parent.TryGetProperty(name, out var value) || value.ValueKind != kind)
            {
                throw new ProjectError("E-SCHEMA", $"Expected '{name}' of type {kind}.");
            }
            return value;
        }

        internal static string Text(this JsonElement parent, string name, string? fallback = null)
        {
            if (fallback != null && !parent.TryGetProperty(name, out _))
            {
                return fallback;
            }
            var value = parent.Field(name, JsonValueKind.String);
            try
            {
                return value.GetString()!;
            }
            catch (InvalidOperationException)
            {
                // System.Text.Json defers decoding escaped surrogate pairs until the value is read.
                throw new ProjectError("E-SCHEMA", $"Invalid Unicode in '{name}'.");
            }
        }

        internal static bool Flag(this JsonElement parent, string name, bool fallback = false)
        {
            if (!parent.TryGetProperty(name, out var value))
            {
                return fallback;
            }
            Require(value.ValueKind is JsonValueKind.False or JsonValueKind.True, $"Expected a boolean for '{name}'.");
            return value.GetBoolean();
        }

        internal static JsonElement? Optional(this JsonElement parent, string name)
        {
            return parent.TryGetProperty(name, out var value) ? value : null;
        }

        internal static string[] Strings(this JsonElement value, int limit = 256)
        {
            Require(value.ValueKind == JsonValueKind.Array && value.GetArrayLength() <= limit, "Invalid array.");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var result = new List<string>();
            foreach (var item in value.EnumerateArray())
            {
                Require(item.ValueKind == JsonValueKind.String, "Expected string array.");
                var text = item.GetString()!;
                Require(text.Length != 0 && seen.Add(text), "Empty or duplicate value.");
                result.Add(text);
            }
            return result.ToArray();
        }

        internal static string Id(string id)
        {
            if (id.Length != 36 || !Guid.TryParseExact(id, "D", out var value) || value == Guid.Empty)
            {
                throw new ProjectError("E-SCHEMA", "Invalid message UUID.");
            }
            return value.ToString("D");
        }

        internal static void Require(bool valid, string detail)
        {
            if (!valid)
            {
                throw new ProjectError("E-SCHEMA", detail);
            }
        }

        internal static void Version(JsonElement root)
        {
            Require(root.Field("schemaVersion", JsonValueKind.Number).TryGetInt32(out var version) && version == 1,
                "Unsupported schema version.");
        }
    }
}
