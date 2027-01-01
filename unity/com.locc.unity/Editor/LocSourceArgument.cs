#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Locc.Uni
{
    [Serializable]
    internal sealed class LocSourceArgument
    {
        internal static readonly string[] Types = { "string", "int", "enum", "message" };
        internal static readonly string[] Usages = { "required", "optional", "selector" };

        public string Name = "";
        public string Type = "string";
        public string Usage = "required";
        public string Description = "";
        public List<string> Values = new List<string>();
        public List<string> Examples = new List<string>();

        internal bool Matches(LocSourceArgument other)
        {
            return Name == other.Name && Type == other.Type && Usage == other.Usage && Description == other.Description &&
                (Type != "enum" || Values.SequenceEqual(other.Values)) && Examples.SequenceEqual(other.Examples);
        }
    }
}
