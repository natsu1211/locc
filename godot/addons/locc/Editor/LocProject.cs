#if TOOLS
#nullable enable

using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;

namespace Locc.Gdt;

[Tool]
internal partial class LocProject : AcceptDialog
{
    private readonly LocControls _controls = new();
    private readonly OptionButton _language = new() { Name = "LocInterfaceLanguage" };
    private readonly Label _tool = LocControls.Text("", "LocTool");
    private readonly Button _copy = new() { Name = "LocCopyCommand" };
    private readonly Button _retry = new() { Name = "LocRetryProject" };
    private readonly Button _create = new() { Name = "LocCreateSource" };
    private bool _empty;
    private readonly Button _generate = new() { Name = "LocGenerate", AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private readonly Button _open = new() { Name = "LocOpenStudio", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
    private readonly Button _stop = new() { Name = "LocStopStudio", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
    private readonly Label _state = new();
    private readonly Label _status = new() { Name = "LocStatus", AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private Func<string>? _confirmation;
    private string? _fix;

    internal event Action? LanguageChanged;

    internal event Action? Generated;

    public override void _Ready()
    {
        Name = "LocProject";
        AutoTranslateMode = AutoTranslateModeEnum.Disabled;
        Unresizable = false;
        var saved = EditorInterface.Singleton.GetEditorSettings().GetProjectMetadata("locc", "language", 0).AsInt32();
        LocUi.Language = saved >= 0 && saved < LocUi.Languages.Length ? saved : 0;
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true };
        var form = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        form.AddThemeConstantOverride("separation", LocControls.Scale(7));
        AddChild(scroll);
        scroll.AddChild(form);
        AddLanguage(form);
        AddSettings(form);
        AddStudio(form);
        _controls.Bind(() =>
        {
            Title = "Locc " + LocUi.Project;
            OkButtonText = LocUi.Close;
            _copy.Text = LocUi.CopyCommand;
            _retry.Text = LocUi.Retry;
            _create.Text = LocUi.NewSource;
            _generate.Text = LocUi.Generate;
            _open.Text = LocUi.OpenStudio;
            _stop.Text = LocUi.StopStudio;
            UpdateActions();
        });
    }

    private void AddLanguage(VBoxContainer form)
    {
        var language = new HBoxContainer();
        var caption = _controls.Caption(() => LocUi.InterfaceLanguage);
        caption.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        language.AddChild(caption);
        foreach (var choice in LocUi.Languages)
        {
            _language.AddItem(choice);
        }
        _language.Select(LocUi.Language);
        _language.ItemSelected += SetLanguage;
        language.AddChild(_language);
        form.AddChild(language);
    }

    private void AddSettings(VBoxContainer form)
    {
        form.AddChild(new HSeparator());
        form.AddChild(_controls.Caption(() => LocUi.Setup, true));
        form.AddChild(_tool);
        form.AddChild(_status);
        form.AddChild(_copy);
        form.AddChild(_retry);
        _copy.Pressed += () => DisplayServer.ClipboardSet(_fix);
        _retry.Pressed += () => Run(Inspect);
        form.AddChild(new HSeparator());
        form.AddChild(_create);
        _create.Pressed += () => OpenSource("");
        form.AddChild(_generate);
        _generate.Pressed += () => Run(Generate);
    }

    private void AddStudio(VBoxContainer form)
    {
        form.AddChild(new HSeparator());
        var heading = new HBoxContainer();
        var title = _controls.Caption(() => "Studio", true);
        title.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        heading.AddChild(title);
        heading.AddChild(_state);
        form.AddChild(heading);
        var studio = new HFlowContainer();
        form.AddChild(studio);
        studio.AddChild(_open);
        studio.AddChild(_stop);
        _open.Pressed += () => Run(OpenStudio);
        _stop.Pressed += () => Run(LocStudio.Stop);
    }

    private void SetLanguage(long selected)
    {
        LocUi.Language = (int)selected;
        EditorInterface.Singleton.GetEditorSettings().SetProjectMetadata("locc", "language", selected);
        _controls.Refresh();
        LanguageChanged?.Invoke();
    }

    internal void Open()
    {
        Run(Inspect);
        PopupCenteredClamped(new Vector2I(LocControls.Scale(530), LocControls.Scale(520)));
    }

    private void Inspect()
    {
        _create.Disabled = _generate.Disabled = _open.Disabled = true;
        _retry.Visible = true;
        var cli = LocCli.Read();
        _tool.Text = string.Join('\n', new[] { "locc " + LocToolchain.Version, LocCli.Setting("cli", ""), LocCli.Setting("project", "") }
            .Where(line => line.Length != 0));
        if (!LocCli.Configured)
        {
            throw new InvalidDataException("Run \"dotnet locc setup\" in the game root to configure locc.");
        }
        if (!File.Exists(Path.Combine(cli.Project, "loc.json")))
        {
            throw new InvalidDataException($"Missing localization data in {cli.Project}. Restore it from version control.");
        }
        cli.Locate();
        _retry.Visible = false;
        _empty = !LocCli.HasSourceFiles(cli.Project);
        _create.Disabled = _open.Disabled = false;
        _generate.Disabled = _empty;
        _confirmation = _empty ? () => LocUi.EmptySource : cli.Executable.Length == 0 ? () => LocUi.ToolAvailable : null;
    }

    private void UpdateActions()
    {
        _copy.Visible = _fix != null;
        _stop.Disabled = !LocStudio.Running;
        _state.Text = _stop.Disabled ? LocUi.Stopped : LocUi.Running;
        if (_confirmation != null)
        {
            _status.Text = _confirmation();
        }
    }

    internal void OpenSource(string id)
    {
        var dialog = new LocSourceDialog(this, LocCli.Read(), id);
        // A source window must survive Inspector reconstruction and remain modal to its actual opener.
        var owner = Visible ? this : GetParent();
        owner.AddChild(dialog.View);
        dialog.Open(id);
    }

    internal void Published()
    {
        if (Visible)
        {
            Run(Inspect);
        }
        Generated?.Invoke();
        EditorInterface.Singleton.GetResourceFilesystem().Scan();
    }

    private void OpenStudio()
    {
        LocStudio.Open(LocCli.Read());
        _confirmation = () => LocUi.Text("Studio is running. Rebuilding scripts or closing Godot will stop it.",
            "Studio 正在运行。重新编译脚本或关闭 Godot 后会停止。", "Studio を起動しました。スクリプトの再ビルドや Godot の終了時に停止します。");
    }

    private void Generate()
    {
        LocEditorPlugin.RequireHost();
        using var stage = new LocStage();
        stage.Prepare(LocCli.Read());
        stage.Publish();
        Published();
        _confirmation = () => LocUi.Text("Generated development catalogs and accessors. Rebuild the .NET project before running.",
            "已生成开发用语言包和访问器。运行前请重新编译 .NET 项目。", "開発用のカタログとアクセサーを生成しました。実行前に .NET プロジェクトを再ビルドしてください。");
    }

    private void Run(Action action)
    {
        _confirmation = null;
        _fix = null;
        _status.Text = "";
        try
        {
            action();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or Win32Exception or
            ArgumentException or InvalidOperationException or JsonException)
        {
            _status.Text = error.Message;
            _fix = LocToolchain.Fix(error.Message);
        }
        UpdateActions();
    }
}
#endif
