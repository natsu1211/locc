using System;
using Godot;

namespace Locc.Gdt;

/// <summary>AddText bypasses the BBCode parser, including for literal closing tags in a player's name.</summary>
internal readonly struct RichTextSink : ILocSink
{
    private readonly RichTextLabel _target;

    internal RichTextSink(RichTextLabel target)
    {
        _target = target;
    }

    public void Text(ReadOnlySpan<char> value) => _target.AddText(value.ToString());

    public void ArgumentText(ReadOnlySpan<char> value) => _target.AddText(value.ToString());

    public void OpenTag(in LocMarkup markup)
    {
        if (markup.Name == "game:em")
        {
            _target.PushBold();
        }
        else
        {
            _target.PushColor(markup.Value == "rare" ? new Color("438ade") : new Color("db542d"));
        }
    }

    public void CloseTag(in LocMarkup markup) => _target.Pop();

    public void StandaloneTag(in LocMarkup markup)
    {
        _target.AddText(markup.Name == "game:br" ? "\n" : "[" + markup.Value + "]");
    }
}
