using System;
using System.Text;

namespace Locc
{
    internal sealed class PlainTextSink : ILocSink
    {
        private readonly StringBuilder _text = new StringBuilder();

        public void Text(ReadOnlySpan<char> value) => _text.Append(value);

        public void ArgumentText(ReadOnlySpan<char> value) => _text.Append(value);

        public void OpenTag(in LocMarkup markup)
        {
        }

        public void CloseTag(in LocMarkup markup)
        {
        }

        public void StandaloneTag(in LocMarkup markup)
        {
            if (markup.Name == "game:br")
            {
                _text.Append('\n');
            }
            else
            {
                _text.Append('[').Append(markup.Value).Append(']');
            }
        }

        public override string ToString() => _text.ToString();
    }
}
