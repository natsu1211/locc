using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Locc.Tooling
{
    /// <summary>File-only authoring. No lock survives a call, a review or a delayed translation.</summary>
    public sealed partial class ProjectStore
    {
        private readonly string _root;

        /// <summary>Targets one project root. Construction performs no writes and holds no lock.</summary>
        public ProjectStore(string directory)
        {
            _root = Path.GetFullPath(directory);
        }

        /// <summary>Read a fresh UUID index and retain the full source, configuration and entry for comparison.</summary>
        public EditToken Capture(string key, string locale)
        {
            var project = new AuthoringProject(_root);
            return new EditToken(project, project.Definition(key), locale);
        }

        /// <summary>A human change is always a new, protected draft.</summary>
        public StoreResult SaveDraft(EditToken edit, string text, string by, string slot = "current", bool dryRun = false,
            string? reason = null, string? severity = null, string? comment = null)
        {
            var author = Human(by);
            RequireSlot(slot);
            return Edit(edit, dryRun, (project, definition, entry) =>
            {
                entry[slot] = HumanDraft(project, definition, edit.Locale, entry, slot, text, author, reason, severity).Document;
                return slot;
            }, comment);
        }

        /// <summary>Edits the locale-specific comment without creating text or changing either translation slot.</summary>
        public StoreResult SaveComment(EditToken edit, string comment, string by, bool dryRun = false)
        {
            Human(by);
            return Edit(edit, dryRun, (_, _, _) => null, comment);
        }

        private static (JsonObject Document, Translation Value) HumanDraft(AuthoringProject project, Definition definition, string locale,
            JsonObject? entry, string slot, string text, string author, string? reason = null, string? severity = null)
        {
            if (slot == "candidate" && entry?["current"] == null)
            {
                throw new ProjectError("E-REF-MISSING", "A candidate requires an existing current translation.");
            }
            var draft = Draft(definition, text, author, entry?[slot]?["issues"]);
            var value = Validate(project, definition, locale, slot, draft);
            var previous = Existing(project, definition, locale, slot);
            if (previous?.Text != text)
            {
                project.Record(definition, previous, "corrected", author, text, reason, severity);
            }
            return (draft, value);
        }

        /// <summary>Persists an externally supplied machine draft without calling a provider. Never replaces protected text.</summary>
        public StoreResult ApplyMachineDraft(EditToken edit, string text, string origin, bool dryRun = false,
            bool asCandidate = false)
        {
            RequireMachine(origin);
            return Edit(edit, dryRun, (project, definition, entry) =>
            {
                var current = Existing(project, definition, edit.Locale, "current");
                var reuse = current != null && current.Revision != definition.Revision && current.Text == text;
                var slot = current != null && (current.Protected || reuse || asCandidate) ? "candidate" : "current";
                var existing = Existing(project, definition, edit.Locale, slot);
                if (existing?.Protected == true)
                {
                    throw new ProjectError("E-PROTECTED", "A human or unverified draft already occupies the candidate slot.");
                }
                var draft = Draft(definition, text, origin, entry[slot]?["issues"]);
                if (existing != null && project.Reader.Config.Tier(definition.Tier).HumanContext)
                {
                    draft["ctx"] = existing.Context;
                }
                Seal(definition.Id, edit.Locale, draft);
                Validate(project, definition, edit.Locale, slot, draft);
                entry[slot] = draft;
                return slot;
            });
        }

        private StoreResult Edit(EditToken edit, bool dryRun,
            Func<AuthoringProject, Definition, JsonObject, string?> modify, string? comment = null)
        {
            return WithEditRetry(() =>
            {
                var project = new AuthoringProject(_root);
                var definition = project.Definition(edit.Key, true);
                edit.Verify(project, definition);
                var entry = project.Entry(definition, edit.Locale, true, out var path)!;
                var slot = modify(project, definition, entry);
                entry["key"] = definition.Key;
                if (comment == "")
                {
                    entry.Remove("comment");
                }
                else if (comment != null)
                {
                    entry["comment"] = comment;
                }

                var shard = project.Document(path);
                // A comment may precede the first translation. Remove the entry when only the key hint remains.
                var empty = entry.Count == 1;
                if (empty)
                {
                    var entries = shard["entries"]!.AsObject();
                    entries.Remove(AuthoringProject.EntryName(entries, definition.Id));
                }
                if (!empty || project.Snapshot.Files.ContainsKey(path))
                {
                    project.Write(path, shard);
                }
                project.Changes.Add(new StoreChange(definition.Id, definition.Key, edit.Locale, slot));
                var result = project.Finish(dryRun);
                // A follow-up review must compare against this write, even if another editor saves immediately.
                result.Written = new EditToken(project, definition, edit.Locale, empty ? null : entry);
                return result;
            });
        }

        private static StoreResult WithEditRetry(Func<StoreResult> apply)
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    return apply();
                }
                catch (ProjectError error) when (error.Code == "E-INPUT-CHANGED" && attempt < 3)
                {
                    // A race before publication can be merged only against the original edit snapshot.
                }
            }
        }

        private static Translation? Existing(AuthoringProject project, Definition definition, string locale, string slot)
        {
            if (!project.Reader.Translations.TryGetValue((definition.Id, locale), out var record))
            {
                return null;
            }
            return slot == "current" ? record.Current : record.Candidate;
        }

        private static JsonObject Draft(Definition definition, string text, string origin, JsonNode? issues)
        {
            ProjectFiles.RequireText(text);
            ProjectFiles.RequireText(origin);
            var draft = new JsonObject
            {
                ["source"] = definition.Text,
                ["rev"] = definition.Revision,
                ["text"] = text,
                ["state"] = "draft",
                ["origin"] = origin,
                ["ctx"] = definition.Context
            };
            if (issues != null)
            {
                draft["issues"] = issues.DeepClone();
            }
            return draft;
        }

        private static void Seal(string id, string locale, JsonObject slot)
        {
            slot["seal"] = Fingerprints.Seal(id, locale, slot["rev"]!.GetValue<string>(),
                slot["source"]!.GetValue<string>(), slot["text"]!.GetValue<string>(), slot["state"]!.GetValue<string>(),
                slot["origin"]!.GetValue<string>(), slot["by"]?.GetValue<string>() ?? "", slot["ctx"]!.GetValue<string>());
        }

        internal static CompiledMessage ValidateSuggestion(AuthoringProject project, Definition definition, string locale, string text)
        {
            var draft = Draft(definition, text, "human:preview", null);
            return CompileSlot(project, definition, locale, "current", draft).Message;
        }

        private static Translation Validate(AuthoringProject project, Definition definition, string locale,
            string slot, JsonObject document)
        {
            return CompileSlot(project, definition, locale, slot, document).Slot;
        }

        private static (Translation Slot, CompiledMessage Message) CompileSlot(AuthoringProject project,
            Definition definition, string locale, string slot, JsonObject document)
        {
            var candidate = new Translation(definition.Id, "", locale, slot, JsonSerializer.SerializeToElement(document));
            if (candidate.Invalid != null)
            {
                throw new ProjectError("E-SCHEMA", candidate.Invalid);
            }
            var markup = project.Reader.Config.Markup;
            CompiledMessage source;
            string[] required;
            try
            {
                source = MessageCompiler.Compile(definition.Text, definition.Arguments, markup);
                required = MarkupSync.Check(source.Body, markup, null);
            }
            catch (CompileError error)
            {
                throw new ProjectError(Diagnostic.At(error, definition, definition.File, definition.Locale, definition.Text, false));
            }
            try
            {
                var compiled = MessageCompiler.Compile(candidate.Text, definition.Arguments, markup);
                MarkupSync.Check(compiled.Body, markup, required);
                MessageChecks.ValidateTranslation(definition, candidate, source.Body, compiled.Body, project.Reader.Terms,
                    (_, _) => { });
                return (candidate, compiled);
            }
            catch (CompileError error)
            {
                project.Entry(definition, locale, false, out var path);
                throw new ProjectError(Diagnostic.At(error, definition, path, locale, candidate.Text, false, slot));
            }
        }

        private static string Human(string by)
        {
            ProjectFiles.RequireText(by);
            var name = by.Trim();
            if (name.Length == 0 || name.StartsWith("ai:", StringComparison.OrdinalIgnoreCase)
                || name.Equals("human:", StringComparison.OrdinalIgnoreCase))
            {
                throw new ProjectError("E-AUTHOR", "A human identity is required.");
            }
            return name.StartsWith("human:", StringComparison.Ordinal) ? name : "human:" + name;
        }

        private static void RequireSlot(string slot)
        {
            if (slot is not ("current" or "candidate"))
            {
                throw new ProjectError("E-SCHEMA", "Expected current or candidate.");
            }
        }
    }
}
