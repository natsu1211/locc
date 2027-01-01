using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace Locc.Tooling
{
    public sealed partial class ProjectStore
    {
        /// <summary>Approves the current text only after revalidating the latest source contract.</summary>
        public StoreResult Approve(EditToken edit, string by, bool dryRun = false, string? comment = null)
        {
            return CompleteTranslation(edit, by, approve: true, dryRun: dryRun, comment: comment);
        }

        /// <summary>Completes a human translation. Without a separate review step this is the final approval.</summary>
        public StoreResult CompleteTranslation(EditToken edit, string by, string? text = null, bool approve = false,
            bool dryRun = false, string? reason = null, string? severity = null, string? comment = null)
        {
            var human = Human(by);
            return Edit(edit, dryRun, (project, definition, entry) =>
            {
                JsonObject document;
                Translation current;
                if (text != null && text != edit.Current)
                {
                    (document, current) = HumanDraft(project, definition, edit.Locale, entry, "current", text, human, reason, severity);
                    entry["current"] = document;
                }
                else
                {
                    document = RequiredSlot(entry, "current");
                    current = Validate(project, definition, edit.Locale, "current", document);
                }
                var final = approve || !project.Reader.Config.ReviewEnabled;
                FinishTranslation(definition, document, current, by, human, final);
                if (final || current.IsAi)
                {
                    project.Record(definition, current, final ? "approved" : "accepted", human, current.Text);
                }
                return "current";
            }, comment);
        }

        private static void FinishTranslation(Definition definition, JsonObject document, Translation current,
            string by, string human, bool approve)
        {
            RequireCurrent(definition, current);
            if (current.Blocked)
            {
                throw new ProjectError("E-ISSUE", "Resolve all blocking issues before completing the translation.");
            }
            if (approve)
            {
                document["state"] = "approved";
                document["ctx"] = definition.Context;
            }
            else
            {
                Schema.Require(current.State != "approved" || current.SealValid == false, "Reopen the approved translation first.");
                document["state"] = "draft";
            }
            if (current.SealValid == false || !approve && current.IsAi)
            {
                document["origin"] = human;
            }
            document["by"] = by.Trim();
            Seal(definition.Id, current.Locale, document);
        }

        /// <summary>Withdraws completion or approval without rebasing the translation or discarding its review findings.</summary>
        public StoreResult Reopen(EditToken edit, string by, bool dryRun = false, string? comment = null)
        {
            var human = Human(by);
            return Edit(edit, dryRun, (project, definition, entry) =>
            {
                var current = RequiredSlot(entry, "current");
                var previous = Existing(project, definition, edit.Locale, "current")!;
                Schema.Require(previous.State is "approved" or "checked" || previous.Submitted, "Expected a finished translation.");
                current["state"] = "draft";
                current["origin"] = human;
                current.Remove("seal");
                current.Remove("by");
                return "current";
            }, comment);
        }

        /// <summary>Clears both translation slots and their findings, retaining any shared comment.</summary>
        public StoreResult ClearTranslation(EditToken edit, bool dryRun = false)
        {
            return Edit(edit, dryRun, (_, _, entry) =>
            {
                if (!entry.ContainsKey("current") && !entry.ContainsKey("candidate"))
                {
                    throw new ProjectError("E-REF-MISSING", "No translation to clear.");
                }
                entry.Remove("current");
                entry.Remove("candidate");
                return null;
            });
        }

        /// <summary>Adopts the captured proposal with any human edits, optionally submitting or approving the result.</summary>
        public StoreResult Accept(EditToken edit, string by, bool dryRun = false, string? text = null, bool complete = false,
            bool approve = false, string? reason = null, string? severity = null, string? comment = null)
        {
            var human = Human(by);
            return Edit(edit, dryRun, (project, definition, entry) =>
            {
                var previous = RequiredSlot(entry, "current");
                var document = RequiredSlot(entry, "candidate");
                var candidate = Validate(project, definition, edit.Locale, "candidate", document);
                RequireCurrent(definition, candidate);
                if (candidate.SealValid == false)
                {
                    throw new ProjectError("E-SEAL", "Cannot adopt a candidate with an invalid proof.");
                }
                var adopted = text ?? candidate.Text;
                var draft = Draft(definition, adopted, human, document["issues"]);
                if (previous["issues"] is JsonArray issues)
                {
                    var combined = draft["issues"]?.AsArray() ?? new JsonArray();
                    foreach (var issue in issues)
                    {
                        if (!combined.Any(item => JsonNode.DeepEquals(item, issue)))
                        {
                            combined.Add(issue?.DeepClone());
                        }
                    }
                    draft["issues"] = combined;
                }
                var current = Validate(project, definition, edit.Locale, "current", draft);
                var final = approve || complete && !project.Reader.Config.ReviewEnabled;
                if (complete || final)
                {
                    FinishTranslation(definition, draft, current, by, human, final);
                }
                var decision = adopted != candidate.Text ? "corrected" : final ? "approved" : "accepted";
                project.Record(definition, candidate, decision, human, adopted, reason, severity);
                entry["current"] = draft;
                entry.Remove("candidate");
                return "current";
            }, comment);
        }

        /// <summary>Removes only the preview slot, even if the candidate itself is malformed.</summary>
        public StoreResult Reject(EditToken edit, bool dryRun = false, string by = "reviewer", string? reason = null,
            string? severity = null)
        {
            var human = Human(by);
            return Edit(edit, dryRun, (project, definition, entry) =>
            {
                if (!entry.Remove("candidate"))
                {
                    throw new ProjectError("E-REF-MISSING", "No candidate to reject.");
                }
                project.Record(definition, Existing(project, definition, edit.Locale, "candidate"), "rejected", human,
                    edit.Current, reason, severity);
                return "candidate";
            });
        }

        /// <summary>Confirms context without changing text, authorship or human approval.</summary>
        public StoreResult Acknowledge(EditToken edit, string by, string slot = "current", bool dryRun = false)
        {
            Human(by);
            RequireSlot(slot);
            return Edit(edit, dryRun, (project, definition, entry) =>
            {
                var document = RequiredSlot(entry, slot);
                var value = Validate(project, definition, edit.Locale, slot, document);
                RequireCurrent(definition, value);
                if (value.SealValid == false)
                {
                    throw new ProjectError("E-SEAL", "Context review cannot restore an invalid proof.");
                }
                document["ctx"] = definition.Context;
                if (value.State == "checked")
                {
                    Seal(definition.Id, edit.Locale, document);
                }
                return slot;
            });
        }

        /// <summary>Rebinds current slots across exactly one equivalent source text change, retaining their approvers.</summary>
        public StoreResult Keep(string key, string reason, string by, string? locale = null, string? exclude = null,
            string? fromRevision = null, bool dryRun = false)
        {
            Human(by);
            Schema.Require(!string.IsNullOrWhiteSpace(reason), "A reason is required for an equivalent revision.");
            var project = new AuthoringProject(_root);
            var message = project.Definition(key);
            var config = project.Reader.Config;
            var included = LocaleFilter(config, locale, config.Locales);
            included.ExceptWith(LocaleFilter(config, exclude, Array.Empty<string>()));
            var records = project.Reader.Translations
                .Where(pair => pair.Key.Id == message.Id && included.Contains(pair.Key.Locale))
                .Select(pair => pair.Value.Current)
                .OfType<Translation>()
                .Where(slot => slot.Revision != message.Revision && (fromRevision == null || slot.Revision == fromRevision))
                .OrderBy(slot => slot.Locale, StringComparer.Ordinal)
                .ToArray();
            if (records.Length == 0 || records.Select(record => record.Revision).Distinct().Count() != 1)
            {
                throw new ProjectError("E-REV-MISMATCH", "Expected exactly one prior revision. Restrict locales or specify --from-rev.");
            }

            foreach (var previous in records)
            {
                var old = Fingerprints.Revision(previous.Source, message.Locale, message.SemanticVersion);
                if (old != previous.Revision || previous.Invalid != null)
                {
                    throw new ProjectError("E-REV-MISMATCH", "Only a source text change can be kept.", previous.File);
                }
                if (previous.SealValid != true)
                {
                    throw new ProjectError("E-SEAL", "An intact proof is required to preserve a previous state.", previous.File);
                }
                var entry = project.Entry(message, previous.Locale, false, out var path)!;
                var current = RequiredSlot(entry, "current");
                Validate(project, message, previous.Locale, "current", current);
                current["source"] = message.Text;
                current["rev"] = message.Revision;
                Seal(message.Id, previous.Locale, current);
                project.Write(path, project.Document(path));
                project.Changes.Add(new StoreChange(message.Id, key, previous.Locale, "current", previous.Source, message.Text));
            }
            var audit = new JsonObject
            {
                ["action"] = "keep",
                ["by"] = by,
                ["reason"] = reason,
                ["id"] = message.Id,
                ["from"] = records[0].Revision,
                ["to"] = message.Revision,
                ["locales"] = new JsonArray(records.Select(record => (JsonNode?)record.Locale).ToArray())
            };
            var receipt = Fingerprints.Content(records[0].Revision + message.Revision, string.Join(",", records.Select(record => record.Locale)));
            project.Write($".loc/operations/keep-{message.Id}-{receipt}.json", audit);
            return project.Finish(dryRun);
        }

        private static HashSet<string> LocaleFilter(ProjectConfig config, string? filter, string[] defaults)
        {
            var values = filter?.Split(',', StringSplitOptions.TrimEntries) ?? defaults;
            return new HashSet<string>(values.Select(config.Locale), StringComparer.Ordinal);
        }

        private static JsonObject RequiredSlot(JsonObject entry, string slot)
        {
            return entry[slot] as JsonObject ?? throw new ProjectError("E-REF-MISSING", $"Missing {slot} slot.");
        }

        private static void RequireCurrent(Definition definition, Translation translation)
        {
            if (translation.Revision != definition.Revision || translation.Source != definition.Text)
            {
                throw new ProjectError("E-STALE", "The source changed. Review the translation against the current revision.");
            }
        }
    }
}
