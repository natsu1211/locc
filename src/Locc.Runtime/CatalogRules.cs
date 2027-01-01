using System;

namespace Locc
{
    /// <summary>Scalar constraints shared by the catalog reader and compiler.</summary>
    internal static class CatalogRules
    {
        internal static bool ValidText(string text)
        {
            for (var i = 0; i < text.Length; i++)
            {
                if (char.IsSurrogatePair(text, i))
                {
                    i++;
                }
                else if (text[i] == '\0' || char.IsSurrogate(text[i]))
                {
                    return false;
                }
            }
            return true;
        }

        internal static bool ValidName(string name)
        {
            if (name.Length == 0 || name.Length > Profile.MaxText)
            {
                return false;
            }
            for (var i = 0; i < name.Length;)
            {
                var code = char.ConvertToUtf32(name, i);
                if (!NameCharacter(code, i == 0))
                {
                    return false;
                }
                i += code > 0xffff ? 2 : 1;
            }
            return true;
        }

        // The allowed ranges are defined by UTS #35-79 Part 9, independently of the host Unicode categories.
        internal static bool NameCharacter(int code, bool first)
        {
            if (!first && (code is >= '0' and <= '9' or '-' or '.'))
            {
                return true;
            }
            return code is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or '+' or '_'
                or >= 0xa1 and <= 0x61b or >= 0x61d and <= 0x167f or >= 0x1681 and <= 0x1fff
                or >= 0x200b and <= 0x200d or >= 0x2010 and <= 0x2027 or >= 0x2030 and <= 0x205e
                or >= 0x2060 and <= 0x2065 or >= 0x206a and <= 0x2fff or >= 0x3001 and <= 0xd7ff
                or >= 0xe000 and <= 0xfdcf or >= 0xfdf0 and <= 0xfffd
                || code >= 0x10000 && (code & 0xffff) <= 0xfffd;
        }

        internal static bool Category(string key)
        {
            return key is "zero" or "one" or "two" or "few" or "many" or "other";
        }

        // A valid numeric key need not equal any canonical int64 spelling. Never coerce it.
        internal static bool NumericKey(string key)
        {
            if (Category(key))
            {
                return true;
            }
            var index = key.Length > 0 && key[0] == '-' ? 1 : 0;
            if (index < key.Length && key[index] == '0')
            {
                index++;
            }
            else if (!Digits(key, ref index))
            {
                return false;
            }
            if (index < key.Length && key[index] == '.')
            {
                index++;
                if (!Digits(key, ref index))
                {
                    return false;
                }
            }
            if (index < key.Length && (key[index] == 'e' || key[index] == 'E'))
            {
                index++;
                if (index < key.Length && (key[index] == '+' || key[index] == '-'))
                {
                    index++;
                }
                if (!Digits(key, ref index))
                {
                    return false;
                }
            }
            return index == key.Length;
        }

        private static bool Digits(string text, ref int index)
        {
            var start = index;
            while (index < text.Length && text[index] >= '0' && text[index] <= '9')
            {
                index++;
            }
            return index != start;
        }
    }
}
