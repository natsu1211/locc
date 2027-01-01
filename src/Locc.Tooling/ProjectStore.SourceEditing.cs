using System;
using System.Text.Json.Nodes;

namespace Locc.Tooling
{
    public sealed partial class ProjectStore
    {
        /// <summary>Reads the full source record and its effective settings for a later conditional edit.</summary>
        public JsonObject GetSource(string keyOrId)
        {
            var project = new AuthoringProject(_root, sourcesOnly: true, allowEmpty: true);
            Definition definition;
            if (Guid.TryParseExact(keyOrId, "D", out var id))
            {
                if (!project.Reader.Messages.TryGetValue(id.ToString("D"), out definition!))
                {
                    throw new ProjectError("E-REF-MISSING", "Unknown message UUID.");
                }
            }
            else
            {
                definition = project.Definition(keyOrId);
            }

            var source = SourceSnapshot(project, definition.File, definition.Key);
            project.Snapshot.Verify(sourcesOnly: true);
            return source;
        }

        /// <summary>Updates the requested source fields if the complete snapshot still matches.</summary>
        public StoreResult UpdateSource(string key, JsonObject expected, JsonObject changes, bool dryRun = false)
        {
            Schema.Require(changes.Count > 0, "Expected at least one source change.");
            var newKey = changes.TryGetPropertyValue("key", out var target) ? target?.GetValue<string>() : key;
            if (newKey == null)
            {
                throw new ProjectError("E-SCHEMA", "Expected a message key.");
            }
            return WithEditRetry(() => SaveSource(key, newKey, dryRun, Apply));

            void Apply(AuthoringProject project, string path, JsonObject message)
            {
                var source = SourceSnapshot(project, path, key);
                if (!JsonNode.DeepEquals(expected, source))
                {
                    throw new ProjectError(new Diagnostic("E-CONFLICT", "The definition changed. Reload it before saving.",
                        path, message["id"]!.ToString(), key, source["sourceLocale"]!.ToString()));
                }
                ApplyChanges(message, changes);
            }
        }

        private static void ApplyChanges(JsonObject message, JsonObject changes)
        {
            foreach (var (field, value) in changes)
            {
                if (field == "key")
                {
                    continue;
                }
                Schema.Require(field is "text" or "desc" or "args" or "semanticVersion", $"Unknown source field '{field}'.");
                if (field == "semanticVersion")
                {
                    var version = message["semanticVersion"]?.GetValue<int>() ?? 0;
                    Schema.Require(value is JsonValue number && number.TryGetValue<int>(out var next) && next >= version,
                        "Expected a non-decreasing semantic version.");
                }
                if (field == "args" && value is JsonObject { Count: 0 } ||
                    field == "desc" && value is JsonValue text && text.TryGetValue<string>(out var description) && description == "")
                {
                    message.Remove(field);
                }
                else
                {
                    message[field] = value?.DeepClone();
                }
            }
        }

        private static JsonObject SourceSnapshot(AuthoringProject project, string path, string key)
        {
            var file = project.Document(path);
            var message = file["messages"]![SplitKey(key).Name]!;
            var locale = message["sourceLocale"] ?? file["sourceLocale"] ?? project.Document("loc.json")["sourceLocale"];
            var tier = message["tier"] ?? file["defaults"]?["tier"];
            return new JsonObject
            {
                ["key"] = key,
                ["file"] = path,
                ["sourceLocale"] = locale!.GetValue<string>(),
                ["tier"] = tier?.GetValue<string>() ?? "ui",
                ["generated"] = file["generated"]?.GetValue<bool>() ?? false,
                ["message"] = message.DeepClone()
            };
        }
    }
}
