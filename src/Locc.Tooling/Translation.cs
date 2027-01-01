using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Locc.Tooling
{
    /// <summary>Raw slot plus independently recomputed proof. Reading never repairs a broken seal.</summary>
    internal sealed class Translation
    {
        internal Translation(string id, string file, string locale, string slot, JsonElement record)
        {
            File = file;
            Locale = locale;
            Slot = slot;
            try
            {
                record.Fields("source", "rev", "text", "state", "origin", "ctx", "by", "seal", "issues", "waive");
                Text = record.Text("text");
                Source = record.Text("source");
                Revision = record.Text("rev");
                Context = record.Text("ctx");
                State = record.Text("state");
                Origin = record.Text("origin");
                By = record.Text("by", "");
                Schema.Require(State is "draft" or "checked" or "approved", "Invalid translation state.");
                Schema.Require(IsDigest(Revision) && IsDigest(Context), "Expected 16 lowercase hexadecimal characters.");
                Schema.Require(!string.IsNullOrWhiteSpace(Origin), "Missing translation origin.");
                var provided = record.Text("seal", "");
                if (IsAi || State != "draft" || record.TryGetProperty("seal", out _))
                {
                    SealValid = (State == "draft" || !string.IsNullOrWhiteSpace(By))
                        && (State != "approved" || !By.StartsWith("ai:", StringComparison.OrdinalIgnoreCase))
                        && provided == Fingerprints.Seal(id, locale, Revision, Source, Text, State, Origin, By, Context);
                }
                ReadIssues(record);
            }
            catch (ProjectError error)
            {
                Invalid = error.Message;
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException)
            {
                Invalid = "Invalid translation field or Unicode.";
            }
        }

        internal string File { get; }

        internal string Locale { get; }

        internal string Slot { get; }

        internal string? Invalid { get; }

        internal string Text { get; } = "";

        internal string Source { get; } = "";

        internal string Revision { get; } = "";

        internal string Context { get; } = "";

        internal string Origin { get; } = "";

        internal string By { get; } = "";

        internal string State { get; } = "draft";

        internal bool? SealValid { get; }

        internal bool IsAi => Origin.StartsWith("ai:", StringComparison.Ordinal) && !Origin.AsSpan(3).IsWhiteSpace();

        // A signed-off translation is still a draft for publication. Only explicit review changes that gate.
        internal bool Submitted => State == "draft" && SealValid == true && Invalid == null && !IsAi
            && !string.IsNullOrWhiteSpace(By) && !By.StartsWith("ai:", StringComparison.OrdinalIgnoreCase);

        internal bool Protected => Invalid != null || State == "approved" || SealValid != true || !IsAi;

        internal bool Blocked { get; private set; }

        internal int IssueCount { get; private set; }

        internal HashSet<string> Waived { get; } = new HashSet<string>(StringComparer.Ordinal);

        private void ReadIssues(JsonElement record)
        {
            if (record.TryGetProperty("issues", out var issues))
            {
                Schema.Require(issues.ValueKind == JsonValueKind.Array, "Expected an issues array.");
                foreach (var issue in issues.EnumerateArray())
                {
                    issue.Fields("code", "severity", "message", "resolved", "resolvedBy", "by", "suggestion");
                    Schema.Require(!string.IsNullOrWhiteSpace(issue.Text("code")), "An issue needs a code.");
                    var severity = issue.Text("severity");
                    Schema.Require(severity is "error" or "warning" or "info", "Invalid issue severity.");
                    issue.Text("message");
                    issue.Text("suggestion", "");
                    issue.Text("resolvedBy", "");
                    issue.Text("by", "");
                    if (!issue.Flag("resolved"))
                    {
                        IssueCount++;
                        Blocked |= severity == "error";
                    }
                }
            }
            if (record.TryGetProperty("waive", out var waivers))
            {
                Schema.Require(waivers.ValueKind == JsonValueKind.Array, "Expected a waiver array.");
                foreach (var waiver in waivers.EnumerateArray())
                {
                    waiver.Fields("code", "reason", "content");
                    var code = waiver.Text("code");
                    Schema.Require(code is "W-SPACE" or "W-LENGTH" or "W-TERM" or "W-UNTRANSLATED" or "W-PUNCT"
                        or "W-NUMBER" or "W-ARG-USAGE", "Only deterministic warnings can be waived.");
                    Schema.Require(!string.IsNullOrWhiteSpace(waiver.Text("reason")), "Waiver reason is required.");
                    var content = waiver.Text("content");
                    Schema.Require(IsDigest(content), "Expected a content fingerprint for the waiver.");
                    if (content == Fingerprints.Content(Source, Text))
                    {
                        Waived.Add(code);
                    }
                }
            }
        }

        private static bool IsDigest(string value)
        {
            return value.Length == 16 && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
        }
    }
}
