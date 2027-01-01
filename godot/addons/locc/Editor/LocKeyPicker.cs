#if TOOLS
#nullable enable

using System;
using Godot;

namespace Locc.Gdt;

internal sealed class LocKeyPicker
{
    private readonly LocKeySearch _search;
    private readonly Func<LocIndex.Message, bool> _choose;
    private readonly LocControls _controls = new();
    private readonly LineEdit _query = new()
    {
        Name = "LocSearch",
        ClearButtonEnabled = true,
        KeepEditingOnTextSubmit = true,
        RightIcon = LocControls.Icon("Search"),
        CustomMinimumSize = new Vector2(0, LocControls.Scale(34)),
        SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
    };
    private readonly Label _status = new() { Name = "LocSearchStatus" };
    private readonly Label _key = LocControls.Text("", "LocCandidateKey");
    private readonly Label _source = LocControls.Text("", "LocCandidate");
    private readonly Label _description = LocControls.Text("", "LocCandidateDescription");
    private readonly ScrollContainer _detail = new()
    {
        HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
    };
    private readonly Button _all;
    private readonly Button _recent;
    private readonly LocPickerList _groups;
    private readonly LocPickerList _results;
    private string _scope = "";
    private int _selected;

    internal LocKeyPicker(LocIndex index, Func<LocIndex.Message, bool> choose)
    {
        _search = new LocKeySearch(index.Messages);
        _choose = choose;
        _all = ScopeButton("LocAll", "", () => LocUi.AllKeys);
        _recent = ScopeButton("LocRecent", LocKeySearch.Recent, () => LocUi.Recent);
        var theme = EditorInterface.Singleton.GetEditorTheme();
        var font = theme.GetFont("font", "Label");
        var line = Mathf.CeilToInt(font.GetHeight(theme.GetFontSize("font_size", "Label")));
        var groupHeight = Math.Max(LocControls.Scale(30), line + LocControls.Scale(8));
        var resultHeight = Math.Max(LocControls.Scale(54), 2 * line + LocControls.Scale(12));
        _groups = new LocPickerList("LocNamespaces", groupHeight, NewGroup, BindGroup);
        _groups.Clicked += row => SetScope(_search.Groups[row], row);
        _results = new LocPickerList("LocResults", resultHeight, NewResult, BindResult);
        _results.Clicked += row =>
        {
            Highlight(row);
            FocusSearch();
        };
        _results.Activated += Confirm;

        var body = new VBoxContainer();
        body.AddThemeConstantOverride("separation", LocControls.Scale(9));
        View.AddChild(body);
        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", LocControls.Scale(12));
        header.AddChild(_query);
        header.AddChild(_status);
        body.AddChild(header);
        var split = new HSplitContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        split.AddChild(Scopes());
        split.AddChild(Results());
        body.AddChild(split);
        View.GetOkButton().Name = "LocSelect";
        View.GetCancelButton().Name = "LocCancel";
        View.GetOkButton().CustomMinimumSize = new Vector2(LocControls.Scale(104), LocControls.Scale(30));
        var primary = LocControls.Accent(0.28f);
        primary.BorderWidthLeft = 0;
        View.GetOkButton().AddThemeStyleboxOverride("normal", primary);
        LocControls.Bold(View.GetOkButton());
        View.Confirmed += Confirm;
        _query.TextChanged += _ => Filter();
        _query.TextSubmitted += _ => Confirm();
        _query.GuiInput += Navigate;
        _controls.Bind(() =>
        {
            View.Title = LocUi.ChooseKey;
            View.OkButtonText = LocUi.Select;
            View.CancelButtonText = LocUi.Cancel;
            _query.PlaceholderText = LocUi.SearchHint;
            _query.TooltipText = LocUi.SearchHint;
            UpdateCount();
        });
    }

    internal ConfirmationDialog View { get; } = new()
    {
        Name = "LocPicker",
        AutoTranslateMode = Node.AutoTranslateModeEnum.Disabled,
        Unresizable = false,
        DialogHideOnOk = false
    };

    internal void Open(string currentId)
    {
        _query.Text = "";
        _groups.View.ScrollVertical = 0;
        _controls.Refresh();
        SetScope("", -1, currentId);
        View.PopupCenteredClamped(new Vector2I(LocControls.Scale(820), LocControls.Scale(560)));
        FocusSearch();
    }

    internal void Translate() => _controls.Refresh();

    private void FocusSearch()
    {
        _query.GrabFocus();
        _query.Edit();
    }

    private VBoxContainer Scopes()
    {
        var scopes = new VBoxContainer
        {
            CustomMinimumSize = new Vector2(LocControls.Scale(156), 0),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        scopes.AddChild(_all);
        scopes.AddChild(_recent);
        scopes.AddChild(new HSeparator());
        scopes.AddChild(_controls.Caption(() => LocUi.Namespaces, true));
        scopes.AddChild(_groups.View);
        return scopes;
    }

    private Button ScopeButton(string name, string scope, Func<string> caption)
    {
        var button = NewGroup();
        button.Name = name;
        button.ToggleMode = true;
        button.CustomMinimumSize = new Vector2(0, LocControls.Scale(30));
        button.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
        button.AddThemeStyleboxOverride("pressed", LocControls.Accent(0.19f));
        button.AddThemeStyleboxOverride("hover_pressed", LocControls.Accent(0.25f));
        button.Pressed += () => SetScope(scope);
        _controls.Bind(() => Caption(button, caption(), _search.GroupCount(scope)));
        return button;
    }

    private static Button NewGroup()
    {
        var button = new Button { Name = "LocNamespace" };
        var row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        button.AddChild(row);
        row.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        row.OffsetLeft = LocControls.Scale(10);
        row.OffsetRight = -LocControls.Scale(10);
        var name = new Label
        {
            Name = "LocScopeName",
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        var count = new Label { Name = "LocScopeCount", SelfModulate = new Color(1, 1, 1, 0.75f) };
        name.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
        count.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
        row.AddChild(name);
        row.AddChild(count);
        return button;
    }

    private void BindGroup(Button button, int row)
    {
        var name = _search.Groups[row];
        Caption(button, name, _search.GroupCount(name));
    }

    private static void Caption(Button button, string text, int count)
    {
        var row = button.GetChild<HBoxContainer>(0);
        row.GetChild<Label>(0).Text = text;
        row.GetChild<Label>(1).Text = count.ToString();
        button.TooltipText = text;
        button.AccessibilityName = text;
    }

    private VSplitContainer Results()
    {
        var column = new VSplitContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 3
        };
        var list = new PanelContainer
        {
            CustomMinimumSize = new Vector2(LocControls.Scale(200), LocControls.Scale(108)),
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 2.5f
        };
        list.AddThemeStyleboxOverride("panel", LocControls.Surface(3));
        list.AddChild(_results.View);
        column.AddChild(list);
        var preview = new PanelContainer
        {
            CustomMinimumSize = new Vector2(0, LocControls.Scale(70)),
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        preview.AddThemeStyleboxOverride("panel", LocControls.Surface(8));
        var text = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        LocControls.Bold(_key);
        text.AddChild(_key);
        text.AddChild(_source);
        text.AddChild(_description);
        _detail.AddChild(text);
        preview.AddChild(_detail);
        column.AddChild(preview);
        return column;
    }

    private static Button NewResult()
    {
        var button = new Button { Name = "LocResult" };
        var key = AddLine("LocResultKey", 0);
        LocControls.Bold(key);
        var source = AddLine("LocResultSource", 0.5f);
        source.SelfModulate = new Color(1, 1, 1, 0.8f);
        return button;

        Label AddLine(string name, float y)
        {
            var label = new Label
            {
                Name = name,
                ClipText = true,
                MaxLinesVisible = 1,
                VerticalAlignment = VerticalAlignment.Center,
                MouseFilter = Control.MouseFilterEnum.Ignore,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
            };
            label.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
            button.AddChild(label);
            label.SetAnchorAndOffset(Side.Left, 0, LocControls.Scale(10));
            label.SetAnchorAndOffset(Side.Right, 1, -LocControls.Scale(10));
            label.SetAnchorAndOffset(Side.Bottom, y + 0.5f, y == 0 ? 0 : -LocControls.Scale(3));
            label.SetAnchorAndOffset(Side.Top, y, y == 0 ? LocControls.Scale(3) : 0);
            return label;
        }
    }

    private void BindResult(Button button, int row)
    {
        var message = _search.Results[row];
        button.GetChild<Label>(0).Text = message.Key;
        button.GetChild<Label>(1).Text = message.Text;
        button.AccessibilityName = message.Key;
    }

    private void SetScope(string scope, int group = -1, string? currentId = null)
    {
        _scope = scope;
        _all.SetPressedNoSignal(scope == "");
        _recent.SetPressedNoSignal(scope == LocKeySearch.Recent);
        _groups.SetRows(_search.Groups.Count, group);
        Filter(currentId);
        if (View.Visible)
        {
            FocusSearch();
        }
    }

    private void Filter(string? currentId = null)
    {
        _search.Filter(_query.Text, _scope);
        UpdateCount();
        var row = currentId == null ? 0 : Math.Max(0, _search.IndexOf(currentId));
        Highlight(_search.Results.Count == 0 ? -1 : row);
    }

    private void UpdateCount()
    {
        _status.Text = _search.Results.Count == 0 ? LocUi.NoMatches : LocUi.Matches + "  " + _search.Results.Count;
    }

    private void Highlight(int row)
    {
        _selected = row;
        _results.SetRows(_search.Results.Count, row);
        View.GetOkButton().Disabled = row < 0;
        var message = row < 0 ? null : _search.Results[row];
        _key.Text = message?.Key ?? "";
        _source.Text = message?.Text ?? "";
        _source.Visible = message != null;
        _description.Text = message?.Desc ?? "";
        _description.Visible = _description.Text.Length != 0;
        _detail.ScrollVertical = 0;
    }

    private void Navigate(InputEvent input)
    {
        if (input is not InputEventKey { Pressed: true } key || _query.HasImeText())
        {
            return;
        }
        if (key.Keycode == Key.Escape)
        {
            _query.AcceptEvent();
            View.Hide();
            return;
        }
        if (_selected < 0)
        {
            return;
        }
        var last = _search.Results.Count - 1;
        var target = key.Keycode switch
        {
            Key.Up => _selected - 1,
            Key.Down => _selected + 1,
            Key.Pageup => _selected - _results.PageSize,
            Key.Pagedown => _selected + _results.PageSize,
            Key.Home when _query.Text.Length == 0 || key.CtrlPressed => 0,
            Key.End when _query.Text.Length == 0 || key.CtrlPressed => last,
            _ => (int?)null
        };
        if (target.HasValue)
        {
            _query.AcceptEvent();
            Highlight(Math.Clamp(target.Value, 0, last));
        }
    }

    private void Confirm()
    {
        if (!View.Visible || _selected < 0 || _query.HasImeText())
        {
            return;
        }
        var message = _search.Results[_selected];
        View.Hide();
        // The Inspector may dispose this Window. Let Godot finish dispatching the input first.
        Callable.From(() =>
        {
            if (GodotObject.IsInstanceValid(View) && View.IsInsideTree() && _choose(message))
            {
                _search.Remember(message.Id);
            }
        }).CallDeferred();
    }
}
#endif
