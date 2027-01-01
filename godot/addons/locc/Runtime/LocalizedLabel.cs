#nullable enable

using System;
using Godot;

namespace Locc.Gdt;

/// <summary>Attach under a Label or RichTextLabel. The UUID persists across key renames.</summary>
[Tool]
public partial class LocalizedLabel : Node
{
    private LocHost? _host;
    private long _renderedPublication;
    private Control _target = null!;
    private LocText? _reference;
    private AutoTranslateModeEnum _originalMode;
    private Font? _originalFont;
    private string _fontSlot = "";

    /// <summary>Stable message identity. Leave empty for a code-only binding.</summary>
    [Export]
    public string MessageUuid { get; set; } = "";

    /// <summary>Display hint only. Refresh explicitly in the inspector after a rename.</summary>
    [Export]
    public string KeyHint { get; set; } = "";

    /// <summary>Fonts by catalog locale. Use each font's Fallbacks for missing glyphs.</summary>
    [Export]
    public Godot.Collections.Dictionary<string, Font> Fonts { get; set; } = new();

    /// <summary>Used for unmapped locales. Leave empty to restore the control's original font.</summary>
    [Export]
    public Font? DefaultFont { get; set; }

    /// <inheritdoc/>
    public override void _Notification(int what)
    {
        switch ((long)what)
        {
            case NotificationEnterTree:
            case NotificationEnabled:
            case NotificationUnpaused:
                if (!Engine.IsEditorHint() && _host == null && IsInsideTree() && CanProcess())
                {
                    Attach();
                }
                break;
            case NotificationExitTree:
            case NotificationDisabled:
            case NotificationPaused:
                Detach();
                break;
        }
    }

    private void Attach()
    {
        _target = GetParent<Control>();
        if (_target is not (Label or RichTextLabel))
        {
            throw new InvalidOperationException("Expected a Label or RichTextLabel parent.");
        }
        if (_reference == null && MessageUuid.Length != 0)
        {
            _reference = new LocText(new MessageId(Guid.Parse(MessageUuid)), KeyHint);
        }
        _fontSlot = _target is Label ? "font" : "normal_font";
        _originalFont = _target.HasThemeFontOverride(_fontSlot) ? _target.GetThemeFont(_fontSlot) : null;
        _originalMode = _target.AutoTranslateMode;
        _target.AutoTranslateMode = AutoTranslateModeEnum.Disabled;
        _host = GetNode<LocHost>("/root/LocHost");
        _host.Refreshed += OnRefreshed;
        Refresh();
    }

    private void Detach()
    {
        if (_host == null)
        {
            return;
        }
        _host.Refreshed -= OnRefreshed;
        _host = null;
        _target.AutoTranslateMode = _originalMode;
        ApplyFont(_originalFont);
        _target = null!;
        _originalFont = null;
    }

    /// <summary>Replaces the reference and its captured arguments, even when the node is detached.</summary>
    public void Bind(LocText text)
    {
        _reference = text;
        Refresh();
    }

    private void ApplyFont(Font? font)
    {
        if (font == null)
        {
            if (_target.HasThemeFontOverride(_fontSlot))
            {
                _target.RemoveThemeFontOverride(_fontSlot);
            }
        }
        else if (_target.GetThemeFont(_fontSlot) != font)
        {
            _target.AddThemeFontOverride(_fontSlot, font);
        }
    }

    private void OnRefreshed()
    {
        // Bind or Attach can render a publication before its deferred notification arrives.
        if (_host != null && _renderedPublication != _host.Publication)
        {
            Refresh();
        }
    }

    private void Refresh()
    {
        if (_host == null || !_host.Localizer.IsReady || _reference is not LocText text)
        {
            return;
        }
        _renderedPublication = _host.Publication;
        Fonts.TryGetValue(_host.Localizer.Locale, out var font);
        ApplyFont(font ?? DefaultFont ?? _originalFont);
        if (_target is Label label)
        {
            var value = _host.Localizer.Format(text);
            if (label.Text != value)
            {
                label.Text = value;
            }
        }
        else if (_target is RichTextLabel rich)
        {
            rich.Clear();
            var sink = new RichTextSink(rich);
            _host.Localizer.Format(text, ref sink);
        }
    }
}
