using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace Locc.Tooling
{
    public sealed partial class ProjectStore
    {
        /// <summary>Replaces machine findings and checks an eligible slot. A review never edits or approves text.</summary>
        public StoreResult ApplyReview(EditToken edit, string reviewer, IReadOnlyList<ReviewIssue> findings,
            string slot = "current", bool dryRun = false)
        {
            RequireMachine(reviewer);
            RequireSlot(slot);
            return Edit(edit, dryRun, (project, definition, entry) =>
            {
                var document = RequiredSlot(entry, slot);
                var previous = Validate(project, definition, edit.Locale, slot, document);
                RequireCurrent(definition, previous);
                if (previous.SealValid == false)
                {
                    throw new ProjectError("E-SEAL", "Review cannot restore an invalid proof.");
                }
                var blocked = ReplaceFindings(document, reviewer, findings);
                var manual = previous.Context != definition.Context && project.Reader.Config.Tier(definition.Tier).HumanContext;
                if (!blocked && !manual)
                {
                    document["ctx"] = definition.Context;
                    if (previous.State != "approved")
                    {
                        document["state"] = "checked";
                        document["by"] = reviewer;
                        Seal(definition.Id, edit.Locale, document);
                    }
                }
                return slot;
            });
        }

        /// <summary>Records a human resolution using the issue index in the captured slot.</summary>
        public StoreResult ResolveIssue(EditToken edit, int index, string by, string slot = "current", bool dryRun = false)
        {
            var human = Human(by);
            RequireSlot(slot);
            return Edit(edit, dryRun, (_, _, entry) =>
            {
                var document = RequiredSlot(entry, slot);
                if (document["issues"] is not JsonArray issues || index < 0 || index >= issues.Count
                    || issues[index] is not JsonObject issue)
                {
                    throw new ProjectError("E-REF-MISSING", "Unknown issue in the selected slot.");
                }
                issue["resolved"] = true;
                issue["resolvedBy"] = human;
                return slot;
            });
        }

        private static bool ReplaceFindings(JsonObject document, string reviewer, IEnumerable<ReviewIssue> findings)
        {
            var issues = document["issues"]?.AsArray() ?? new JsonArray();
            for (var i = issues.Count - 1; i >= 0; i--)
            {
                var author = issues[i]!["by"]?.GetValue<string>();
                if (author?.StartsWith("ai:", StringComparison.Ordinal) == true)
                {
                    issues.RemoveAt(i);
                }
            }
            foreach (var finding in findings)
            {
                issues.Add(finding.ToDocument(reviewer));
            }
            if (issues.Count == 0)
            {
                document.Remove("issues");
                return false;
            }
            document["issues"] = issues;
            return issues.Any(issue => issue!["severity"]!.GetValue<string>() == "error"
                && issue["resolved"]?.GetValue<bool>() != true);
        }

        private static void RequireMachine(string name)
        {
            if (!name.StartsWith("ai:", StringComparison.Ordinal) || name.AsSpan(3).IsWhiteSpace())
            {
                throw new ProjectError("E-AUTHOR", "Identify the AI role and model.");
            }
        }
    }
}
