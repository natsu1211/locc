using System.Collections.Generic;
using System.Text;
using System.Text.Json.Nodes;

namespace Locc.Tooling
{
    /// <summary>Collects the visible static scalars of every reachable pattern, including fallback text.</summary>
    internal sealed class CharacterSet
    {
        private readonly HashSet<int> _values = new HashSet<int>();

        internal void Collect(JsonObject body, string locale)
        {
            if (body["text"] is JsonValue text)
            {
                Add(text.GetValue<string>());
                return;
            }
            foreach (var pattern in MarkupSync.Patterns(body))
            {
                foreach (var piece in pattern)
                {
                    if (piece is JsonValue literal)
                    {
                        Add(literal.GetValue<string>());
                    }
                    else if (piece!["fn"]?.GetValue<string>() == "integer")
                    {
                        Add("0123456789+-" + CldrData.Group(locale));
                    }
                    else if (piece["literal"] is JsonValue value)
                    {
                        Add(value.GetValue<string>());
                    }
                    else if (piece["markup"]?.GetValue<string>() == "game:icon")
                    {
                        Add("[" + piece["options"]!["name"]!.GetValue<string>() + "]");
                    }
                }
            }
        }

        private void Add(string text)
        {
            foreach (var rune in text.EnumerateRunes())
            {
                if (!Rune.IsControl(rune))
                {
                    _values.Add(rune.Value);
                }
            }
        }

        internal byte[] Encode()
        {
            var result = new StringBuilder();
            foreach (var scalar in new SortedSet<int>(_values))
            {
                result.Append(char.ConvertFromUtf32(scalar));
            }
            return Encoding.UTF8.GetBytes(result.ToString());
        }
    }
}
