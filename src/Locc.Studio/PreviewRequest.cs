using System.Collections.Generic;

namespace Locc.Studio
{
    internal sealed class PreviewRequest
    {
        public required string Id { get; init; }

        public required string Locale { get; init; }

        public required string Text { get; init; }

        public Dictionary<string, string> Values { get; init; } = new();
    }
}
