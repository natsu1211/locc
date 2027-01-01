using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace Locc.Tooling
{
    /// <summary>Per-message outcomes and metered usage for one explicit run.</summary>
    public sealed class AiReport
    {
        internal ConcurrentDictionary<string, AiResult> Items { get; } = new();

        internal ConcurrentQueue<Diagnostic> Findings { get; } = new();

        internal AiRunLog? Log { get; set; }

        /// <summary>Sanitized execution timeline. Offline plans have no activity.</summary>
        public AiActivity? Activity => Log?.Snapshot(true);

        /// <summary>Identifies the inputs used by a preview for a later conditional command.</summary>
        [JsonIgnore]
        public string? InputVersion { get; internal set; }

        /// <summary>False if the run was cancelled or had a failed operation.</summary>
        public bool Success => !Cancelled && Findings.All(d => d.Severity != "error");

        /// <summary>Completed batches remain on disk when cancellation is requested.</summary>
        public bool Cancelled { get; internal set; }

        /// <summary>Actual calls, including transport errors and unsuccessful replies.</summary>
        public int Calls { get; internal set; }

        /// <summary>Accepted cached replies that did not require a call.</summary>
        public int CacheHits { get; internal set; }

        /// <summary>Sum of known input usage.</summary>
        public long InputTokens { get; internal set; }

        /// <summary>Sum of known output usage.</summary>
        public long OutputTokens { get; internal set; }

        /// <summary>Sum of known charges, or null when no charge was supplied.</summary>
        public decimal? CostUsd { get; internal set; }

        /// <summary>Stable diagnostics that do not include raw provider replies.</summary>
        public IReadOnlyList<Diagnostic> Diagnostics => Findings.ToArray();

        /// <summary>Final results sorted by key regardless of completion order.</summary>
        public IReadOnlyList<AiResult> Results => Items.Values.OrderBy(item => item.Key, System.StringComparer.Ordinal).ToArray();
    }
}
