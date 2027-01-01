using System;

namespace Locc
{
    /// <summary>Stable identity independent of message names and source files.</summary>
    public readonly struct MessageId : IEquatable<MessageId>
    {
        /// <summary>Wraps the UUID assigned to a source message.</summary>
        public MessageId(Guid value)
        {
            Value = value;
        }

        /// <summary>The original UUID.</summary>
        public Guid Value { get; }

        /// <inheritdoc/>
        public bool Equals(MessageId other) => Value == other.Value;

        /// <inheritdoc/>
        public override bool Equals(object? obj) => obj is MessageId other && Equals(other);

        /// <inheritdoc/>
        public override int GetHashCode() => Value.GetHashCode();

        /// <summary>Formats a lowercase UUID with hyphens for catalog and diagnostic use.</summary>
        public override string ToString() => Value.ToString("D");
    }
}
