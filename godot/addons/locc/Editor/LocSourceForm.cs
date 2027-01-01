#if TOOLS
#nullable enable

using System;
using System.Collections.Generic;
using Godot;

namespace Locc.Gdt;

// TextChanged only touches the draft. Rebuild the parameter cards on structural changes.
internal sealed class LocSourceForm
{
    private readonly LocSourceDraft _draft;
    private readonly Action _changed;
    private readonly bool _editable;
    private readonly VBoxContainer _arguments = new();
    private readonly TextEdit _text;

    internal LocSourceForm(LocSourceDraft draft, string locale, bool editable, Action changed)
    {
        _draft = draft;
        _changed = changed;
        _editable = editable;
        View.AddThemeConstantOverride("separation", LocControls.Scale(4));
        View.AddChild(Title(LocUi.TextKey));
        View.AddChild(Line("LocSourceKey", draft.Key, value => draft.Key = value));
        View.AddChild(Title(locale.Length == 0 ? LocUi.SourceText : LocUi.SourceText + " · " + locale));
        _text = Area("LocSourceText", draft.Text, 80, value => draft.Text = value);
        View.AddChild(_text);
        View.AddChild(Title(LocUi.Description));
        View.AddChild(Area("LocSourceDesc", draft.Description, 40, value => draft.Description = value));
        View.AddChild(_arguments);
        Arguments();
    }

    internal VBoxContainer View { get; } = new() { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };

    internal void Locate(int line, int column)
    {
        _text.GrabFocus();
        _text.SetCaretLine(line - 1);
        // MF2 diagnostics count UTF-16 units. Godot positions count Unicode scalars.
        var content = _text.GetLine(_text.GetCaretLine());
        var offset = 0;
        foreach (var scalar in content.AsSpan(0, Math.Min(column - 1, content.Length)).EnumerateRunes())
        {
            offset++;
        }
        _text.SetCaretColumn(offset);
        _text.CenterViewportToCaret();
    }

    internal static Label Title(string text)
    {
        var label = LocControls.Text(text);
        LocControls.Bold(label);
        label.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        return label;
    }

    private LineEdit Line(string name, string value, Action<string> update)
    {
        var field = new LineEdit
        {
            Name = name,
            Text = value,
            Editable = _editable,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        field.TextChanged += text =>
        {
            update(text);
            _changed();
        };
        return field;
    }

    private TextEdit Area(string name, string value, int height, Action<string> update)
    {
        var area = new TextEdit
        {
            Name = name,
            Text = value,
            Editable = _editable,
            WrapMode = TextEdit.LineWrappingMode.Boundary,
            CustomMinimumSize = new Vector2(0, LocControls.Scale(height)),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        area.TextChanged += () =>
        {
            update(area.Text);
            _changed();
        };
        return area;
    }

    private void Arguments()
    {
        foreach (var child in _arguments.GetChildren())
        {
            _arguments.RemoveChild(child);
            child.QueueFree();
        }
        _arguments.AddThemeConstantOverride("separation", LocControls.Scale(8));
        var header = new HBoxContainer();
        header.AddChild(Title(LocUi.Parameters + "   " + _draft.Arguments.Count));
        header.AddChild(ActionButton("LocAddParameter", "+ " + LocUi.AddParameter, () => _draft.Arguments.Add(new LocSourceArgument())));
        _arguments.AddChild(header);
        for (var i = 0; i < _draft.Arguments.Count; i++)
        {
            Argument(_draft.Arguments[i], i);
        }
    }

    private void Argument(LocSourceArgument argument, int index)
    {
        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride("panel", LocControls.Surface(9));
        _arguments.AddChild(panel);
        var card = new VBoxContainer();
        panel.AddChild(card);
        var row = new HBoxContainer();
        card.AddChild(row);
        Column(row, LocUi.ParameterName, Line("LocParamName" + index, argument.Name, text => argument.Name = text), 1.6f);
        var type = Choice("LocParamType" + index, LocSourceArgument.Types, argument.Type);
        type.ItemSelected += selected =>
        {
            argument.Type = LocSourceArgument.Types[selected];
            Arguments();
            _changed();
        };
        Column(row, LocUi.ParameterType, type);
        var usage = Choice("LocParamUsage" + index, LocSourceArgument.Usages, argument.Usage);
        usage.ItemSelected += selected =>
        {
            argument.Usage = LocSourceArgument.Usages[selected];
            _changed();
        };
        Column(row, LocUi.ParameterUsage, usage);
        var remove = ActionButton("LocRemoveParameter" + index, "×", () => _draft.Arguments.RemoveAt(index));
        remove.SizeFlagsVertical = Control.SizeFlags.ShrinkEnd;
        row.AddChild(remove);
        card.AddChild(LocControls.Text(LocUi.Description));
        card.AddChild(Area("LocParamDesc" + index, argument.Description, 36, text => argument.Description = text));
        if (argument.Type == "enum")
        {
            ListFields(card, LocUi.EnumValues, "Value", argument.Values, index);
        }
        ListFields(card, LocUi.Examples, "Example", argument.Examples, index);
    }

    private static void Column(HBoxContainer row, string label, Control field, float weight = 1f)
    {
        var column = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = weight
        };
        column.AddChild(LocControls.Text(label));
        column.AddChild(field);
        row.AddChild(column);
    }

    private OptionButton Choice(string name, string[] values, string selected)
    {
        var field = new OptionButton { Name = name, Disabled = !_editable, FitToLongestItem = false, ClipText = true };
        foreach (var option in values)
        {
            field.AddItem(option);
        }
        field.Select(Array.IndexOf(values, selected));
        return field;
    }

    private void ListFields(VBoxContainer card, string title, string kind, List<string> values, int index)
    {
        var header = new HBoxContainer();
        var label = LocControls.Text(title);
        label.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        header.AddChild(label);
        header.AddChild(ActionButton($"LocAdd{kind}{index}", "+", () => values.Add("")));
        card.AddChild(header);
        for (var i = 0; i < values.Count; i++)
        {
            var position = i;
            var row = new HBoxContainer();
            row.AddChild(Area($"Loc{kind}{index}_{i}", values[i], 36, text => values[position] = text));
            row.AddChild(ActionButton($"LocRemove{kind}{index}_{i}", "×", () => values.RemoveAt(position)));
            card.AddChild(row);
        }
    }

    private Button ActionButton(string name, string label, Action change)
    {
        var button = new Button
        {
            Name = name,
            Text = label,
            Visible = _editable,
            TooltipText = label == "×" ? LocUi.Remove : label == "+" ? LocUi.AddValue : label
        };
        button.Pressed += () =>
        {
            change();
            Arguments();
            _changed();
        };
        return button;
    }
}
#endif
