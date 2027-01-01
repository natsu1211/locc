using System.Text.Json;

namespace Locc.Tooling
{
    internal sealed class TierRule
    {
        internal TierRule(string name, JsonElement? settings = null)
        {
            Schema.Require(Profile.IsToken(name), "Invalid tier name.");
            if (settings is not JsonElement tier)
            {
                return;
            }
            tier.Fields("release", "contextChange");
            Minimum = tier.Text("release", "approved");
            var context = tier.Text("contextChange", "review");
            Schema.Require(context is "human" or "review" or "ai", "Invalid context review policy.");
            Schema.Require(Minimum is "approved" or "checked", "Invalid tier release gate.");
            if (name is "commerce" or "story" or "compliance" or "critical" or "paid")
            {
                Schema.Require(Minimum == "approved", "Protected tiers require human approval.");
            }
            HumanContext = context == "human";
        }

        internal string Minimum { get; } = "approved";

        internal bool HumanContext { get; }
    }
}
