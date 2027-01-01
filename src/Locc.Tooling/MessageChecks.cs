using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

namespace Locc.Tooling
{
    /// <summary>Checks visible content without mistaking syntax, UUIDs or option names for words.</summary>
    internal static class MessageChecks
    {
        internal static void ValidateTranslation(Definition definition, Translation slot, JsonObject source, JsonObject body,
            IReadOnlyList<GlossaryTerm> terms, Action<string, string> warn)
        {
            if (definition.Text == slot.Text && slot.Text.Length != 0)
            {
                warn("W-UNTRANSLATED", "Translation is identical to the current source.");
            }
            if (source["variants"] == null && body["variants"] == null)
            {
                var original = Patterns(source, definition.Locale).Single();
                var translated = Patterns(body, slot.Locale).Single();
                if (Padded(original, true) != Padded(translated, true) || Padded(original, false) != Padded(translated, false))
                {
                    warn("W-SPACE", "Leading or trailing whitespace changed.");
                }
                if (Ending(original) != 0 && Ending(original) != Ending(translated))
                {
                    warn("W-PUNCT", "Review the terminal punctuation.");
                }
                if (!Numbers(original).SequenceEqual(Numbers(translated)))
                {
                    warn("W-NUMBER", "Review the literal numbers.");
                }
            }
            foreach (var term in terms)
            {
                if (!term.Applies(definition.Key, slot.Locale)
                    || !Patterns(source, definition.Locale).Any(text => text.Contains(term.Source, StringComparison.Ordinal))
                    || Patterns(body, slot.Locale).All(term.Matches))
                {
                    continue;
                }
                if (term.Strict)
                {
                    throw new CompileError("E-TERM-STRICT", 0, $"Missing protected identifier '{term.Source}'.");
                }
                warn("W-TERM", $"Review the translation of '{term.Source}'.");
            }
        }

        internal static bool ExceedsLimit(Definition definition, JsonObject body, string locale)
        {
            if (definition.MaxChars == null && definition.MaxLines == null)
            {
                return false;
            }
            return Patterns(body, locale).Any(text =>
                text.EnumerateRunes().Count() > definition.MaxChars || text.ReplaceLineEndings("\n").Count(c => c == '\n') + 1 > definition.MaxLines);
        }

        private static bool Padded(string value, bool start)
        {
            return value.Length > 0 && char.IsWhiteSpace(start ? value[0] : value[^1]);
        }

        private static int Ending(string text)
        {
            var trimmed = text.AsSpan().TrimEnd();
            if (trimmed.IsEmpty)
            {
                return 0;
            }
            return trimmed[^1] switch
            {
                '.' or '。' => 1,
                '?' or '？' => 2,
                '!' or '！' => 3,
                _ => 0
            };
        }

        private static IEnumerable<string> Numbers(string text)
        {
            var start = -1;
            for (var i = 0; i <= text.Length; i++)
            {
                if (i < text.Length && char.IsAsciiDigit(text[i]))
                {
                    if (start < 0)
                    {
                        start = i;
                    }
                }
                else if (start >= 0)
                {
                    yield return text[start..i];
                    start = -1;
                }
            }
        }

        private static string VisibleValue(JsonNode part, string locale)
        {
            if (part["literal"] is not JsonNode literal)
            {
                return "\ufffc";
            }
            var value = literal.GetValue<string>();
            if (part["fn"]!.GetValue<string>() != "integer")
            {
                return value;
            }
            var options = new CatalogOperand
            {
                Grouping = part["useGrouping"]?.GetValue<string>() ?? "auto",
                Sign = part["signDisplay"]?.GetValue<string>() ?? "auto",
                MinimumDigits = int.Parse(part["minimumIntegerDigits"]?.GetValue<string>() ?? "1", CultureInfo.InvariantCulture)
            };
            return IntegerFormatter.Format(long.Parse(value, CultureInfo.InvariantCulture), options, locale);
        }

        private static IEnumerable<string> Patterns(JsonObject body, string locale)
        {
            if (body["text"] is JsonNode text)
            {
                yield return text.GetValue<string>();
                yield break;
            }
            foreach (var parts in MarkupSync.Patterns(body))
            {
                var result = new StringBuilder();
                foreach (var part in parts)
                {
                    if (part is JsonValue literal)
                    {
                        result.Append(literal.GetValue<string>());
                    }
                    else if (part!["fn"] != null)
                    {
                        result.Append(VisibleValue(part, locale));
                    }
                    else if (part["kind"]!.GetValue<string>() == "standalone")
                    {
                        result.Append(part["markup"]!.GetValue<string>() == "game:br" ? '\n' : '\ufffc');
                    }
                }
                yield return result.ToString();
            }
        }
    }
}
