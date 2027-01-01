using System.Collections.Generic;
using System.Linq;

namespace Locc.Tooling
{
    /// <summary>Validation and catalog bytes from the same immutable input snapshot.</summary>
    public sealed class BuildResult
    {
        internal BuildResult(List<Diagnostic> diagnostics, Dictionary<string, byte[]> catalogs,
            ProjectStatus status, ProjectSnapshot? snapshot = null)
        {
            Diagnostics = diagnostics.AsReadOnly();
            ValidatedCatalogs = catalogs;
            Snapshot = snapshot;
            Status = status;
        }

        internal ProjectSnapshot? Snapshot { get; }

        /// <summary>Per-locale and per-message decisions for the chosen build profile.</summary>
        public ProjectStatus Status { get; }

        internal IReadOnlyDictionary<string, byte[]> Artifacts { get; set; } = new Dictionary<string, byte[]>();

        /// <summary>Gets a detached file by its relative output path, including reports and accessors.</summary>
        public byte[] GetArtifact(string relativePath) => Artifacts[relativePath].ToArray();

        /// <summary>Errors and warnings, including findings in isolated candidate slots.</summary>
        public IReadOnlyList<Diagnostic> Diagnostics { get; }

        internal IReadOnlyDictionary<string, byte[]> ValidatedCatalogs { get; }

        /// <summary>Returns a detached copy. Mutable caller buffers cannot change a later publication.</summary>
        public IReadOnlyDictionary<string, byte[]> Catalogs =>
            ValidatedCatalogs.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray());

        /// <summary>True when validation produced no error-level diagnostic.</summary>
        public bool Success => Diagnostics.All(d => d.Severity != "error");
    }
}
