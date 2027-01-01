namespace Locc
{
    /// <summary>A validated tag with at most one static value. Closing tags have no value.</summary>
    public readonly struct LocMarkup
    {
        internal LocMarkup(string name, string? value)
        {
            Name = name;
            Value = value;
        }

        /// <summary>Qualified tag name from the game profile.</summary>
        public string Name { get; }

        /// <summary>Static option value, or null for a closing tag or a tag without options.</summary>
        public string? Value { get; }
    }
}
