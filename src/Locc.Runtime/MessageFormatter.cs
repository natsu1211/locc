using System;
using System.Collections.Generic;

namespace Locc
{
    /// <summary>Owns a single evaluation, including its recursion path and expansion budget.</summary>
    internal sealed class MessageFormatter
    {
        private readonly Catalog _catalog;
        private readonly Action<LocDiagnostic>? _diagnostic;
        private readonly HashSet<CatalogMessage> _path = new HashSet<CatalogMessage>();
        private int _remaining = Profile.MaxOutput;
        private bool _exhausted;

        internal MessageFormatter(Catalog catalog, Action<LocDiagnostic>? diagnostic)
        {
            _catalog = catalog;
            _diagnostic = diagnostic;
        }

        internal bool Render<TSink>(in LocText text, ref TSink sink) where TSink : ILocSink
        {
            if (_exhausted)
            {
                return false;
            }
            var message = _catalog.Find(text);
            if (message == null)
            {
                return Fail("E-KEY-MISSING", text.DisplayKey, ref sink);
            }
            if (_path.Count >= Profile.MaxReferenceDepth)
            {
                return Fail("E-REF-DEPTH", message.Key, ref sink);
            }
            if (!_path.Add(message))
            {
                return Fail("E-REF-CYCLE", message.Key, ref sink);
            }
            try
            {
                var error = Bind(message.Arguments, text.Args.Values, out var slots);
                if (error != null)
                {
                    return Fail(error, message.Key, ref sink);
                }
                if (message.Text != null)
                {
                    if (!Reserve(message.Text.Length + 1))
                    {
                        return Fail("E-LIMIT", message.Key, ref sink);
                    }
                    sink.Text(message.Text.AsSpan());
                    return true;
                }

                var locale = message.TextLocale ?? _catalog.Locale;
                CatalogPart[] parts;
                try
                {
                    parts = PatternSelector.Select(message, slots, locale);
                }
                catch (ArgumentException)
                {
                    return Fail("E-ARG-TYPE", message.Key, ref sink);
                }
                return RenderPattern(message.Key, parts, slots, locale, ref sink);
            }
            finally
            {
                _path.Remove(message);
            }
        }

        private bool Reserve(int cost)
        {
            if (cost > _remaining)
            {
                return false;
            }
            _remaining -= cost;
            return true;
        }

        private bool RenderPattern<TSink>(string key, CatalogPart[] parts, LocArg[] slots, string locale, ref TSink sink)
            where TSink : ILocSink
        {
            // Reserve the whole pattern before opening any tags. Nested references share the remaining budget.
            if (!Reserve(parts.Length + 1))
            {
                return Fail("E-LIMIT", key, ref sink);
            }
            foreach (var part in parts)
            {
                if (part.Text != null && !Reserve(part.Text.Length))
                {
                    return Fail("E-LIMIT", key, ref sink);
                }
                if (part.Operand != null && !Reserve(Cost(part.Operand, slots)))
                {
                    return Fail("E-LIMIT", key, ref sink);
                }
                if (part.Kind == "standalone" && part.Markup.Value != null && !Reserve(part.Markup.Value.Length + 2))
                {
                    return Fail("E-LIMIT", key, ref sink);
                }
            }

            var success = true;
            foreach (var part in parts)
            {
                switch (part.Kind)
                {
                    case "text":
                        sink.Text(part.Text.AsSpan());
                        break;
                    case "value":
                        success &= RenderValue(part.Operand!, slots, locale, ref sink);
                        break;
                    case "open":
                        sink.OpenTag(part.Markup);
                        break;
                    case "close":
                        sink.CloseTag(part.Markup);
                        break;
                    case "standalone":
                        sink.StandaloneTag(part.Markup);
                        break;
                }
            }
            return success;
        }

        private static int Cost(CatalogOperand operand, LocArg[] slots)
        {
            if (operand.Function == "integer")
            {
                return 32;
            }
            if (operand.Function == "game:message")
            {
                return 1;
            }
            return (operand.Literal ?? slots[operand.Slot].Text!).Length;
        }

        private bool RenderValue<TSink>(CatalogOperand operand, LocArg[] slots, string locale, ref TSink sink)
            where TSink : ILocSink
        {
            if (operand.Function == "game:message")
            {
                return Render(slots[operand.Slot].Message, ref sink);
            }
            string output;
            if (operand.Function == "integer")
            {
                var number = operand.Slot < 0 ? operand.Integer : slots[operand.Slot].Integer;
                output = IntegerFormatter.Format(number, operand, locale);
            }
            else
            {
                output = operand.Literal ?? slots[operand.Slot].Text!;
            }
            if (operand.Slot < 0)
            {
                sink.Text(output.AsSpan());
            }
            else
            {
                sink.ArgumentText(output.AsSpan());
            }
            return true;
        }

        private static string? Bind(CatalogArgument[] arguments, ReadOnlySpan<LocArg> inputs, out LocArg[] slots)
        {
            slots = arguments.Length == 0 ? Array.Empty<LocArg>() : new LocArg[arguments.Length];
            if (inputs.Length != arguments.Length)
            {
                return inputs.Length < arguments.Length ? "E-ARG-MISSING" : "E-ARG-UNKNOWN";
            }
            foreach (var input in inputs)
            {
                var index = 0;
                while (index < arguments.Length && arguments[index].Name != input.Name)
                {
                    index++;
                }
                if (index == arguments.Length || slots[index].Name != null)
                {
                    return "E-ARG-UNKNOWN";
                }
                var arg = arguments[index];
                if (arg.Type == "enum")
                {
                    if (input.Type != "string" || Array.IndexOf(arg.Values!, input.Text) < 0)
                    {
                        return "E-ARG-TYPE";
                    }
                }
                else if (arg.Type != input.Type)
                {
                    return "E-ARG-TYPE";
                }
                if (input.Text != null && input.Text.Length > Profile.MaxOutput)
                {
                    return "E-LIMIT";
                }
                if (input.Text != null && !CatalogRules.ValidText(input.Text))
                {
                    return "E-ARG-TYPE";
                }
                slots[index] = input;
            }
            return null;
        }

        private bool Fail<TSink>(string code, string key, ref TSink sink) where TSink : ILocSink
        {
            if (key.Length > Profile.MaxText)
            {
                key = "?";
                code = "E-LIMIT";
            }
            Report(code, key);
            if (Reserve(key.Length + 2))
            {
                sink.Text(("[" + key + "]").AsSpan());
            }
            else
            {
                Report("E-LIMIT", key);
                if (Reserve(3))
                {
                    sink.Text("[?]".AsSpan());
                }
                _exhausted = true;
            }
            // Already opened patterns have reserved their own output, including closing tags.
            _exhausted |= code == "E-LIMIT";
            return false;
        }

        private void Report(string code, string key)
        {
            if (_diagnostic != null && _catalog.FirstReport(code, key))
            {
                _diagnostic(new LocDiagnostic(code, key));
            }
        }
    }
}
