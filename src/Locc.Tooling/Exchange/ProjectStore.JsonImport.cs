using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Locc.Tooling
{
    public sealed partial class ProjectStore
    {
        /// <summary>Fills missing definitions or translations from one JSON shard without replacing existing work.</summary>
        public JsonImportReport ImportJson(byte[] input, string by = "local", bool dryRun = false, string? expectedVersion = null)
        {
            if (input.Length > ProjectJson.MaxFileBytes)
            {
                throw new ProjectError("E-LIMIT", "JSON input exceeds 4 MiB.");
            }
            var project = new AuthoringProject(_root, allowEmpty: true);
            var version = project.Snapshot.PreviewVersion(dryRun, expectedVersion);
            string ns;
            string? locale = null;
            int count;
            try
            {
                using var document = ProjectFiles.ReadDocument(input);
                var root = document.RootElement;
                Schema.Require(root.ValueKind == JsonValueKind.Object, "Expected a locc JSON object.");
                Schema.Version(root);
                var sources = root.TryGetProperty("messages", out _);
                Schema.Require(sources != root.TryGetProperty("entries", out _),
                    "Expected a source file with messages or a translation file with entries.");
                ns = ProjectReader.Namespace(root);
                if (sources)
                {
                    count = ImportSources(project, root, ns);
                }
                else
                {
                    locale = project.Reader.Config.Locale(root.Text("locale"));
                    count = ImportTranslations(project, root, ns, locale, Human(by));
                }
            }
            catch (JsonException error)
            {
                throw new ProjectError(new Diagnostic("E-SCHEMA", "Invalid JSON or duplicate property.",
                    line: (int)(error.LineNumber ?? 0) + 1, column: (int)(error.BytePositionInLine ?? 0) + 1));
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException)
            {
                // JSON strings, including escaped surrogate pairs, are decoded lazily.
                throw new ProjectError("E-SCHEMA", "Invalid Unicode or field value in the JSON file.");
            }
            var result = project.Finish(dryRun, locale == null ? CheckSources : null);
            return new JsonImportReport(ns, locale, count, result, version);

            void CheckSources(ProjectReader reader)
            {
                ValidateNames(reader.Messages.Values);
                foreach (var change in project.Changes)
                {
                    ValidatePattern(reader, reader.Messages[change.Id]);
                }
            }
        }

        private static int ImportSources(AuthoringProject project, JsonElement root, string ns)
        {
            root.Fields("schemaVersion", "namespace", "messages", "sourceLocale", "defaults", "sequence", "generated");
            if (root.Flag("generated"))
            {
                throw new ProjectError("E-PROTECTED", "Update generated messages with locc message sync.");
            }
            var messages = root.Field("messages", JsonValueKind.Object);
            Schema.Require(messages.GetPropertyCount() != 0, "Expected at least one source message.");
            var destination = SourcePath(project, ns);
            var byKey = project.Reader.Messages.Values.ToDictionary(message => message.Key, StringComparer.Ordinal);
            var checkedFiles = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in messages.EnumerateObject())
            {
                Schema.Require(item.Value.ValueKind == JsonValueKind.Object, "Expected a message definition.");
                var key = ns + "." + item.Name;
                var path = byKey.GetValueOrDefault(key)?.File ?? destination;
                var shard = project.Shard(path, ns, null);
                if (checkedFiles.Add(path))
                {
                    ImportHeader(project, root, path, shard);
                }
                var target = shard["messages"]!.AsObject();
                var record = JsonObject.Create(item.Value)!;
                var existing = target[item.Name];
                if (!record.ContainsKey("id"))
                {
                    record["id"] = existing?["id"]?.DeepClone() ?? Guid.NewGuid().ToString("D");
                }
                if (existing != null)
                {
                    if (!JsonNode.DeepEquals(existing, record))
                    {
                        throw new ProjectError("E-CONFLICT", $"Definition already exists with different content: {key}.", path);
                    }
                    continue;
                }
                Schema.Require(record["id"]?.GetValueKind() == JsonValueKind.String, "Expected a message UUID.");
                var id = Schema.Id(record["id"]!.GetValue<string>());
                target.Add(item.Name, record);
                project.Changes.Add(new StoreChange(id, key));
            }
            if (project.Changes.Count > 0)
            {
                project.Write(destination, project.Document(destination));
            }
            return messages.GetPropertyCount();
        }

        private static void ImportHeader(AuthoringProject project, JsonElement root, string path, JsonObject shard)
        {
            RequireEditable(shard);
            foreach (var field in new[] { "sourceLocale", "defaults", "sequence" })
            {
                if (root.TryGetProperty(field, out var value))
                {
                    var setting = JsonNode.Parse(value.GetRawText());
                    if (project.Snapshot.Files.ContainsKey(path) && !JsonNode.DeepEquals(setting, shard[field]))
                    {
                        throw new ProjectError("E-CONFLICT", $"The source file has different {field} settings.", path);
                    }
                    shard[field] = setting;
                }
            }
        }

        private static int ImportTranslations(AuthoringProject project, JsonElement root, string ns, string locale, string author)
        {
            root.Fields("schemaVersion", "namespace", "locale", "entries");
            var entries = root.Field("entries", JsonValueKind.Object);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var touched = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var item in entries.EnumerateObject())
            {
                var id = Schema.Id(item.Name);
                if (!seen.Add(id))
                {
                    throw new ProjectError("E-ID-DUP", $"Duplicate translation UUID: {id}.");
                }
                if (!project.Reader.Messages.TryGetValue(id, out var message))
                {
                    throw new ProjectError("E-REF-MISSING", $"Import the source before translating {id}.");
                }
                if (message.Locale == locale)
                {
                    throw new ProjectError("E-SOURCE-LOCALE", $"The target language is the source of {message.Key}.");
                }
                var input = item.Value;
                input.Fields("key", "current", "candidate", "comment");
                if (message.Key != input.Text("key") || ns != SplitKey(message.Key).Namespace)
                {
                    throw new ProjectError("E-CONFLICT", $"The key or namespace does not match {message.Key}.");
                }
                var comment = input.Text("comment", "");
                Schema.Require(comment.Length > 0 || input.TryGetProperty("current", out _) || input.TryGetProperty("candidate", out _),
                    $"Expected text or a comment for {message.Key}.");
                var entry = project.Entry(message, locale, true, out var path)!;
                var changed = false;
                foreach (var slot in new[] { "current", "candidate" })
                {
                    if (input.TryGetProperty(slot, out var value))
                    {
                        changed |= ImportSlot(project, message, locale, author, entry, slot, value);
                    }
                }
                if (comment.Length > 0 && comment != entry["comment"]?.GetValue<string>())
                {
                    if (!string.IsNullOrEmpty(entry["comment"]?.GetValue<string>()))
                    {
                        throw new ProjectError("E-CONFLICT", $"A different comment exists for {message.Key}.", path);
                    }
                    entry["comment"] = comment;
                    changed = true;
                }
                if (changed)
                {
                    touched.Add(path);
                    project.Changes.Add(new StoreChange(id, message.Key, locale));
                }
            }
            foreach (var path in touched)
            {
                project.Write(path, project.Document(path));
            }
            return seen.Count;
        }

        private static bool ImportSlot(AuthoringProject project, Definition message, string locale, string author,
            JsonObject entry, string slot, JsonElement input)
        {
            input.Fields("text", "source", "rev", "ctx", "state", "origin", "by", "seal", "issues", "waive");
            if (input.Text("source", message.Text) != message.Text || input.Text("rev", message.Revision) != message.Revision ||
                input.Text("ctx", message.Context) != message.Context)
            {
                throw new ProjectError("E-CONFLICT", $"Source or context changed for {message.Key}.");
            }
            var text = input.Text("text");
            var previous = Existing(project, message, locale, slot);
            if (previous != null)
            {
                if (previous.Invalid != null || previous.Text != text)
                {
                    throw new ProjectError("E-CONFLICT", $"A different {slot} translation exists for {message.Key}.");
                }
                return false;
            }
            // Only the text crosses the import boundary. Reviews and approval proofs belong to the saved project.
            entry[slot] = HumanDraft(project, message, locale, entry, slot, text, author).Document;
            return true;
        }
    }
}
