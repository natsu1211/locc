using System.Text.Json.Nodes;

namespace Locc.Tooling
{
    /// <summary>A flat catalog body and the inputs whose use needs human judgment.</summary>
    public sealed class CompiledMessage
    {
        internal CompiledMessage(JsonObject body, string[] uncertainArguments)
        {
            Body = body;
            UncertainArguments = uncertainArguments;
        }

        /// <summary>Resolved text or pattern data ready for inclusion in a catalog.</summary>
        public JsonObject Body { get; }

        /// <summary>Required inputs whose meaning may be conveyed indirectly by some variants.</summary>
        public string[] UncertainArguments { get; }
    }
}
