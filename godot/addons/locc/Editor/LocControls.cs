#if TOOLS
#nullable enable

using System;
using System.Text.RegularExpressions;
using Godot;

namespace Locc.Gdt;

// Bind captions in place so changing language never resets temporary arguments or selection.
internal sealed class LocControls
{
    private Action? _translate;

    internal static int Scale(int pixels) => Mathf.RoundToInt(pixels * EditorInterface.Singleton.GetEditorScale());

    internal static Texture2D Icon(string name) => EditorInterface.Singleton.GetEditorTheme().GetIcon(name, "EditorIcons");

    internal static void Bold(Control control)
    {
        control.AddThemeFontOverride("font", EditorInterface.Singleton.GetEditorTheme().GetFont("bold", "EditorFonts"));
    }

    internal static StyleBoxFlat Accent(float opacity)
    {
        var color = EditorInterface.Singleton.GetEditorTheme().GetColor("accent_color", "Editor");
        var style = new StyleBoxFlat { BgColor = new Color(color, opacity), BorderColor = color };
        style.SetCornerRadiusAll(Scale(4));
        style.BorderWidthLeft = Scale(3);
        style.ContentMarginLeft = Scale(10);
        style.ContentMarginRight = Scale(10);
        return style;
    }

    internal static StyleBoxFlat Surface(int padding)
    {
        var theme = EditorInterface.Singleton.GetEditorTheme();
        var style = new StyleBoxFlat { BgColor = theme.GetColor("dark_color_2", "Editor") };
        style.SetCornerRadiusAll(Scale(4));
        style.SetContentMarginAll(Scale(padding));
        return style;
    }

    // Diagnostics can include input data, e.g. a malformed key hint from a manual scene edit.
    internal static string Diagnostic(string text)
    {
        return Regex.Replace(text, @"[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}", "…", RegexOptions.IgnoreCase);
    }

    internal static Label Text(string text, string name = "")
    {
        var label = new Label { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        if (name.Length > 0)
        {
            label.Name = name;
        }
        return label;
    }

    internal Label Caption(Func<string> text, bool heading = false)
    {
        var label = Text("");
        if (heading)
        {
            Bold(label);
        }
        Bind(() => label.Text = text());
        return label;
    }

    internal Button Button(string name, Func<string> text, Action action)
    {
        var button = new Button { Name = name };
        Bind(() => button.Text = text());
        button.Pressed += action;
        return button;
    }

    internal void Bind(Action translate)
    {
        _translate += translate;
        translate();
    }

    internal void Refresh() => _translate?.Invoke();
}
#endif
