using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace Locc.Tooling
{
    /// <summary>Describes a validated JSON import or its read-only preview.</summary>
    public sealed class JsonImportReport
    {
        internal JsonImportReport(string ns, string? locale, int count, StoreResult result, string? version)
        {
            Namespace = ns;
            Locale = locale;
            Changed = result.Changes.Count;
            Unchanged = count - Changed;
            Files = result.Files;
            Keys = result.Changes.Take(6).Select(change => change.Key).ToArray();
            InputVersion = version;
        }

        /// <summary>Namespace declared by the input document.</summary>
        public string Namespace { get; }

        /// <summary>Target language for translations, or null for source definitions.</summary>
        public string? Locale { get; }

        /// <summary>Number of messages that receive new data.</summary>
        public int Changed { get; }

        /// <summary>Number of messages that are already present.</summary>
        public int Unchanged { get; }

        /// <summary>Project-relative paths affected by this import.</summary>
        public IReadOnlyList<string> Files { get; }

        /// <summary>Up to six affected keys for a compact preview.</summary>
        public IReadOnlyList<string> Keys { get; }

        /// <summary>Project version used to bind a delayed confirmation to a preview.</summary>
        [JsonIgnore]
        public string? InputVersion { get; }
    }
}
