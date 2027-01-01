using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Locc.Tooling
{
    internal sealed class AiReply
    {
        private readonly Dictionary<int, JsonElement> _rows = new Dictionary<int, JsonElement>();

        internal AiReply(string content, IEnumerable<AiTarget> batch, AiReport report)
        {
            var expected = batch.Select(target => target.Number).ToHashSet();
            using var response = JsonDocument.Parse(content, new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 16 });
            var root = response.RootElement;
            root.Fields("items");
            foreach (var row in root.Field("items", JsonValueKind.Array).EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("n", out var number)
                    || number.ValueKind != JsonValueKind.Number || !number.TryGetInt32(out var n) || !expected.Contains(n))
                {
                    Unexpected = true;
                    continue;
                }
                if (!_rows.TryAdd(n, row.Clone()))
                {
                    // There is no safe first or last winner for an ambiguous item number.
                    _rows[n] = default;
                }
            }
            if (Unexpected)
            {
                report.Findings.Enqueue(new Diagnostic("W-AI-UNEXPECTED", "Ignored an unrecognized response number.", warning: true));
            }
        }

        internal bool Unexpected { get; }

        internal static string Unwrap(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                throw new JsonException();
            }
            text = text.Trim();
            const string Fence = "```";
            if (text.Length > 2 * Fence.Length && text.StartsWith(Fence, StringComparison.Ordinal) && text.EndsWith(Fence, StringComparison.Ordinal))
            {
                text = text[Fence.Length..^Fence.Length];
                text = (text.StartsWith("json", StringComparison.OrdinalIgnoreCase) ? text[4..] : text).Trim();
            }
            return text;
        }

        internal JsonElement Get(int number)
        {
            if (!_rows.TryGetValue(number, out var item) || item.ValueKind == JsonValueKind.Undefined)
            {
                throw new ProjectError("E-AI-RESULT", "Return exactly one result for the requested number.");
            }
            return item;
        }
    }
}
