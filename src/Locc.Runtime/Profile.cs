using System;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Locc.Tests")]
[assembly: InternalsVisibleTo("Locc.Tooling")]

namespace Locc
{
    internal static class Profile
    {
        internal const int MaxText = 65536;
        internal const int MaxDeclarations = 128;
        internal const int MaxOptions = 16;
        internal const int MaxParts = 1024;
        internal const int MaxSelectors = 8;
        internal const int MaxVariants = 256;
        internal const int MaxTags = 16;
        internal const int MaxArguments = 64;
        internal const int MaxMessages = 100000;
        internal const int MaxCatalogBytes = 64 * 1024 * 1024;
        internal const int MaxReferenceDepth = 16;
        internal const int MaxOutput = 1024 * 1024;

        internal static bool IsIntegerOption(string name, string value) => name switch
        {
            "select" => value is "plural" or "ordinal" or "exact",
            "signDisplay" => value is "auto" or "always" or "exceptZero" or "negative" or "never",
            "useGrouping" => value is "auto" or "always" or "never" or "min2",
            "minimumIntegerDigits" => value.Length is 1 or 2 && value[0] is >= '1' and <= '9'
                && (value.Length == 1 || value[1] is >= '0' and <= '9' && string.CompareOrdinal(value, "21") <= 0),
            _ => false
        };

        internal static bool IsToken(string value)
        {
            if (value.Length is 0 or > 64)
            {
                return false;
            }
            foreach (var c in value)
            {
                if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-'))
                {
                    return false;
                }
            }
            return true;
        }

        internal static bool IsKey(string value)
        {
            if (value.IndexOf('.') < 0)
            {
                return false;
            }
            foreach (var segment in value.Split('.'))
            {
                if (!IsToken(segment))
                {
                    return false;
                }
            }
            return true;
        }

        internal static bool ValidMarkup(string name, string kind, string? option, string? value)
        {
            if (kind == "close")
            {
                return (name is "game:color" or "game:em") && option == null && value == null;
            }
            return name switch
            {
                "game:br" => kind == "standalone" && option == null && value == null,
                "game:em" => kind == "open" && option == null && value == null,
                "game:icon" => kind == "standalone" && option == "name" && value != null && IsToken(value),
                "game:color" => kind == "open" && option == "value" && value is "rare" or "warn",
                _ => false
            };
        }
    }
}
