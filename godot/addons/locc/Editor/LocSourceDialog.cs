#if TOOLS
#nullable enable

using System;
using System.Threading;
using System.Threading.Tasks;
using Godot;

namespace Locc.Gdt;

// The dialog outlives Inspector redraws. It never retains a scene node or writes a binding.
internal sealed class LocSourceDialog
{
    private readonly LocProject _project;
    private readonly LocCli _cli;
    private readonly string _generated = LocCli.Generated;
    private readonly string _accessors = LocCli.Accessors;
    private readonly LocSourceSession _session;
    private readonly ScrollContainer _scroll = new()
    {
        HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        FollowFocus = true
    };
    private readonly VBoxContainer _body = new() { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
    private readonly ScrollContainer _feedback = new()
    {
        HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        CustomMinimumSize = new Vector2(0, LocControls.Scale(52))
    };
    private readonly Label _status = LocControls.Text("", "LocSourceStatus");
    private readonly Label _undo = LocControls.Text("", "LocSourceUndo");
    private readonly Button _save = new() { Name = "LocSourceSave" };
    private readonly Button _close = new() { Name = "LocSourceClose" };
    private readonly bool _creating;
    private bool _compilePending;
    private bool _compiled;
    private CancellationTokenSource? _compilation;

    internal LocSourceDialog(LocProject project, LocCli cli, string id)
    {
        _project = project;
        _cli = cli;
        _creating = id.Length == 0;
        _session = new LocSourceSession(cli.Command, GenerateAsync, VerifyProject);
        var panel = new PanelContainer();
        var surface = LocControls.Surface(12);
        surface.BgColor = EditorInterface.Singleton.GetEditorTheme().GetColor("base_color", "Editor");
        panel.AddThemeStyleboxOverride("panel", surface);
        panel.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        View.AddChild(panel);
        var layout = new VBoxContainer();
        layout.AddThemeConstantOverride("separation", LocControls.Scale(6));
        panel.AddChild(layout);
        layout.AddChild(_scroll);
        _scroll.AddChild(_body);
        _body.AddThemeConstantOverride("separation", LocControls.Scale(8));
        _status.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _feedback.AddChild(_status);
        layout.AddChild(_feedback);
        layout.AddChild(new HSeparator());
        layout.AddChild(_undo);
        var footer = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        layout.AddChild(footer);
        foreach (var button in new[] { _close, _save })
        {
            button.CustomMinimumSize = new Vector2(LocControls.Scale(106), LocControls.Scale(32));
            footer.AddChild(button);
        }
        _save.AddThemeStyleboxOverride("normal", LocControls.Accent(0.25f));
        LocControls.Bold(_save);
        _close.Pressed += RequestClose;
        _save.Pressed += Save;
        View.CloseRequested += RequestClose;
        _project.LanguageChanged += Refresh;
        _session.Changed += Refresh;
        View.TreeExiting += () =>
        {
            _session.Changed -= Refresh;
            _project.LanguageChanged -= Refresh;
            _compilation?.Cancel();
        };
    }

    internal Window View { get; } = new()
    {
        Name = "LocSourceDialog",
        Visible = false,
        Transient = true,
        Exclusive = true,
        AutoTranslateMode = Node.AutoTranslateModeEnum.Disabled,
        MinSize = new Vector2I(LocControls.Scale(360), LocControls.Scale(320))
    };

    internal void Open(string id)
    {
        View.PopupCenteredClamped(new Vector2I(LocControls.Scale(610), LocControls.Scale(630)));
        if (_creating)
        {
            Refresh();
        }
        else
        {
            _ = _session.OpenAsync(id);
        }
    }

    private void Save()
    {
        if (!_session.Loaded)
        {
            _ = _session.OpenAsync(_session.Id);
        }
        else if (_session.NeedsGeneration)
        {
            _ = _session.RetryGenerationAsync();
        }
        else
        {
            _ = _session.SaveAsync();
        }
    }

    private void VerifyProject()
    {
        var current = LocCli.Read();
        if (current.Project != _cli.Project || current.Executable != _cli.Executable ||
            LocCli.Generated != _generated || LocCli.Accessors != _accessors)
        {
            throw new InvalidOperationException(LocUi.ProjectChanged);
        }
    }

    private async Task GenerateAsync()
    {
        if (!_compilePending)
        {
            _compiled = false;
            LocEditorPlugin.RequireHost();
            using var stage = new LocStage();
            await Task.Run(() => stage.Prepare(_cli));
            VerifyProject();
            stage.Publish();
            _project.Published();
            _compilePending = stage.AccessorsChanged;
        }
        if (_compilePending)
        {
            _status.Text = LocUi.Text("Recompiling C#…", "正在重新编译 C#…", "C# を再コンパイル中…");
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            _compilation = timeout;
            UpdateButtons();
            try
            {
                await LocSourceCompile.RunAsync(timeout.Token);
            }
            finally
            {
                _compilation = null;
            }
            _compilePending = false;
            _compiled = true;
        }
    }

    private void Refresh()
    {
        View.Title = _creating && _session.Id.Length == 0 ? LocUi.NewSource : LocUi.EditSource;
        foreach (var child in _body.GetChildren())
        {
            _body.RemoveChild(child);
            child.QueueFree();
        }
        if (_session.Latest != null)
        {
            AddConflict(_session.Latest);
        }
        if (_session.Generated)
        {
            _body.AddChild(LocControls.Text(LocUi.GeneratedSource + "\n" + _session.SourceFile));
        }
        if (_session.Loaded)
        {
            var enabled = !_session.Generated && !_session.Busy && !_session.NeedsGeneration;
            var form = new LocSourceForm(_session.Draft, _session.SourceLocale, enabled, UpdateButtons);
            _body.AddChild(form.View);
            if (_session.HasPatternLocation)
            {
                form.Locate(_session.ErrorLine, _session.ErrorColumn);
            }
        }
        _undo.Text = LocUi.SourceUndo;
        _undo.Visible = !_session.Generated;
        _feedback.ScrollVertical = 0;
        _status.RemoveThemeColorOverride("font_color");
        if (_session.Error.Length > 0)
        {
            _scroll.ScrollVertical = 0;
            var prefix = _compilePending ? LocUi.Text("Catalogs generated. C# build failed.", "语言包已生成，C# 编译失败。", "カタログ生成後に C# のビルドが失敗しました。") :
                _session.NeedsGeneration ? LocUi.GenerationFailed : "";
            _status.Text = (prefix + "\n" + LocControls.Diagnostic(_session.Error)).TrimStart();
            _status.AddThemeColorOverride("font_color", EditorInterface.Singleton.GetEditorTheme().GetColor("error_color", "Editor"));
        }
        else if (_session.Busy)
        {
            _status.Text = _session.NeedsGeneration ? LocUi.Generating : !_session.Loaded ? LocUi.Loading : LocUi.Saving;
        }
        else
        {
            _status.Text = _session.Saved ? LocUi.SourceSaved + (_creating ? " " + LocUi.ChooseAfterCreate : "") : "";
            if (_session.Saved && _compiled)
            {
                _status.Text += " " + LocUi.Text("C# compiled. Build or play to load the new accessors.",
                    "C# 已编译，下次构建或运行时加载新访问器。", "C# のコンパイルが完了しました。ビルドまたは実行で新しいアクセサーが読み込まれます。");
            }
        }
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        _close.Disabled = _session.Busy && _compilation == null;
        _close.Text = _compilation != null ? LocUi.Text("Cancel build", "取消编译", "ビルドを中止") :
            _session.Dirty ? LocUi.Cancel : LocUi.Close;
        _save.Visible = !_session.Generated;
        _save.Disabled = _session.Busy || _session.Loaded && !_session.CanSave && !_session.NeedsGeneration;
        if (!_session.Loaded)
        {
            _save.Text = _session.Busy ? LocUi.Loading : LocUi.Retry;
        }
        else if (_session.NeedsGeneration)
        {
            _save.Text = _compilePending
                ? LocUi.Text("Retry C# build", "重试编译", "ビルドを再試行")
                : LocUi.RetryGeneration;
        }
        else
        {
            _save.Text = _session.Id.Length == 0 ? LocUi.Create : LocUi.SaveSource;
        }
        if (_session.Dirty && _session.Saved)
        {
            _status.Text = "";
        }
        _feedback.Visible = _status.Text.Length != 0;
    }

    private void AddConflict(LocSourceDraft latest)
    {
        _body.AddChild(LocSourceForm.Title(LocUi.LatestSource));
        _body.AddChild(LocControls.Text(latest.Summary(), "LocLatestSource"));
        _body.AddChild(LocControls.Text(LocUi.ConflictHelp));
        var actions = new HBoxContainer();
        var load = new Button { Name = "LocUseLatest", Text = LocUi.UseLatest };
        var keep = new Button { Name = "LocKeepEdits", Text = LocUi.KeepEdits, Disabled = !_session.CanKeepEdits };
        load.Pressed += () => _session.Resolve(false);
        keep.Pressed += () => _session.Resolve(true);
        actions.AddChild(load);
        actions.AddChild(keep);
        _body.AddChild(actions);
        _body.AddChild(new HSeparator());
    }

    private void RequestClose()
    {
        if (_compilation != null)
        {
            _close.Disabled = true;
            _compilation.Cancel();
            return;
        }
        if (_session.Busy)
        {
            return;
        }
        if (!_session.Dirty)
        {
            Close();
            return;
        }
        var confirm = new ConfirmationDialog
        {
            Name = "LocDiscardDraft",
            DialogText = LocUi.DiscardQuestion,
            OkButtonText = LocUi.Discard,
            CancelButtonText = LocUi.Cancel
        };
        View.AddChild(confirm);
        confirm.Canceled += confirm.QueueFree;
        confirm.Confirmed += Close;
        confirm.PopupCentered();
    }

    private void Close()
    {
        View.Hide();
        View.QueueFree();
    }
}
#endif
