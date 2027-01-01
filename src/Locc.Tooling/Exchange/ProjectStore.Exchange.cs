using System.Text.Json;
using System.Text.Json.Nodes;

namespace Locc.Tooling
{
    public sealed partial class ProjectStore
    {
        internal static string? ImportRow(AuthoringProject project, Definition message, string locale,
            WorkbookRow row, string by)
        {
            var original = row.Original(project, message, locale);
            var entry = project.Entry(message, locale, false, out var path);
            var current = JsonNode.DeepEquals(original["current"], entry?["current"]);
            var candidate = JsonNode.DeepEquals(original["candidate"], entry?["candidate"]);
            var changed = row.Text.Length != 0 && row.Text != original["current"]?["text"]?.GetValue<string>();
            if (!current || !candidate)
            {
                // A retry must have been allowed to write this exact slot in the exported state.
                var slot = current ? "candidate" : "current";
                if (changed && current != candidate && CanRetry(message, locale, original, slot) &&
                    JsonNode.DeepEquals(entry?[slot], Draft(message, row.Text, Human(by), original[slot]?["issues"])))
                {
                    return null;
                }
                throw new ProjectError("E-CONFLICT", "The current translation or candidate changed. Export again.");
            }
            if (!changed)
            {
                return null;
            }
            var target = Existing(project, message, locale, "current")?.Protected == true ? "candidate" : "current";
            if (Existing(project, message, locale, target)?.Protected == true)
            {
                throw new ProjectError("E-PROTECTED", "Review the protected candidate before importing another.");
            }
            // Validate before creating a missing entry. Other valid rows may still publish this shard.
            var draft = HumanDraft(project, message, locale, entry, target, row.Text, Human(by)).Document;
            entry ??= project.Entry(message, locale, true, out path)!;
            entry["key"] = message.Key;
            entry[target] = draft;
            project.Changes.Add(new StoreChange(message.Id, message.Key, locale, target));
            return path;
        }

        private static bool CanRetry(Definition message, string locale, JsonObject original, string slot)
        {
            bool Protected(string name)
            {
                var previous = original[name];
                return previous != null &&
                    new Translation(message.Id, "", locale, name, JsonSerializer.SerializeToElement(previous)).Protected;
            }

            return slot == "current" ? !Protected("current") : Protected("current") && !Protected("candidate");
        }
    }
}
