using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Locc.Tooling
{
    internal sealed class Definition
    {
        internal Definition(string id, string key, string file, string locale, JsonElement message, string defaultTier,
            IReadOnlyDictionary<string, string[]> characters)
        {
            message.Fields("id", "text", "sourceLocale", "semanticVersion", "desc", "speaker", "listener", "args",
                "tier", "characters", "screen", "screenshots", "limits", "references");
            Id = id;
            Key = key;
            File = file;
            Locale = locale;
            Text = message.Text("text");
            Description = message.Text("desc", "");
            Screen = message.Text("screen", "");
            message.Optional("screenshots")?.Strings();
            if (message.TryGetProperty("limits", out var limits))
            {
                limits.Fields("maxChars", "maxLines");
                MaxChars = ReadLimit(limits, "maxChars");
                MaxLines = ReadLimit(limits, "maxLines");
            }
            if (message.TryGetProperty("references", out var references))
            {
                Schema.Require(references.ValueKind == JsonValueKind.Array, "Expected a references array.");
                foreach (var reference in references.EnumerateArray())
                {
                    reference.Fields("id", "key");
                    Schema.Require(!string.IsNullOrWhiteSpace(reference.Text("key")), "Expected a reference key hint.");
                    References.Add(Schema.Id(reference.Text("id")));
                }
            }
            var version = 0;
            if (message.TryGetProperty("semanticVersion", out var semantic))
            {
                Schema.Require(semantic.ValueKind == JsonValueKind.Number && semantic.TryGetInt32(out version) && version >= 0,
                    "Expected a non-negative semanticVersion.");
            }
            SemanticVersion = version;
            Tier = message.Text("tier", defaultTier);
            Schema.Require(Profile.IsToken(Tier), "Invalid tier name.");
            Arguments = ReadArguments(message);
            Revision = Fingerprints.Revision(Text, locale, version);
            Context = Fingerprints.Context(message, Arguments, characters);
        }

        internal string Id { get; }

        internal string Key { get; }

        internal string File { get; }

        internal string Locale { get; }

        internal string Text { get; }

        internal string Description { get; }

        internal string Screen { get; }

        internal int? MaxChars { get; }

        internal int? MaxLines { get; }

        internal List<string> References { get; } = new List<string>();

        internal int SemanticVersion { get; }

        internal string Tier { get; }

        internal string Revision { get; }

        internal string Context { get; }

        internal Argument[] Arguments { get; }

        private static int? ReadLimit(JsonElement limits, string name)
        {
            if (!limits.TryGetProperty(name, out var value))
            {
                return null;
            }
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var max) || max <= 0)
            {
                throw new ProjectError("E-SCHEMA", $"Expected a positive integer for '{name}'.");
            }
            return max;
        }

        private static Argument[] ReadArguments(JsonElement message)
        {
            if (!message.TryGetProperty("args", out _))
            {
                return Array.Empty<Argument>();
            }
            var args = message.Field("args", JsonValueKind.Object);
            var result = new List<Argument>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var arg in args.EnumerateObject())
            {
                Schema.Require(result.Count < Profile.MaxArguments && CatalogRules.ValidName(arg.Name) && names.Add(arg.Name.Normalize()),
                    "Invalid or duplicate argument name.");
                arg.Value.Fields("type", "usage", "values", "desc", "examples");
                var type = arg.Value.Text("type");
                var usage = arg.Value.Text("usage", "required");
                var values = arg.Value.TryGetProperty("values", out var items) ? items.Strings() : null;
                Schema.Require(type is "int" or "string" or "enum" or "message", "Unsupported argument type.");
                Schema.Require(usage is "required" or "optional" or "selector", "Unknown argument usage.");
                Schema.Require(type == "enum" ? values is { Length: > 0 } && !values.Any(string.IsNullOrWhiteSpace) : values == null,
                    "Enum arguments require a nonempty list of nonblank values.");
                result.Add(new Argument(arg.Name, type, usage, values)
                {
                    Desc = arg.Value.Optional("desc")?.GetString(),
                    Examples = arg.Value.Optional("examples")?.Clone()
                });
            }
            return result.OrderBy(a => a.Name.Normalize(), StringComparer.Ordinal).ToArray();
        }

        internal JsonObject Encode(JsonObject body, string target, string actual)
        {
            var encoded = new JsonObject { ["key"] = Key };
            if (target != actual)
            {
                encoded["textLocale"] = actual;
            }
            if (Arguments.Length > 0)
            {
                var slots = new JsonArray();
                foreach (var argument in Arguments)
                {
                    var slot = new JsonObject { ["name"] = argument.Name.Normalize(), ["type"] = argument.Type };
                    if (argument.Values != null)
                    {
                        var values = new JsonArray();
                        foreach (var symbol in argument.Values.Order(StringComparer.Ordinal))
                        {
                            values.Add(symbol);
                        }
                        slot["values"] = values;
                    }
                    slots.Add(slot);
                }
                encoded["args"] = slots;
            }
            foreach (var property in body)
            {
                encoded[property.Key] = property.Value!.DeepClone();
            }
            return encoded;
        }
    }
}
