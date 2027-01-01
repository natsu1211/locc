#if TOOLS
#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Godot;

namespace Locc.Gdt;

// One Inspector owns the temporary arguments and one catalog, independent of the game host.
internal sealed class LocPreview
{
    // A failed reload can outlive the old controls. Retain only compatible input values.
    internal sealed class State
    {
        internal State(MessageId id)
        {
            Id = id;
        }

        internal MessageId Id { get; }

        internal string Locale { get; set; } = "";

        internal Dictionary<(string Name, string Type), string> Values { get; } = new();
    }

    private readonly Label _text = LocControls.Text("", "LocPreview");
    private readonly OptionButton _locales = new() { Name = "LocLocale", AllowReselect = true };
    private readonly Button _retry;
    private readonly LocIndex.Message _message;
    private readonly Localizer _localizer;
    private readonly string _directory;
    private bool _loaded;

    internal LocPreview(VBoxContainer parent, LocControls controls, LocIndex index, LocIndex.Message message,
        string directory, State? previous)
    {
        _message = message;
        _directory = directory;
        Inputs = new State(new MessageId(Guid.Parse(message.Id))) { Locale = previous?.Locale ?? "" };
        _localizer = new Localizer(new GodotCatalogSource(directory));
        var row = new HBoxContainer();
        var heading = controls.Caption(() => LocUi.Preview, true);
        heading.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        row.AddChild(heading);
        row.AddChild(_locales);
        parent.AddChild(row);
        controls.Bind(() => _locales.TooltipText = LocUi.PreviewLanguage);
        var theme = EditorInterface.Singleton.GetEditorTheme();
        var fontSize = theme.GetFontSize("font_size", "Label");
        _text.AddThemeFontSizeOverride("font_size", fontSize + LocControls.Scale(2));
        var result = new PanelContainer();
        result.AddThemeStyleboxOverride("panel", LocControls.Surface(8));
        result.AddChild(_text);
        parent.AddChild(result);
        foreach (var argument in message.Args)
        {
            var value = InitialValue(argument, index, previous);
            AddArgument(parent, argument, value);
        }
        _retry = controls.Button("LocRetry", () => LocUi.Retry, Load);
        parent.AddChild(_retry);
        _locales.ItemSelected += _ => Load();
        Load();
    }

    internal State Inputs { get; }

    private string InitialValue(LocIndex.Argument argument, LocIndex index, State? previous)
    {
        if (previous != null && previous.Id.Equals(Inputs.Id) &&
            previous.Values.TryGetValue((argument.Name, argument.Type), out var value) &&
            (argument.Type != "enum" || Array.IndexOf(argument.Values, value) >= 0))
        {
            return value;
        }
        return argument.Type switch
        {
            "int" => "1",
            "enum" => argument.Values[0],
            "message" => Array.Find(index.Messages, item => item.Args.Length == 0)?.Key ?? "",
            _ => argument.Name
        };
    }

    private void AddArgument(VBoxContainer parent, LocIndex.Argument argument, string value)
    {
        var row = new HBoxContainer();
        var label = LocControls.Text(argument.Name);
        label.TooltipText = argument.Type;
        label.MouseFilter = Control.MouseFilterEnum.Pass;
        label.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        row.AddChild(label);
        var name = "LocArgument" + Inputs.Values.Count;
        var key = (argument.Name, argument.Type);
        Inputs.Values.Add(key, value);
        Control input;
        if (argument.Type == "enum")
        {
            var options = new OptionButton { FitToLongestItem = false, ClipText = true };
            foreach (var option in argument.Values)
            {
                options.AddItem(option);
            }
            options.Select(Array.IndexOf(argument.Values, value));
            options.ItemSelected += selected => Update(argument.Values[(int)selected]);
            input = options;
        }
        else
        {
            var edit = new LineEdit { Text = value };
            edit.TextChanged += Update;
            input = edit;
        }
        input.Name = name;
        input.TooltipText = argument.Type;
        input.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        row.AddChild(input);
        parent.AddChild(row);

        void Update(string text)
        {
            Inputs.Values[key] = text;
            Render();
        }
    }

    private void ReadLocales()
    {
        foreach (var path in Directory.GetDirectories(_directory).OrderBy(path => path, StringComparer.Ordinal))
        {
            var locale = Path.GetFileName(path);
            _locales.AddItem(locale);
            if (locale == Inputs.Locale)
            {
                _locales.Select(_locales.ItemCount - 1);
            }
        }
    }

    private void Load()
    {
        try
        {
            if (_locales.ItemCount == 0)
            {
                ReadLocales();
                if (_locales.ItemCount == 0)
                {
                    Unavailable("No preview catalogs. Generate catalogs and retry.");
                    return;
                }
            }
            Inputs.Locale = _locales.Text;
            // The Godot source returns a completed task. Preview never publishes to the game host.
            _localizer.LoadAsync(Inputs.Locale).GetAwaiter().GetResult();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CatalogException)
        {
            var reason = _locales.ItemCount == 0 ? "Cannot read preview catalogs." : $"Cannot preview {Inputs.Locale}.";
            Unavailable(LocControls.Diagnostic(reason + " " + error.Message));
            return;
        }
        _loaded = true;
        _locales.Disabled = false;
        _retry.Visible = false;
        Render();
    }

    private void Unavailable(string reason)
    {
        // The localizer retains its previous snapshot. Argument edits must not render it.
        _loaded = false;
        _locales.Disabled = _locales.ItemCount == 0;
        _retry.Visible = true;
        Show(reason, true);
    }

    private void Render()
    {
        if (!_loaded)
        {
            return;
        }
        var args = new LocArg[_message.Args.Length];
        for (var i = 0; i < args.Length; i++)
        {
            var argument = _message.Args[i];
            var name = argument.Name;
            var value = Inputs.Values[(name, argument.Type)];
            if (argument.Type == "int")
            {
                if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
                {
                    Show("Expected a signed integer for " + name, true);
                    return;
                }
                args[i] = new LocArg(name, number);
            }
            else if (argument.Type == "message")
            {
                args[i] = new LocArg(name, new LocText(value));
            }
            else
            {
                args[i] = new LocArg(name, value);
            }
        }
        var reference = new LocText(Inputs.Id, _message.Key, new LocArgs(args));
        if (!_localizer.TryFormat(reference, out var result))
        {
            Show($"Cannot format {_message.Key}. Check the arguments and catalogs.", true);
            return;
        }
        Show(result, false);
    }

    private void Show(string text, bool error)
    {
        _text.Text = text;
        if (error)
        {
            _text.AddThemeColorOverride("font_color", EditorInterface.Singleton.GetEditorTheme().GetColor("warning_color", "Editor"));
        }
        else
        {
            _text.RemoveThemeColorOverride("font_color");
        }
    }
}
#endif
