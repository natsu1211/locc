#if TOOLS
#nullable enable

using System;
using System.Collections.Generic;
using Godot;

namespace Locc.Gdt;

// Give the native scrollbar the full height. Reuse only enough buttons for the viewport.
internal sealed class LocPickerList
{
    private readonly Control _content = new() { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
    private readonly List<Button> _buttons = new();
    private readonly Func<Button> _create;
    private readonly Action<Button, int> _bind;
    private readonly int _height;
    private readonly StyleBoxFlat _pressed = LocControls.Accent(0.19f);
    private int _count;
    private int _first;
    private int _selected = -1;

    internal LocPickerList(string name, int height, Func<Button> create, Action<Button, int> bind)
    {
        _height = height;
        _create = create;
        _bind = bind;
        View.Name = name;
        View.AddChild(_content);
        View.Resized += Draw;
        _content.Resized += Draw;
        View.GetVScrollBar().Changed += Reveal;
        View.GetVScrollBar().ValueChanged += _ =>
        {
            if (View.ScrollVertical / _height != _first)
            {
                Draw();
            }
        };
    }

    internal ScrollContainer View { get; } = new()
    {
        HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        SizeFlagsVertical = Control.SizeFlags.ExpandFill
    };

    internal event Action<int>? Clicked;

    internal event Action? Activated;

    internal int PageSize => Math.Max(1, (int)View.Size.Y / _height);

    internal void SetRows(int count, int selected)
    {
        _count = count;
        _selected = selected;
        _content.CustomMinimumSize = new Vector2(0, count * _height);
        Reveal();
        Draw();
    }

    private void Reveal()
    {
        if (_selected < 0)
        {
            return;
        }
        var top = _selected * _height;
        var bottom = top + _height;
        if (top < View.ScrollVertical)
        {
            View.ScrollVertical = top;
        }
        else if (bottom > View.ScrollVertical + View.Size.Y)
        {
            View.ScrollVertical = bottom - (int)View.Size.Y;
        }
    }

    private void Draw()
    {
        _first = View.ScrollVertical / _height;
        var visible = Math.Min(_count - _first, Mathf.CeilToInt(View.Size.Y / _height) + 1);
        while (_buttons.Count < visible)
        {
            AddRow(_buttons.Count);
        }
        for (var slot = 0; slot < _buttons.Count; slot++)
        {
            var button = _buttons[slot];
            button.Visible = slot < visible;
            if (!button.Visible)
            {
                continue;
            }
            var row = _first + slot;
            button.Position = new Vector2(0, row * _height);
            button.Size = new Vector2(_content.Size.X, _height);
            button.SetPressedNoSignal(row == _selected);
            _bind(button, row);
        }
    }

    private void AddRow(int slot)
    {
        var button = _create();
        button.Name = button.Name.ToString() + slot;
        button.ToggleMode = true;
        button.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
        button.FocusMode = Control.FocusModeEnum.None;
        button.AddThemeStyleboxOverride("pressed", _pressed);
        button.AddThemeStyleboxOverride("hover_pressed", _pressed);
        button.Pressed += () => Clicked?.Invoke(_first + slot);
        button.GuiInput += input =>
        {
            if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true, DoubleClick: true })
            {
                Clicked?.Invoke(_first + slot);
                Activated?.Invoke();
            }
        };
        _content.AddChild(button);
        _buttons.Add(button);
    }
}
#endif
