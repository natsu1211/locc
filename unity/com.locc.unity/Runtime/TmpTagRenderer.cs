using System;
using System.Text;

namespace Locc.Uni
{
    /// <summary>Only semantic tags emit TMP controls. Both kinds of text use the same escaping.</summary>
    internal sealed class TmpTagRenderer : ILocSink
    {
        private readonly StringBuilder _output = new StringBuilder();

        public void Text(ReadOnlySpan<char> value) => AppendLiteral(value);

        public void ArgumentText(ReadOnlySpan<char> value) => AppendLiteral(value);

        public void OpenTag(in LocMarkup markup)
        {
            if (markup.Name == "game:em")
            {
                _output.Append("<b>");
            }
            else
            {
                _output.Append(markup.Value == "rare" ? "<color=#438ADE>" : "<color=#DB542D>");
            }
        }

        public void CloseTag(in LocMarkup markup)
        {
            _output.Append(markup.Name == "game:em" ? "</b>" : "</color>");
        }

        public void StandaloneTag(in LocMarkup markup)
        {
            if (markup.Name == "game:br")
            {
                _output.Append('\n');
            }
            else
            {
                _output.Append('[').Append(markup.Value).Append(']');
            }
        }

        public override string ToString() => _output.ToString();

        private void AppendLiteral(ReadOnlySpan<char> value)
        {
            // Isolate initiators individually: wrapping an entire string permits an injected closing tag.
            // TMP decodes Unicode backslash escapes even when parseCtrlCharacters is false.
            foreach (var c in value)
            {
                if (c == '<' || c == '\\')
                {
                    _output.Append("<noparse>").Append(c).Append("</noparse>");
                }
                else
                {
                    _output.Append(c);
                }
            }
        }
    }
}
