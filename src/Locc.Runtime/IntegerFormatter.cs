using System.Globalization;
using System.Text;

namespace Locc
{
    internal static class IntegerFormatter
    {
        // The positive magnitude of long.MinValue is outside the signed range.
        internal static ulong Magnitude(long number)
        {
            return number < 0 ? (ulong)(-(number + 1)) + 1 : (ulong)number;
        }

        internal static string Format(long number, CatalogOperand options, string locale)
        {
            var digits = Magnitude(number).ToString(CultureInfo.InvariantCulture);
            if (options.MinimumDigits > digits.Length)
            {
                digits = digits.PadLeft(options.MinimumDigits, '0');
            }

            var minimum = options.Grouping switch
            {
                "min2" => 2,
                "always" => 1,
                _ => CldrData.MinimumGroupingDigits
            };
            var group = options.Grouping != "never" && digits.Length >= CldrData.GroupSize + minimum;
            var output = new StringBuilder();
            if (number < 0 && options.Sign != "never")
            {
                output.Append('-');
            }
            else if (number >= 0 && (options.Sign == "always" || options.Sign == "exceptZero" && number != 0))
            {
                output.Append('+');
            }
            for (var i = 0; i < digits.Length; i++)
            {
                if (group && i != 0 && (digits.Length - i) % CldrData.GroupSize == 0)
                {
                    output.Append(CldrData.Group(locale));
                }
                output.Append(digits[i]);
            }
            return output.ToString();
        }
    }
}
