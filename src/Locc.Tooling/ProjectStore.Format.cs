using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Locc.Tooling
{
    public sealed partial class ProjectStore
    {
        /// <summary>Refreshes key hints and restores shards without recalculating any proof.</summary>
        public StoreResult Format(bool dryRun = false)
        {
            var project = new AuthoringProject(_root, sourcesOnly: true);
            foreach (var path in project.Snapshot.Files.Keys)
            {
                if (path.StartsWith("translations/", StringComparison.Ordinal))
                {
                    continue;
                }
                var file = project.Document(path);
                if (path.StartsWith("messages/", StringComparison.Ordinal))
                {
                    if (file["generated"]?.GetValue<bool>() == true)
                    {
                        continue;
                    }
                    RefreshHints(project, file);
                }
                project.Write(path, file);
            }
            ArrangeTranslations(project);
            return project.Finish(dryRun);
        }

        private static void RefreshHints(AuthoringProject project, JsonObject file)
        {
            foreach (var (_, message) in file["messages"]!.AsObject())
            {
                if (message!["references"] is not JsonArray references)
                {
                    continue;
                }
                foreach (var reference in references)
                {
                    var id = Schema.Id(reference!["id"]!.GetValue<string>());
                    reference["key"] = project.Reader.Messages[id].Key;
                }
            }
        }

        private static void ArrangeTranslations(AuthoringProject project)
        {
            var targets = new SortedDictionary<string, JsonObject>(StringComparer.Ordinal);
            foreach (var path in project.Translations)
            {
                var original = project.Document(path);
                var root = JsonSerializer.SerializeToElement(original);
                root.Fields("schemaVersion", "locale", "namespace", "entries");
                Schema.Version(root);
                var locale = project.Reader.Config.Locale(root.Text("locale"));
                Schema.Require(root.Text("namespace").Split('.').All(Profile.IsToken), "Invalid translation namespace.");
                root.Field("entries", JsonValueKind.Object);
                foreach (var (rawId, node) in original["entries"]!.AsObject())
                {
                    var id = Schema.Id(rawId);
                    if (!project.Reader.Messages.TryGetValue(id, out var message))
                    {
                        throw new ProjectError("E-REF-MISSING", "Unknown translation UUID.", path);
                    }
                    if (node is not JsonObject entry)
                    {
                        throw new ProjectError("E-SCHEMA", "Invalid translation entry.", path);
                    }
                    var ns = SplitKey(message.Key).Namespace;
                    var destination = $"translations/{locale}/{ns}.json";
                    if (!targets.TryGetValue(destination, out var target))
                    {
                        target = new JsonObject
                        {
                            ["schemaVersion"] = 1,
                            ["locale"] = locale,
                            ["namespace"] = ns,
                            ["entries"] = new JsonObject()
                        };
                        targets.Add(destination, target);
                    }
                    var entries = target["entries"]!.AsObject();
                    var corrected = entry.DeepClone().AsObject();
                    corrected["key"] = message.Key;
                    if (entries[id] is JsonNode duplicate && !JsonNode.DeepEquals(duplicate, corrected))
                    {
                        throw new ProjectError("E-CONFLICT", "Different authoritative translations share an ID.", path);
                    }
                    entries[id] = corrected;
                }
            }

            // Keep entries that still have to move elsewhere until every destination contains a copy.
            foreach (var (path, target) in targets)
            {
                var locale = target["locale"]!.GetValue<string>();
                var ns = target["namespace"]!.GetValue<string>();
                var copy = project.Shard(path, ns, locale).DeepClone().AsObject();
                var entries = copy["entries"]!.AsObject();
                var sorted = new JsonObject();
                foreach (var (id, value) in target["entries"]!.AsObject().OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    sorted.Add(id, value!.DeepClone());
                    if (entries[id] == null && !entries.ContainsKey(AuthoringProject.EntryName(entries, id)))
                    {
                        entries.Add(id, value.DeepClone());
                    }
                }
                target["entries"] = sorted;
                if (entries.Count > sorted.Count)
                {
                    project.Write(path, copy);
                }
                else
                {
                    project.Write(path, target);
                }
            }
            foreach (var path in project.Translations)
            {
                project.Write(path, targets.GetValueOrDefault(path));
            }
        }
    }
}
