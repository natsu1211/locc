namespace Locc.Tooling
{
    /// <summary>The call contract of one input. Usage describes what the translated message must convey.</summary>
    public sealed class Argument
    {
        /// <summary>Declares a named MF2 input and the information each translation should preserve.</summary>
        public Argument(string name, string type, string usage = "required", string[]? values = null)
        {
            Name = name;
            Type = type;
            Usage = usage;
            Values = values;
        }

        /// <summary>Author-supplied variable name without the dollar sign.</summary>
        public string Name { get; }

        /// <summary>Expected caller value type, such as int, string, enum or message.</summary>
        public string Type { get; }

        /// <summary>Information requirement for translations. All callers still supply the argument.</summary>
        public string Usage { get; }

        /// <summary>Allowed symbols for an enum, otherwise null.</summary>
        public string[]? Values { get; }

        /// <summary>Optional guidance for translators, included in the context fingerprint.</summary>
        public string? Desc { get; internal init; }

        /// <summary>Author-provided examples in their original order, detached from the input document.</summary>
        public System.Text.Json.JsonElement? Examples { get; internal init; }
    }
}
