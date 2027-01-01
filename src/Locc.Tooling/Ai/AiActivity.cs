using System;

namespace Locc.Tooling
{
    /// <summary>Point-in-time progress for one AI run. Counts refer to messages, not provider calls.</summary>
    public sealed record AiActivity
    {
        /// <summary>Local run report identifier, independent of any provider session.</summary>
        public required string Id { get; init; }

        /// <summary>Requested operation.</summary>
        public required string Operation { get; init; }

        /// <summary>Target locale or the empty string for source inspection.</summary>
        public required string Locale { get; init; }

        /// <summary>Display-safe provider identifier.</summary>
        public required string Provider { get; init; }

        /// <summary>Time the run was accepted.</summary>
        public required DateTimeOffset StartedAt { get; init; }

        /// <summary>Time the run finished or stopped.</summary>
        public DateTimeOffset? EndedAt { get; init; }

        /// <summary>Run state, independent of human translation approval.</summary>
        public required string Status { get; init; }

        /// <summary>Number of eligible messages.</summary>
        public int Total { get; init; }

        /// <summary>Number of messages with a final outcome, including failures.</summary>
        public int Completed { get; init; }

        /// <summary>Number of messages that failed processing.</summary>
        public int Failed { get; init; }

        /// <summary>Provider dispatches, including unsuccessful attempts.</summary>
        public int Calls { get; init; }

        /// <summary>Responses read from the validated cache.</summary>
        public int CacheHits { get; init; }

        /// <summary>Reported input usage.</summary>
        public long InputTokens { get; init; }

        /// <summary>Reported output usage.</summary>
        public long OutputTokens { get; init; }

        /// <summary>Reported cost, when supplied by the provider.</summary>
        public decimal? CostUsd { get; init; }

        /// <summary>Number of older events not retained in the bounded log.</summary>
        public int Omitted { get; init; }

        /// <summary>Chronological events. Summary polls omit this field.</summary>
        public AiLogEntry[]? Events { get; init; }
    }
}
