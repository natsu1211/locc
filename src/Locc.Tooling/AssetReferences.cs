using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Locc.Tooling
{
    internal static class AssetReferences
    {
        // Keep the engine's temporary export path out of the build fingerprint.
        internal const string Name = "references.json";

        internal static void Check(JsonElement document, IReadOnlyDictionary<string, Definition> messages,
            List<Diagnostic> diagnostics)
        {
            document.Fields("schemaVersion", "references");
            Schema.Version(document);
            foreach (var reference in document.Field("references", JsonValueKind.Array).EnumerateArray())
            {
                reference.Fields("id", "key", "asset");
                var id = Schema.Id(reference.Text("id"));
                var key = reference.Text("key");
                var asset = reference.Text("asset");
                Schema.Require(!string.IsNullOrWhiteSpace(key), "A key hint is required.");
                var path = asset.StartsWith("res://", StringComparison.Ordinal) ? asset[6..] : asset;
                Schema.Require(!string.IsNullOrWhiteSpace(path) && path.IndexOfAny([':', '\\']) < 0
                    && path.Split('/').All(part => part is not ("" or "." or "..")), "Expected a project-relative asset name.");
                if (!messages.TryGetValue(id, out var message))
                {
                    diagnostics.Add(new Diagnostic("E-REF-MISSING", "The asset refers to an unknown UUID.", asset, id, key));
                }
                else if (message.Key != key)
                {
                    diagnostics.Add(new Diagnostic("W-KEY-HINT", $"Update '{key}' to '{message.Key}'.", asset, id,
                        message.Key, warning: true));
                }
            }
        }
    }
}
