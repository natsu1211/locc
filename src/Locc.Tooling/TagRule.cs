namespace Locc.Tooling
{
    /// <summary>The allowed shape, translation policy and optional value list for a semantic tag.</summary>
    public sealed class TagRule
    {
        /// <summary>Declares how this tag and its values are checked across translations.</summary>
        public TagRule(string kind, string sync, string[]? values = null)
        {
            Kind = kind;
            Sync = sync;
            Values = values;
        }

        /// <summary>Tag structure, either span or standalone.</summary>
        public string Kind { get; }

        /// <summary>Comparison mode for source and translated patterns.</summary>
        public string Sync { get; }

        /// <summary>Allowed static option values, or null when the profile alone restricts the tag.</summary>
        public string[]? Values { get; }
    }
}
