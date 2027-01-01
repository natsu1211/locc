using System;
using System.Text.Json;

namespace Locc.Tooling
{
    /// <summary>Release can tighten project rules, but cannot opt out of the frozen publication gates.</summary>
    internal sealed class BuildPolicy
    {
        internal BuildPolicy(string name, JsonElement? settings)
        {
            Name = name;
            Minimum = Release ? "tier" : "draft";
            UseStale = !Release;
            if (settings is not JsonElement options)
            {
                return;
            }

            options.Fields("minState", "allowCandidate", "useStale", "onMissing");
            Minimum = options.Text("minState", Minimum);
            AllowCandidate = options.Flag("allowCandidate");
            UseStale = options.Flag("useStale", UseStale);
            var missing = options.Text("onMissing", "fallback");
            Schema.Require(missing is "error" or "fallback", "Invalid missing-translation policy.");
            ErrorOnMissing = missing == "error";
            Schema.Require(Minimum is "draft" or "checked" or "approved" or "tier", "Invalid minimum state.");
            if (Release)
            {
                Schema.Require(!AllowCandidate && !UseStale && Minimum is "tier" or "approved",
                    "Release requires tier or approved, no candidates and no stale translations.");
            }
        }

        internal string Name { get; }

        internal bool Release => Name == "release";

        internal string Minimum { get; }

        internal bool AllowCandidate { get; }

        internal bool UseStale { get; }

        internal bool ErrorOnMissing { get; }

        internal bool DirectRequired(ProjectConfig config, string locale)
        {
            return ErrorOnMissing || Release && config.RequiredLocales.Contains(locale);
        }

        internal string? BlockReason(Translation slot, SlotStatus status, TierRule tier)
        {
            if (!status.Valid)
            {
                return "E-SCHEMA";
            }
            if (Release && status.Blocked)
            {
                return "E-ISSUE";
            }
            if (status.IsStale && !UseStale)
            {
                return "E-TIER-STATE";
            }

            var minimum = Minimum == "tier" ? tier.Minimum : Minimum;
            if (minimum != "draft" && slot.SealValid == false)
            {
                return "E-SEAL";
            }
            if (minimum == "approved" && status.EffectiveState != "approved"
                || minimum == "checked" && status.EffectiveState == "draft")
            {
                return "E-TIER-STATE";
            }
            if (status.NeedsReview && minimum != "draft" && (tier.HumanContext || status.EffectiveState == "checked"))
            {
                return "E-TIER-STATE";
            }
            return null;
        }
    }
}
