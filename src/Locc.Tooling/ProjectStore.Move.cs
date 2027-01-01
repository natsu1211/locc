using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Locc.Tooling
{
    public sealed partial class ProjectStore
    {
        /// <summary>Moves an identity. A matching destination left by an interrupted copy is safe to finish.</summary>
        public StoreResult Move(string oldKey, string newKey, bool dryRun = false)
        {
            Schema.Require(newKey != oldKey, "The source and destination must differ.");
            return SaveSource(oldKey, newKey, dryRun, null);
        }

        private StoreResult SaveSource(string oldKey, string newKey, bool dryRun,
            Action<AuthoringProject, string, JsonObject>? edit)
        {
            var source = SplitKey(oldKey);
            var target = SplitKey(newKey);
            // An interrupted cross-file move can leave two copies of the same UUID.
            var project = new AuthoringProject(_root, raw: true);
            var from = FindKey(project, source) ?? throw new ProjectError(
                edit == null ? "E-REF-MISSING" : "E-CONFLICT", "The source key does not exist.");
            var original = project.Document(from);
            RequireEditable(original);
            var header = JsonSerializer.SerializeToElement(original);
            header.Fields("schemaVersion", "namespace", "messages", "sourceLocale", "defaults", "sequence", "generated");
            Schema.Version(header);
            var config = new ProjectConfig(JsonSerializer.SerializeToElement(project.Document("loc.json")));
            config.Locale(header.Text("sourceLocale", config.SourceLocale));
            var defaults = header.Optional("defaults");
            defaults?.Fields("tier");
            Schema.Require(Profile.IsToken(defaults?.Text("tier") ?? "ui"), "Invalid default tier.");
            var raw = header.Field("messages", JsonValueKind.Object).Field(source.Name, JsonValueKind.Object);
            var id = Schema.Id(raw.Text("id"));
            var messages = original["messages"]!.AsObject();
            var record = messages[source.Name]!.AsObject();
            edit?.Invoke(project, from, record);
            if (newKey == oldKey)
            {
                project.Write(from, original);
                project.Changes.Add(new StoreChange(id, oldKey));
                return FinishSource(project, id, dryRun);
            }
            var found = FindKey(project, target);
            if (source.Namespace == target.Namespace)
            {
                if (found != null)
                {
                    throw new ProjectError("E-CONFLICT", "The new key already exists.");
                }
                var position = messages.IndexOf(source.Name);
                messages.Remove(source.Name);
                messages.Insert(position, target.Name, record);
                project.Write(from, original);
            }
            else
            {
                var to = found ?? SourcePath(project, target.Namespace);
                var destination = project.Shard(to, target.Namespace, null);
                RequireEditable(destination);
                var copy = record.DeepClone().AsObject();
                PreserveInherited(copy, "sourceLocale", original["sourceLocale"], destination["sourceLocale"], config.SourceLocale);
                PreserveInherited(copy, "tier", original["defaults"]?["tier"], destination["defaults"]?["tier"], "ui");
                var targetMessages = destination["messages"]!.AsObject();
                if (found != null && !JsonNode.DeepEquals(targetMessages[target.Name], copy))
                {
                    throw new ProjectError("E-CONFLICT", "The destination differs from the expected copy.", to);
                }
                if (found == null)
                {
                    targetMessages.Add(target.Name, copy);
                    project.Write(to, destination);
                }
                messages.Remove(source.Name);
                project.Write(from, messages.Count == 0 && original["sequence"] == null ? null : original);
            }
            project.Changes.Add(new StoreChange(id, newKey, before: oldKey, after: newKey));
            return edit == null
                ? project.Finish(dryRun, reader => ValidateNames(reader.Messages.Values))
                : FinishSource(project, id, dryRun);
        }

        private static void PreserveInherited(JsonObject record, string name, JsonNode? from, JsonNode? to, string fallback)
        {
            var before = from?.GetValue<string>() ?? fallback;
            var after = to?.GetValue<string>() ?? fallback;
            if (before != after && !record.ContainsKey(name))
            {
                record[name] = before;
            }
        }

        private static string? FindKey(AuthoringProject project, (string Namespace, string Name) key)
        {
            string? found = null;
            foreach (var path in project.Sources)
            {
                var source = project.Document(path);
                if (source["namespace"]?.GetValue<string>() != key.Namespace || source["messages"]?[key.Name] == null)
                {
                    continue;
                }
                if (found != null)
                {
                    throw new ProjectError("E-KEY-DUP", "The key is ambiguous.", path);
                }
                found = path;
            }
            return found;
        }
    }
}
