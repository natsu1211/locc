using System;

namespace Locc
{
    /// <summary>A reusable message reference. A key hint on an ID reference is informational only.</summary>
    public readonly struct LocText
    {
        /// <summary>Creates a reference resolved by its current key at formatting time.</summary>
        public LocText(string key, LocArgs args = default)
        {
            Id = null;
            Key = key ?? throw new ArgumentNullException(nameof(key));
            Args = args;
        }

        /// <summary>Creates a stable reference resolved only by UUID, even when the hint is stale or absent.</summary>
        public LocText(MessageId id, string? keyHint = null, LocArgs args = default)
        {
            Id = id;
            Key = keyHint;
            Args = args;
        }

        /// <summary>Stable identity, or null for dynamic key lookup.</summary>
        public MessageId? Id { get; }

        /// <summary>The lookup key when <see cref="Id"/> is null, otherwise an optional hint for placeholders and diagnostics.</summary>
        public string? Key { get; }

        /// <summary>Values to evaluate each time the reference is rendered.</summary>
        public LocArgs Args { get; }

        // Engine components serialize a missing hint as an empty string.
        internal string DisplayKey => string.IsNullOrEmpty(Key) && Id is MessageId id ? id.ToString() : Key ?? "";
    }
}
