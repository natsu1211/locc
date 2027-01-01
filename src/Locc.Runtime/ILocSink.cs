using System;

namespace Locc
{
    /// <summary>Only tag callbacks may affect presentation. Render text and argument values literally.</summary>
    public interface ILocSink
    {
        /// <summary>Appends a literal part or a diagnostic placeholder as plain text.</summary>
        void Text(ReadOnlySpan<char> value);

        /// <summary>Appends a formatted argument as plain text, including any markup-like characters.</summary>
        void ArgumentText(ReadOnlySpan<char> value);

        /// <summary>Opens a validated span. Its corresponding closing tag follows the contained parts.</summary>
        void OpenTag(in LocMarkup markup);

        /// <summary>Closes the most recently opened span.</summary>
        void CloseTag(in LocMarkup markup);

        /// <summary>Emits a validated standalone tag such as an icon or a line break.</summary>
        void StandaloneTag(in LocMarkup markup);
    }
}
