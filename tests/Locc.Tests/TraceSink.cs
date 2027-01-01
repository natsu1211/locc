using System;
using System.Collections.Generic;

namespace Locc.Tests
{
    internal sealed class TraceSink : ILocSink
    {
        internal List<string> Parts { get; } = new List<string>();

        internal Action? OnText { get; set; }

        public void Text(ReadOnlySpan<char> value)
        {
            Parts.Add("text:" + value.ToString());
            OnText?.Invoke();
        }

        public void ArgumentText(ReadOnlySpan<char> value) => Parts.Add("arg:" + value.ToString());

        public void OpenTag(in LocMarkup markup) => Parts.Add("open:" + markup.Name);

        public void CloseTag(in LocMarkup markup) => Parts.Add("close:" + markup.Name);

        public void StandaloneTag(in LocMarkup markup)
        {
            Parts.Add("single:" + markup.Name + (markup.Value == null ? "" : "=" + markup.Value));
        }
    }
}
