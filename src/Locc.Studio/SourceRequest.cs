using System.Globalization;
using System.Text.Json.Nodes;

namespace Locc.Studio
{
    internal sealed class SourceRequest
    {
        public required string? Edit { get; init; }

        public required string Key { get; init; }

        public required string Text { get; init; }

        public required string Desc { get; init; }

        public required JsonObject Args { get; init; }

        // JavaScript numbers cannot represent all int64 values. Keep examples as text until submission.
        internal bool DecodeExamples()
        {
            foreach (var (_, argument) in Args)
            {
                if (argument is not JsonObject arg || arg["type"]?.ToString() != "int" || arg["examples"] is not JsonArray examples)
                {
                    continue;
                }
                for (var i = 0; i < examples.Count; i++)
                {
                    if (examples[i] is not JsonValue example || !example.TryGetValue<string>(out var text) ||
                        !long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
                    {
                        return false;
                    }
                    examples[i] = number;
                }
            }
            return true;
        }

        internal static JsonObject EncodeExamples(JsonNode? arguments)
        {
            var args = arguments?.DeepClone().AsObject() ?? new JsonObject();
            foreach (var (_, arg) in args)
            {
                if (arg!["type"]!.ToString() == "int" && arg["examples"] is JsonArray examples)
                {
                    for (var i = 0; i < examples.Count; i++)
                    {
                        examples[i] = examples[i]!.ToJsonString();
                    }
                }
            }
            return args;
        }
    }
}
