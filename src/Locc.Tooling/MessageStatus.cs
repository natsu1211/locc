namespace Locc.Tooling
{
    /// <summary>The result for a single message in a requested locale, including its actual text language.</summary>
    public sealed class MessageStatus
    {
        internal MessageStatus(Definition definition, string locale)
        {
            Id = definition.Id;
            Key = definition.Key;
            Locale = locale;
            SourceLocale = definition.Locale;
            Tier = definition.Tier;
            Rev = definition.Revision;
            Ctx = definition.Context;
        }

        /// <summary>Stable identity of the definition.</summary>
        public string Id { get; }

        /// <summary>Current fully qualified name of the message.</summary>
        public string Key { get; }

        /// <summary>Requested catalog locale.</summary>
        public string Locale { get; }

        /// <summary>Effective source language after applying message, file and project defaults.</summary>
        public string SourceLocale { get; }

        /// <summary>Release policy tier inherited by this message.</summary>
        public string Tier { get; }

        /// <summary>Current hard revision of the source.</summary>
        public string Rev { get; }

        /// <summary>Current local context fingerprint.</summary>
        public string Ctx { get; }

        /// <summary>Validation results for the current translation when present.</summary>
        public SlotStatus? Current { get; internal set; }

        /// <summary>Independent validation results for the optional proposal.</summary>
        public SlotStatus? Candidate { get; internal set; }

        /// <summary>Selection for this profile, one of source, current, candidate, fallback or missing.</summary>
        public string Selected { get; internal set; } = "missing";

        /// <summary>Language whose text and integer rules will be used, or null when unavailable.</summary>
        public string? TextLocale { get; internal set; }
    }
}
