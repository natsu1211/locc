using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Locc.Tooling
{
    /// <summary>The last outcome for one requested message.</summary>
    public sealed class AiResult
    {
        internal AiResult(string key, string status, string? slot = null, IReadOnlyList<ReviewIssue>? issues = null)
        {
            Key = key;
            Status = status;
            Slot = slot;
            Issues = issues ?? Array.Empty<ReviewIssue>();
        }

        /// <summary>Current readable message name.</summary>
        public string Key { get; }

        /// <summary>Stable identity of the inspected message when a source check found issues.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Id { get; internal init; }

        /// <summary>Inspected source revision, without copying the source into the report.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Revision { get; internal init; }

        /// <summary>Inspected context fingerprint for detecting changes to local guidance.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Context { get; internal init; }

        /// <summary>Processing outcome, separate from approval status.</summary>
        public string Status { get; }

        /// <summary>Current or candidate when a slot was targeted.</summary>
        public string? Slot { get; }

        /// <summary>Lint or reviewer findings for this item.</summary>
        public IReadOnlyList<ReviewIssue> Issues { get; }
    }
}
