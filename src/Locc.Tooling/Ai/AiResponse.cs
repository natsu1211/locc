using System.Text.Json;

namespace Locc.Tooling
{
    /// <summary>Provider reply before parsing, alignment and MF2 validation.</summary>
    public sealed class AiResponse
    {
        /// <summary>Unknown usage or billing values can be omitted.</summary>
        public AiResponse(string content, int? inputTokens = null, int? outputTokens = null, decimal? costUsd = null)
        {
            Content = content;
            InputTokens = inputTokens;
            OutputTokens = outputTokens;
            CostUsd = costUsd;
        }

        /// <summary>JSON text returned by the model.</summary>
        public string Content { get; }

        /// <summary>Reported input tokens, if available.</summary>
        public int? InputTokens { get; }

        /// <summary>Reported generated tokens, if available.</summary>
        public int? OutputTokens { get; }

        /// <summary>Reported charge in US dollars, if available.</summary>
        public decimal? CostUsd { get; }

        // A partial breakdown cannot release the reservation, but can still disprove the budget.
        internal int MinimumOutputTokens { get; init; }

        internal static int? TokenCount(JsonElement? usage, string name)
        {
            if (usage is null or { ValueKind: JsonValueKind.Null }
                || usage.Value.Optional(name) is not { ValueKind: not JsonValueKind.Null } value)
            {
                return null;
            }
            var count = value.GetInt32();
            if (count < 0)
            {
                throw new ProjectError("E-AI-BUDGET", "Negative usage reported by the provider.");
            }
            return count;
        }
    }
}
