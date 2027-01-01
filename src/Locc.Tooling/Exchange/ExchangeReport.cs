using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace Locc.Tooling
{
    /// <summary>Outcome of an import or preview. Successful rows survive unrelated conflicts.</summary>
    public sealed class ExchangeReport
    {
        internal ExchangeReport(string? locale, IReadOnlyList<StoreChange> changes, int unchanged, List<Diagnostic> diagnostics)
        {
            Locale = locale;
            Changed = changes.Count;
            Candidates = changes.Count(change => change.Slot == "candidate");
            Keys = changes.Take(6).Select(change => change.Key).ToArray();
            Unchanged = unchanged;
            Diagnostics = diagnostics.AsReadOnly();
        }

        /// <summary>Validated target language, if the workbook identifies one.</summary>
        public string? Locale { get; }

        /// <summary>Number of changed rows routed to a candidate to preserve the current text.</summary>
        public int Candidates { get; }

        /// <summary>Up to six changed keys in workbook order.</summary>
        public IReadOnlyList<string> Keys { get; }

        /// <summary>Identifies the inputs used by a preview for a later conditional command.</summary>
        [JsonIgnore]
        public string? InputVersion { get; internal set; }

        /// <summary>Number of drafts written, or proposed during a dry run.</summary>
        public int Changed { get; }

        /// <summary>Number of blank, unedited or already applied rows.</summary>
        public int Unchanged { get; }

        /// <summary>Workbook and row errors, including conflicts and MF2 diagnostics.</summary>
        public IReadOnlyList<Diagnostic> Diagnostics { get; }

        /// <summary>True when no row or workbook failed validation.</summary>
        public bool Success => Diagnostics.Count == 0;
    }
}
