using System;

namespace Locc
{
    /// <summary>A named string, enum symbol, signed integer or nested message.</summary>
    public readonly struct LocArg
    {
        /// <summary>Supplies literal text or an enum symbol from the message contract.</summary>
        public LocArg(string name, string value)
            : this(name, "string", value ?? throw new ArgumentNullException(nameof(value)), 0, default)
        {
        }

        /// <summary>Supplies a signed integer for locale-aware selection or formatting.</summary>
        public LocArg(string name, long value)
            : this(name, "int", null, value, default)
        {
        }

        /// <summary>Supplies a nested reference evaluated against the same catalog as its parent.</summary>
        public LocArg(string name, LocText value)
            : this(name, "message", null, 0, value)
        {
        }

        private LocArg(string name, string type, string? text, long integer, LocText message)
        {
            Name = (name ?? throw new ArgumentNullException(nameof(name))).Normalize();
            Type = type;
            Text = text;
            Integer = integer;
            Message = message;
        }

        /// <summary>NFC name of the argument without the MF2 dollar sign.</summary>
        public string Name { get; }

        internal string Type { get; }

        internal string? Text { get; }

        internal long Integer { get; }

        internal LocText Message { get; }
    }
}
