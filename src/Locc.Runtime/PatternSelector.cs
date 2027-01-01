using System.Globalization;

namespace Locc
{
    internal static class PatternSelector
    {
        private readonly struct Preference
        {
            private readonly string _exact;
            private readonly string? _category;

            internal Preference(CatalogOperand operand, LocArg[] slots, string locale)
            {
                if (operand.Function == "string")
                {
                    var value = operand.Literal ?? slots[operand.Slot].Text!;
                    _exact = value.Normalize();
                    _category = null;
                    return;
                }
                var integer = operand.Slot < 0 ? operand.Integer : slots[operand.Slot].Integer;
                _exact = integer.ToString(CultureInfo.InvariantCulture);
                _category = operand.Select == "exact"
                    ? null
                    : CldrData.Category(locale, operand.Select == "ordinal", IntegerFormatter.Magnitude(integer));
            }

            internal int Rank(string? key)
            {
                if (key == null)
                {
                    return 0;
                }
                if (key == _exact)
                {
                    return 2;
                }
                return key == _category ? 1 : -1;
            }
        }

        internal static CatalogPart[] Select(CatalogMessage message, LocArg[] slots, string locale)
        {
            if (message.Parts != null)
            {
                return message.Parts;
            }

            var selectors = message.Selectors!;
            var preferences = new Preference[selectors.Length];
            for (var i = 0; i < selectors.Length; i++)
            {
                preferences[i] = new Preference(selectors[i], slots, locale);
            }

            CatalogVariant? best = null;
            foreach (var variant in message.Variants!)
            {
                if (Beats(variant, best, preferences))
                {
                    best = variant;
                }
            }
            // The reader guarantees an all-wildcard variant.
            return best!.Parts;
        }

        private static bool Beats(CatalogVariant candidate, CatalogVariant? best, Preference[] preferences)
        {
            var comparison = 0;
            for (var i = 0; i < preferences.Length; i++)
            {
                var rank = preferences[i].Rank(candidate.Keys[i]);
                if (rank < 0)
                {
                    return false;
                }
                // A later mismatch disqualifies even a candidate that won the first dimension.
                if (best != null && comparison == 0)
                {
                    comparison = rank - preferences[i].Rank(best.Keys[i]);
                }
            }
            return best == null || comparison > 0;
        }
    }
}
