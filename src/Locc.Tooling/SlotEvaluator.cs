using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace Locc.Tooling
{
    internal sealed class SlotEvaluator
    {
        private readonly ProjectConfig _config;
        private readonly BuildPolicy _policy;
        private readonly Definition _definition;
        private readonly string[] _required;
        private readonly List<Diagnostic> _diagnostics;
        private readonly IReadOnlyList<GlossaryTerm> _terms;
        private readonly JsonObject _source;

        internal SlotEvaluator(ProjectConfig config, BuildPolicy policy, Definition definition,
            string[] required, List<Diagnostic> diagnostics, JsonObject source, IReadOnlyList<GlossaryTerm> terms)
        {
            _config = config;
            _policy = policy;
            _definition = definition;
            _required = required;
            _diagnostics = diagnostics;
            _source = source;
            _terms = terms;
        }

        internal JsonObject? Select(TranslationEntry entry, MessageStatus result)
        {
            var current = entry.Current;
            var candidate = entry.Candidate;
            JsonObject? body = null;
            if (current != null)
            {
                result.Current = new SlotStatus(current, _definition);
                body = Evaluate(current, result.Current);
                if (body != null)
                {
                    result.Selected = "current";
                }
            }
            if (candidate != null)
            {
                result.Candidate = new SlotStatus(candidate, _definition);
                var preview = Evaluate(candidate, result.Candidate);
                if (preview != null && current != null)
                {
                    result.Selected = "candidate";
                    return preview;
                }
                if (current == null)
                {
                    result.Candidate.Eligible = false;
                }
            }
            return body;
        }

        private JsonObject? Evaluate(Translation slot, SlotStatus status)
        {
            var candidate = slot.Slot == "candidate";
            var directRequired = _policy.DirectRequired(_config, slot.Locale);
            var fatal = !candidate && directRequired && (_policy.Release || !_policy.AllowCandidate);
            CompiledMessage compiled;
            try
            {
                if (slot.Invalid != null)
                {
                    throw new CompileError("E-SCHEMA", 0, slot.Invalid);
                }
                compiled = MessageCompiler.Compile(slot.Text, _definition.Arguments, _config.Markup);
                MarkupSync.Check(compiled.Body, _config.Markup, _required);
                MessageChecks.ValidateTranslation(_definition, slot, _source, compiled.Body, _terms, (code, message) =>
                {
                    if (!slot.Waived.Contains(code))
                    {
                        Report(slot, code, message);
                    }
                });
                if (!slot.Waived.Contains("W-LENGTH") && MessageChecks.ExceedsLimit(_definition, compiled.Body, slot.Locale))
                {
                    Report(slot, "W-LENGTH", "Estimated text exceeds layout constraints.");
                }
                status.Valid = true;
            }
            catch (CompileError error)
            {
                _diagnostics.Add(Diagnostic.At(error, _definition, slot.File, slot.Locale, slot.Text, !fatal, slot.Slot));
                return null;
            }

            foreach (var name in compiled.UncertainArguments)
            {
                if (!slot.Waived.Contains("W-ARG-USAGE"))
                {
                    Report(slot, "W-ARG-USAGE", $"Review how each branch conveys '{name}'.");
                }
            }
            var reason = _policy.BlockReason(slot, status, _config.Tier(_definition.Tier));
            if (slot.SealValid == false)
            {
                Report(slot, "E-SEAL", "Proof is absent or invalid. Treating this slot as a protected draft.",
                    fatal && _policy.Release);
            }
            if (status.IsStale)
            {
                Report(slot, "W-STALE", "Source revision changed.");
            }
            if (status.NeedsReview)
            {
                Report(slot, "W-CTX", "Local context changed.");
            }
            if (status.Blocked)
            {
                Report(slot, "E-ISSUE", "The slot has an unresolved blocking issue.", fatal && _policy.Release);
            }
            if (reason == "E-TIER-STATE")
            {
                Report(slot, reason, $"Slot does not satisfy the '{_definition.Tier}' publication policy.", fatal);
            }
            status.Eligible = reason == null && (!candidate || _policy.AllowCandidate && slot.SealValid != false && !slot.Blocked);
            return status.Eligible ? compiled.Body : null;
        }

        private void Report(Translation slot, string code, string message, bool error = false)
        {
            _diagnostics.Add(new Diagnostic(code, message, slot.File, _definition.Id, _definition.Key,
                slot.Locale, warning: !error, slot: slot.Slot));
        }
    }
}
