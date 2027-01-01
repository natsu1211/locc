namespace Locc.Tooling
{
    /// <summary>One authoring change, with an optional source diff for equivalent revisions.</summary>
    public sealed class StoreChange
    {
        internal StoreChange(string id, string key, string? locale = null, string? slot = null,
            string? before = null, string? after = null)
        {
            Id = id;
            Key = key;
            Locale = locale;
            Slot = slot;
            Before = before;
            After = after;
        }

        /// <summary>Stable ID of the affected message.</summary>
        public string Id { get; }

        /// <summary>Readable key after applying the change.</summary>
        public string Key { get; }

        /// <summary>Target translation language for a slot change.</summary>
        public string? Locale { get; }

        /// <summary>Affected current or candidate slot, if applicable.</summary>
        public string? Slot { get; }

        /// <summary>Previous source text or key when the operation provides a diff.</summary>
        public string? Before { get; }

        /// <summary>Proposed source text or key paired with the previous value.</summary>
        public string? After { get; }
    }
}
