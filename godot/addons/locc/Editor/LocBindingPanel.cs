#if TOOLS
#nullable enable

using System;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using Godot;

namespace Locc.Gdt;

internal sealed class LocBindingPanel
{
    private readonly LocalizedLabel _binder;
    private readonly LocProject _project;
    private LocControls _controls = null!;
    private LocPreview.State? _inputs;
    private LocKeyPicker? _picker;

    internal LocBindingPanel(LocalizedLabel binder, LocProject project)
    {
        _binder = binder;
        _project = project;
        View.AddThemeConstantOverride("separation", LocControls.Scale(6));
        View.TreeEntered += () =>
        {
            project.LanguageChanged += Translate;
            project.Generated += Reload;
        };
        View.TreeExiting += () =>
        {
            project.LanguageChanged -= Translate;
            project.Generated -= Reload;
            _picker?.View.Hide();
        };
        Reload();
    }

    internal VBoxContainer View { get; } = new()
    {
        Name = "LocBindingPanel",
        AutoTranslateMode = Node.AutoTranslateModeEnum.Disabled
    };

    private void Translate()
    {
        _controls.Refresh();
        _picker?.Translate();
    }

    private void Reload() => Rebuild();

    private LocIndex? Rebuild()
    {
        _picker?.View.Hide();
        _picker = null;
        foreach (var child in View.GetChildren())
        {
            View.RemoveChild(child);
            child.QueueFree();
        }
        _controls = new LocControls();
        var header = new HBoxContainer();
        var heading = _controls.Caption(() => LocUi.TextKey, true);
        heading.Name = "LocTextKey";
        heading.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        header.AddChild(heading);
        var create = _controls.Button("LocNewSource", () => "+ " + LocUi.New, () => _project.OpenSource(""));
        var edit = _controls.Button("LocEditSource", () => LocUi.Edit, () => _project.OpenSource(_binder.MessageUuid));
        create.Disabled = true;
        edit.Disabled = true;
        _controls.Bind(() =>
        {
            create.TooltipText = LocUi.NewSource;
            edit.TooltipText = LocUi.EditSource;
        });
        header.AddChild(create);
        header.AddChild(edit);
        header.AddChild(IconButton("LocReload", "Reload", () => LocUi.Reload, Reload));
        View.AddChild(header);

        LocIndex index;
        string directory;
        try
        {
            var project = LocCli.Read().Project;
            directory = LocCli.Generated;
            create.Disabled = !File.Exists(Path.Combine(project, "loc.json")) || !Directory.Exists(Path.Combine(project, "messages"));
            if (create.Disabled || !LocCli.HasSourceFiles(project))
            {
                var missing = create.Disabled || File.Exists(Path.Combine(directory, "index.json"));
                View.AddChild(_controls.Caption(() => missing ? LocUi.MissingSources : LocUi.EmptySource));
                View.AddChild(_controls.Button("LocProjectSettings", () => LocUi.OpenProject, _project.Open));
                AddClear();
                return null;
            }
            edit.Disabled = !Guid.TryParseExact(_binder.MessageUuid, "D", out _);
            index = LocIndex.Load(Path.Combine(directory, "index.json"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            View.AddChild(LocControls.Text("Rebuild locc data. " + LocControls.Diagnostic(error.Message)));
            View.AddChild(_controls.Button("LocProjectSettings", () => LocUi.OpenProject, _project.Open));
            AddClear();
            return null;
        }

        var current = index.Find(_binder.MessageUuid);
        AddKey(index, current);
        if (current == null)
        {
            if (_binder.MessageUuid.Length > 0)
            {
                View.AddChild(_controls.Caption(() => LocUi.Unknown));
            }
            AddClear();
            return index;
        }

        if (current.Key != _binder.KeyHint)
        {
            var stale = LocControls.Diagnostic(_binder.KeyHint);
            if (stale.Length > 0)
            {
                View.AddChild(_controls.Caption(() => LocUi.KeyHint + " · " + stale));
            }
            View.AddChild(_controls.Button("LocRefresh", () => LocUi.RefreshHint, () => Assign(current.Key)));
        }
        var preview = new LocPreview(View, _controls, index, current, Path.Combine(directory, "catalogs"), _inputs);
        _inputs = preview.Inputs;

        AddSource(current);
        AddActions(current);
        return index;
    }

    private void AddSource(LocIndex.Message current)
    {
        var row = new HBoxContainer();
        var caption = _controls.Caption(() => LocUi.Source);
        caption.AutowrapMode = TextServer.AutowrapMode.Off;
        caption.SizeFlagsVertical = Control.SizeFlags.ShrinkBegin;
        row.AddChild(caption);
        var source = Compact(current.Text, "LocCurrentSource");
        row.AddChild(source);
        var description = current.Desc.Length == 0 ? null : Compact(current.Desc, "LocDescription");
        var expand = IconButton("LocExpandSource", "ArrowDown",
            () => LocUi.Text("Expand or collapse text", "展开或收起全文", "全文の表示を切り替え"), Toggle);
        expand.Pressed += () => expand.Icon = LocControls.Icon(source.MaxLinesVisible == 2 ? "ArrowDown" : "ArrowUp");
        expand.SizeFlagsVertical = Control.SizeFlags.ShrinkBegin;
        expand.Visible = false;
        row.AddChild(expand);
        View.AddChild(row);
        source.Resized += Update;
        if (description != null)
        {
            View.AddChild(description);
            description.Resized += Update;
        }

        void Update()
        {
            expand.Visible = source.GetLineCount() > 2 || description?.GetLineCount() > 2;
        }

        void Toggle()
        {
            var showFull = source.MaxLinesVisible == 2;
            source.MaxLinesVisible = showFull ? -1 : 2;
            if (description != null)
            {
                description.MaxLinesVisible = source.MaxLinesVisible;
            }
        }
    }

    private static Label Compact(string value, string name)
    {
        var label = LocControls.Text(value, name);
        label.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        label.MaxLinesVisible = 2;
        label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        return label;
    }

    private Button IconButton(string name, string icon, Func<string> caption, Action action)
    {
        var button = new Button { Name = name, Icon = LocControls.Icon(icon), Flat = true };
        _controls.Bind(() =>
        {
            button.TooltipText = caption();
            button.AccessibilityName = caption();
        });
        button.Pressed += action;
        return button;
    }

    private void AddKey(LocIndex index, LocIndex.Message? current)
    {
        var id = _binder.MessageUuid;
        var hint = _binder.KeyHint;
        var key = _controls.Button("LocCurrentKey", () => current?.Key ?? LocUi.ChooseKey, Open);
        key.Icon = LocControls.Icon("Search");
        key.Alignment = HorizontalAlignment.Left;
        key.ClipText = true;
        key.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        key.CustomMinimumSize = new Vector2(0, LocControls.Scale(38));
        key.AddThemeConstantOverride("h_separation", LocControls.Scale(8));
        key.AddThemeStyleboxOverride("normal", LocControls.Accent(0.15f));
        key.AddThemeStyleboxOverride("hover", LocControls.Accent(0.25f));
        key.AddThemeStyleboxOverride("pressed", LocControls.Accent(0.32f));
        LocControls.Bold(key);
        _controls.Bind(() => key.TooltipText = current == null ? LocUi.ChooseKey : LocUi.ChooseKey + "\n" + current.Key);
        View.AddChild(key);

        void Open()
        {
            if (_picker == null)
            {
                _picker = new LocKeyPicker(index, Choose);
                View.AddChild(_picker.View);
            }
            _picker.Open(id);
        }

        bool Choose(LocIndex.Message message)
        {
            // Undo and selection changes can precede the deferred Inspector rebuild.
            if (!View.IsInsideTree() || !GodotObject.IsInstanceValid(_binder) || !_binder.IsInsideTree() ||
                EditorInterface.Singleton.GetInspector().GetEditedObject() != _binder ||
                _binder.MessageUuid != id || _binder.KeyHint != hint)
            {
                return false;
            }
            // External generation can replace the highlighted key while this window is open.
            var latest = Rebuild();
            if (latest == null)
            {
                return false;
            }
            var candidate = latest.Find(message.Id);
            if (candidate == null)
            {
                var warning = _controls.Caption(() => LocUi.Text("The selected message is no longer available.",
                    "所选消息已不存在，请重新选择。", "選択したメッセージが見つかりません。選び直してください。"));
                warning.Name = "LocSelectionError";
                View.AddChild(warning);
                View.MoveChild(warning, 2);
                return false;
            }
            if (!candidate.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
            {
                Assign(candidate.Key, candidate.Id);
            }
            return true;
        }
    }

    private void AddClear()
    {
        if (_binder.MessageUuid.Length != 0 || _binder.KeyHint.Length != 0)
        {
            View.AddChild(_controls.Button("LocClearBinding", () => LocUi.ClearBinding, () => Assign("", "")));
        }
    }

    private void AddActions(LocIndex.Message current)
    {
        var actions = new HBoxContainer();
        var copy = IconButton("LocCopyKey", "ActionCopy", () => LocUi.CopyKey, () => DisplayServer.ClipboardSet(current.Key));
        copy.Pressed += () => copy.Icon = LocControls.Icon("StatusSuccess");
        copy.MouseExited += () => copy.Icon = LocControls.Icon("ActionCopy");
        copy.FocusExited += () => copy.Icon = LocControls.Icon("ActionCopy");
        actions.AddChild(copy);
        var status = LocControls.Text("", "LocBindingStatus");
        status.Visible = false;
        var studio = _controls.Button("LocOpenInStudio", () => LocUi.OpenInStudio, OpenStudio);
        studio.Flat = true;
        studio.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        studio.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        actions.AddChild(studio);
        actions.AddChild(IconButton("LocClearBinding", "Clear", () => LocUi.ClearBinding, () => Assign("", "")));
        View.AddChild(actions);
        View.AddChild(status);

        void OpenStudio()
        {
            status.Visible = false;
            try
            {
                LocStudio.Open(LocCli.Read(), Guid.Parse(current.Id));
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or Win32Exception or
                ArgumentException or InvalidOperationException)
            {
                status.Text = LocControls.Diagnostic(error.Message);
                status.Visible = true;
            }
        }
    }

    private void Assign(string key, string? id = null)
    {
        var undo = EditorInterface.Singleton.GetEditorUndoRedo();
        var action = id == null ? "Refresh key hint" : id.Length == 0 ? "Clear localized message" : "Select localized message";
        undo.CreateAction(action, UndoRedo.MergeMode.Disable, _binder);
        if (id != null)
        {
            undo.AddDoProperty(_binder, nameof(_binder.MessageUuid), id);
            undo.AddUndoProperty(_binder, nameof(_binder.MessageUuid), _binder.MessageUuid);
        }
        undo.AddDoProperty(_binder, nameof(_binder.KeyHint), key);
        undo.AddUndoProperty(_binder, nameof(_binder.KeyHint), _binder.KeyHint);
        undo.AddDoMethod(_binder, GodotObject.MethodName.NotifyPropertyListChanged);
        undo.AddUndoMethod(_binder, GodotObject.MethodName.NotifyPropertyListChanged);
        undo.CommitAction();
    }
}
#endif
