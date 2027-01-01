using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace Locc.Tooling
{
    /// <summary>Describes proposed or completed edits without exposing machine-local paths.</summary>
    public sealed class StoreResult
    {
        internal StoreResult(bool dryRun, IReadOnlyList<string> files, IReadOnlyList<StoreChange> changes)
        {
            DryRun = dryRun;
            Files = files;
            Changes = changes;
        }

        /// <summary>True for a preview that left the project untouched.</summary>
        public bool DryRun { get; }

        /// <summary>Distinct project-relative paths whose bytes change, in planned write order.</summary>
        public IReadOnlyList<string> Files { get; }

        /// <summary>Message-level impact reported by the operation.</summary>
        public IReadOnlyList<StoreChange> Changes { get; }

        /// <summary>The validated source snapshot produced by a source edit, including a preview.</summary>
        public JsonObject? Source { get; internal set; }

        internal EditToken? Written { get; set; }
    }
}
