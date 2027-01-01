using System;
using System.Collections.Generic;

namespace Locc
{
    /// <summary>The reader is the only writer. Publication makes both indexes visible together.</summary>
    internal sealed class Catalog
    {
        private readonly Dictionary<MessageId, CatalogMessage> _byId;
        private readonly Dictionary<string, CatalogMessage> _byKey;
        private readonly HashSet<(string Code, string Key)> _reported = new HashSet<(string, string)>();

        internal Catalog(string locale, Dictionary<MessageId, CatalogMessage> byId, Dictionary<string, CatalogMessage> byKey)
        {
            Locale = locale;
            _byId = byId;
            _byKey = byKey;
        }

        internal string Locale { get; }

        internal CatalogMessage? Find(in LocText text)
        {
            if (text.Id is MessageId id)
            {
                return _byId.TryGetValue(id, out var found) ? found : null;
            }
            return text.Key != null && _byKey.TryGetValue(text.Key, out var message) ? message : null;
        }

        internal bool FirstReport(string code, string key)
        {
            lock (_reported)
            {
                return _reported.Add((code, key));
            }
        }
    }

    internal sealed class CatalogMessage
    {
        internal string Key = "";
        internal string? TextLocale;
        internal string? Text;
        internal CatalogArgument[] Arguments = Array.Empty<CatalogArgument>();
        internal CatalogPart[]? Parts;
        internal CatalogOperand[]? Selectors;
        internal CatalogVariant[]? Variants;
    }

    internal sealed class CatalogArgument
    {
        internal string Name = "";
        internal string Type = "";
        internal string[]? Values;
    }

    internal sealed class CatalogVariant
    {
        internal string?[] Keys = Array.Empty<string>();
        internal CatalogPart[] Parts = Array.Empty<CatalogPart>();
    }

    internal sealed class CatalogOperand
    {
        internal int Slot = -1;
        internal string? Literal;
        internal long Integer;
        internal string Function = "";
        internal string Select = "plural";
        internal string Grouping = "auto";
        internal string Sign = "auto";
        internal int MinimumDigits;
    }

    internal readonly struct CatalogPart
    {
        internal CatalogPart(string kind, string? text = null, CatalogOperand? operand = null, LocMarkup markup = default)
        {
            Kind = kind;
            Text = text;
            Operand = operand;
            Markup = markup;
        }

        internal readonly string Kind;
        internal readonly string? Text;
        internal readonly CatalogOperand? Operand;
        internal readonly LocMarkup Markup;
    }
}
