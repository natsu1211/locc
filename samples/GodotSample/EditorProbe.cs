#if TOOLS
using System;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Godot;
using Locc.Samples;

namespace Locc.Gdt.Samples;

internal static partial class EditorProbe
{
    internal static async Task Run(Main scene)
    {
        var editor = EditorInterface.Singleton;
        if (!editor.IsPluginEnabled("locc"))
        {
            throw new InvalidOperationException("Missing locc plugin.");
        }
        if (OS.GetCmdlineUserArgs().Contains("--locc-cross"))
        {
            await CrossEdit(scene);
            return;
        }
        if (OS.GetCmdlineUserArgs().Contains("--locc-source"))
        {
            await VerifySourceEditor(scene);
            return;
        }
        if (OS.GetCmdlineUserArgs().Contains("--locc-setup"))
        {
            await Setup(editor);
            GD.Print("LOCC GODOT SETUP PASS");
            return;
        }
        ProjectSettings.SetSetting("locc/generated", "res://.loc/Generated");
        var binder = scene.GetNode<LocalizedLabel>("Plain/Binder");
        Main.VerifyFallback(binder.Fonts["en"]);
        var inspector = editor.GetInspector();
        var before = editor.GetUnsavedScenes();
        editor.InspectObject(binder);
        await scene.ToSignal(scene.GetTree(), SceneTree.SignalName.ProcessFrame);

        T Widget<T>(string name) where T : Control
        {
            return (T)inspector.FindChild(name, true, false);
        }

        if (Widget<Label>("LocPreview") == null)
        {
            throw new InvalidOperationException("Inspector failed to resolve an uppercase UUID.");
        }
        VerifyBinding(inspector);
        await VerifySections(inspector, false);
        CatalogProbe.Equal("Play", Widget<Label>("LocPreview").Text);
        Choose(inspector, "LocLocale", 1);
        CatalogProbe.Equal("開始", Widget<Label>("LocPreview").Text);
        VerifyLanguages(editor, inspector);
        await VerifySearch(inspector, binder);
        CatalogProbe.Equal("menu.play", binder.KeyHint);
        CatalogProbe.Equal("", scene.GetNode<Label>("Plain").Text);
        if (!before.SequenceEqual(editor.GetUnsavedScenes()) || !Widget<Button>("LocRefresh").Visible)
        {
            throw new InvalidOperationException("Preview dirtied the scene or missed a stale hint.");
        }

        var undo = editor.GetEditorUndoRedo();
        var history = undo.GetHistoryUndoRedo(undo.GetObjectHistoryId(binder));
        Widget<Button>("LocRefresh").EmitSignal(BaseButton.SignalName.Pressed);
        CatalogProbe.Equal("menu.start", binder.KeyHint);
        CatalogProbe.Equal(CatalogProbe.PlayId.ToUpperInvariant(), binder.MessageUuid);
        history.Undo();
        await Settle(inspector);
        CatalogProbe.Equal("menu.play", binder.KeyHint);
        Press(inspector, "LocClearBinding");
        CatalogProbe.Equal("", binder.MessageUuid);
        CatalogProbe.Equal("", binder.KeyHint);
        await Settle(inspector);
        VerifyPrivate(inspector);
        CatalogProbe.Equal(LocUi.ChooseKey, Widget<Button>("LocCurrentKey").Text);
        history.Undo();
        await Settle(inspector);
        CatalogProbe.Equal(CatalogProbe.PlayId.ToUpperInvariant(), binder.MessageUuid);
        CatalogProbe.Equal("menu.play", binder.KeyHint);

        var picker = await OpenPicker(inspector);
        CatalogProbe.Equal("menu.start", Candidate(picker));
        Set(picker, "LocSearch", "purchase");
        CatalogProbe.Equal("shop.purchase_success", Candidate(picker));
        CatalogProbe.Equal("Play", Widget<Label>("LocPreview").Text);
        Press(picker, "LocCancel");
        await Settle(inspector);
        if (picker.Visible)
        {
            throw new InvalidOperationException("The native Cancel action left the picker open.");
        }
        CatalogProbe.Equal(CatalogProbe.PlayId.ToUpperInvariant(), binder.MessageUuid);
        picker = await OpenPicker(inspector);
        Press(picker, "LocRecent");
        if (!picker.GetOkButton().Disabled)
        {
            throw new InvalidOperationException("A canceled highlight appeared in Recent.");
        }
        Press(picker, "LocAll");
        await VerifyPublishedIndex(inspector, binder, picker);
        picker = await OpenPicker(inspector);
        Set(picker, "LocSearch", "purchase");
        await Settle(inspector);
        var row = (Button)picker.FindChild("LocResult0", true, false);
        Click(picker, row, true);
        await Settle(inspector);
        CatalogProbe.Equal(CatalogProbe.PurchaseId, binder.MessageUuid);
        CatalogProbe.Equal("shop.purchase_success", binder.KeyHint);
        picker = await OpenPicker(inspector);
        Set(picker, "LocSearch", "menu.nested");
        history.Undo();
        picker.GetOkButton().EmitSignal(BaseButton.SignalName.Pressed);
        await Settle(inspector);
        CatalogProbe.Equal(CatalogProbe.PlayId.ToUpperInvariant(), binder.MessageUuid);
        CatalogProbe.Equal("menu.play", binder.KeyHint);
        picker = await OpenPicker(inspector);
        Press(picker, "LocRecent");
        CatalogProbe.Equal("shop.purchase_success", Candidate(picker));
        Press(picker, "LocAll");
        Set(picker, "LocSearch", "test.multi_select");
        CatalogProbe.Equal(CatalogProbe.PlayId.ToUpperInvariant(), binder.MessageUuid);
        Press(picker, "LocSelect");
        await Settle(inspector);
        VerifyArguments(inspector);
        await VerifyIndexRecovery(inspector);
        await VerifyCatalogDiscovery(inspector, binder, history);
        await VerifyCompact(editor, binder);
        history.Undo();
        CatalogProbe.Equal(CatalogProbe.PlayId.ToUpperInvariant(), binder.MessageUuid);
        CatalogProbe.Equal("menu.play", binder.KeyHint);
        await Settle(inspector);
        picker = await OpenPicker(inspector);
        Set(picker, "LocSearch", "menu.nested");
        KeyPress(picker, Key.Enter);
        await Settle(inspector);
        VerifyNested(inspector);
        history.Undo();

        await Settle(inspector);
        picker = await OpenPicker(inspector);
        Set(picker, "LocSearch", "test.literal");
        var rich = scene.GetNode<LocalizedLabel>("Rich/Binder");
        editor.InspectObject(rich);
        await Settle(inspector);
        if (GodotObject.IsInstanceValid(picker) && picker.Visible)
        {
            throw new InvalidOperationException("Changing the inspected object left a stale picker open.");
        }
        CatalogProbe.Equal(CatalogProbe.PlayId.ToUpperInvariant(), binder.MessageUuid);
        CatalogProbe.Equal(CatalogProbe.PurchaseId, rich.MessageUuid);
        var argument = Widget<LineEdit>("LocArgument0");
        argument.Text = "[b]Sword[/b]";
        argument.EmitSignal(LineEdit.SignalName.TextChanged, argument.Text);
        CatalogProbe.Equal("You obtained [b]Sword[/b]!", Widget<Label>("LocPreview").Text);
        var locales = Widget<OptionButton>("LocLocale");
        if (!locales.AllowReselect)
        {
            throw new InvalidOperationException("Cannot retry a failed catalog when only one locale is available.");
        }
        var preview = Widget<Label>("LocPreview");
        var catalog = ProjectSettings.GlobalizePath("res://.loc/Generated/catalogs/ja/common.json");
        var bytes = File.ReadAllBytes(catalog);
        try
        {
            File.WriteAllText(catalog, "{");
            Choose(inspector, "LocLocale", 1);
            var diagnostic = preview.Text;
            if (!diagnostic.Contains("ja", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Broken Japanese catalog left preview showing " + diagnostic);
            }
            argument.Text = "Shield";
            argument.EmitSignal(LineEdit.SignalName.TextChanged, argument.Text);
            CatalogProbe.Equal(diagnostic, preview.Text);
            File.Delete(catalog);
            locales.EmitSignal(OptionButton.SignalName.ItemSelected, 1);
            if (!preview.Text.Contains("ja", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Missing Japanese catalog left preview showing " + preview.Text);
            }
        }
        finally
        {
            File.WriteAllBytes(catalog, bytes);
        }
        Press(inspector, "LocRetry");
        CatalogProbe.Equal("Shieldを入手しました！", preview.Text);
        var selection = editor.GetSelection();
        selection.Clear();
        selection.AddNode(binder);
        selection.AddNode(rich);
        await Settle(inspector);
        VerifyNativeFields(inspector);
        VerifyPrivate(inspector);
        await VerifySections(inspector, true);
        if (inspector.FindChild("LocCurrentKey", true, false) != null)
        {
            throw new InvalidOperationException("Multiple bindings exposed a single-object picker.");
        }
        var plain = scene.GetNode<Label>("Plain");
        selection.Clear();
        selection.AddNode(plain);
        selection.AddNode(rich);
        await Settle(inspector);
        VerifyDefaultInspector(inspector);
        editor.InspectObject(plain);
        await Settle(inspector);
        VerifyDefaultInspector(inspector);
        if (!before.SequenceEqual(editor.GetUnsavedScenes()))
        {
            throw new InvalidOperationException("Preview changed the scene's unsaved state.");
        }
    }

    private static void VerifyDefaultInspector(EditorInspector inspector)
    {
        if (inspector.FindChild("LocAdvanced", true, false) != null ||
            inspector.FindChild("LocFonts", true, false) != null ||
            !inspector.FindChildren("*", "EditorProperty", true, false).OfType<EditorProperty>()
                .Any(editor => editor.IsVisibleInTree() && editor.GetEditedProperty().ToString() is "script" or "scripts"))
        {
            throw new InvalidOperationException("The binding Inspector changed an unrelated node or mixed selection.");
        }
    }

    private static async Task VerifySections(EditorInspector inspector, bool multiple)
    {
        var fields = inspector.FindChildren("*", "EditorProperty", true, false).OfType<EditorProperty>()
            .ToDictionary(field => field.GetEditedProperty().ToString());
        var groups = inspector.FindChildren("*", "EditorInspectorSection", true, false).OfType<Control>();
        var script = fields[multiple ? "scripts" : "script"];
        var metadata = inspector.FindChildren("*", "EditorInspectorActionButton", true, false).OfType<Button>().FirstOrDefault();
        if (script.IsVisibleInTree() || !multiple && (metadata == null || metadata.IsVisibleInTree()) ||
            groups.Any(group => group.IsVisibleInTree()) ||
            inspector.FindChildren("*", "EditorInspectorCategory", true, false).OfType<Control>().Any(header => header.IsVisibleInTree()))
        {
            throw new InvalidOperationException("The compact binding Inspector exposed native Node controls.");
        }

        var fonts = (FoldableContainer)inspector.FindChild("LocFonts", true, false);
        var advanced = (FoldableContainer)inspector.FindChild("LocAdvanced", true, false);
        if (!fonts.Folded || !advanced.Folded || fields["Fonts"].IsVisibleInTree() || fields["DefaultFont"].IsVisibleInTree())
        {
            throw new InvalidOperationException("Expected collapsed fonts and advanced settings.");
        }
        fonts.Expand();
        await Settle(inspector);
        if (!fields["Fonts"].IsVisibleInTree() || !fields["DefaultFont"].IsVisibleInTree() || script.IsVisibleInTree())
        {
            throw new InvalidOperationException("Opening Fonts did not isolate the native font editors.");
        }
        if (!multiple)
        {
            var binder = (LocalizedLabel)inspector.GetEditedObject();
            VerifyPropertyEdit(fields["DefaultFont"], binder.Fonts["en"]);
        }
        fonts.Fold();
        advanced.Expand();
        await Settle(inspector);
        if (!script.IsVisibleInTree() || metadata != null && !metadata.IsVisibleInTree() || fields["DefaultFont"].IsVisibleInTree() ||
            groups.Count(group => group.IsVisibleInTree()) < 4)
        {
            throw new InvalidOperationException("Advanced settings did not restore the native Node controls.");
        }
        if (!multiple)
        {
            var binder = (LocalizedLabel)inspector.GetEditedObject();
            VerifyPropertyEdit(fields["process_priority"], binder.ProcessPriority + 1);
            if (metadata?.CanAutoTranslate() != inspector.CanAutoTranslate())
            {
                throw new InvalidOperationException("Advanced settings changed Godot's translation of native controls.");
            }
        }
        VerifyPrivate(inspector);
        advanced.Fold();
        await Settle(inspector);
        if (script.IsVisibleInTree())
        {
            throw new InvalidOperationException("Closing the advanced settings left the script visible.");
        }
        GD.Print($"LOCC GODOT SECTIONS PASS multiple={multiple}");
    }

    private static void VerifyPropertyEdit(EditorProperty field, Variant value)
    {
        var target = field.GetEditedObject();
        var name = field.GetEditedProperty();
        var previous = target.Get(name).Obj;
        field.EmitChanged(name, value);
        var changed = Equals(target.Get(name).Obj, value.Obj);
        var undo = EditorInterface.Singleton.GetEditorUndoRedo();
        undo.GetHistoryUndoRedo(undo.GetObjectHistoryId(target)).Undo();
        if (!changed || !Equals(target.Get(name).Obj, previous))
        {
            throw new InvalidOperationException($"The native {name} editor did not support edit and undo.");
        }
    }

    private static void VerifyNativeFields(EditorInspector inspector)
    {
        var properties = inspector.FindChildren("*", "EditorProperty", true, false).OfType<EditorProperty>()
            .Select(property => property.GetEditedProperty().ToString()).ToArray();
        if (properties.Contains("MessageUuid") || properties.Contains("KeyHint") ||
            !properties.Contains("Fonts") || !properties.Contains("DefaultFont"))
        {
            throw new InvalidOperationException("The Inspector exposed binding data or hid native font properties.");
        }
    }

    private static void VerifyBinding(EditorInspector inspector)
    {
        if (inspector.FindChild("LocCurrentKey", true, false) is not Button key || key.Icon == null ||
            inspector.FindChild("LocCurrentSource", true, false) is not Label source)
        {
            throw new InvalidOperationException("Missing the searchable key button or its original text.");
        }
        CatalogProbe.Equal("menu.start", key.Text);
        CatalogProbe.Equal("開始", source.Text);
        CatalogProbe.Equal(LocUi.CopyKey, ((Button)inspector.FindChild("LocCopyKey", true, false)).TooltipText);
        VerifyPrivate(inspector);
        VerifyNativeFields(inspector);
        Press(inspector, "LocCopyKey");
        Press(inspector, "LocOpenInStudio");
        if (!LocStudio.Running)
        {
            throw new InvalidOperationException("The binding did not open Studio.");
        }
        var cli = LocCli.Read();
        var address = new Uri(LocStudio.Start(cli));
        var link = new Uri(LocStudio.MessageAddress(cli, Guid.Parse(CatalogProbe.PlayId.ToUpperInvariant())));
        if (link.Authority != address.Authority || link.Fragment != address.Fragment ||
            link.PathAndQuery != "/?message=" + CatalogProbe.PlayId || link.Fragment.Length != 65)
        {
            throw new InvalidOperationException("The Studio message link changed the UUID or the local session.");
        }
        var executable = Path.ChangeExtension(cli.Executable, OS.GetName() == "Windows" ? "exe" : null);
        var other = new LocCli(executable, cli.Project);
        if (new Uri(LocStudio.Start(other)).Fragment == address.Fragment)
        {
            throw new InvalidOperationException("Switching CLI reused an earlier Studio process.");
        }
        LocStudio.Stop();
    }

    private static void VerifyLanguages(EditorInterface editor, EditorInspector inspector)
    {
        var project = ProjectSettings.GlobalizePath("res://project.godot");
        var original = File.ReadAllBytes(project);
        var panel = OpenProject(editor);
        var open = (Button)inspector.FindChild("LocOpenInStudio", true, false);
        var heading = (Label)inspector.FindChild("LocTextKey", true, false);
        var advanced = (FoldableContainer)inspector.FindChild("LocAdvanced", true, false);
        var fonts = (FoldableContainer)inspector.FindChild("LocFonts", true, false);
        CatalogProbe.Equal("Advanced Settings", advanced.Title);
        CatalogProbe.Equal("Fonts", fonts.Title);
        fonts.Expand();
        CatalogProbe.Equal("Text Key", heading.Text);
        CatalogProbe.Equal("Open in Studio", open.Text);
        Choose(panel, "LocInterfaceLanguage", 1);
        CatalogProbe.Equal("文本 Key", heading.Text);
        CatalogProbe.Equal("高级设置", advanced.Title);
        CatalogProbe.Equal("字体", fonts.Title);
        CatalogProbe.Equal("在 Studio 中打开", open.Text);
        CatalogProbe.Equal("生成访问器和语言包", ((Button)panel.FindChild("LocGenerate", true, false)).Text);
        Choose(panel, "LocInterfaceLanguage", 2);
        CatalogProbe.Equal("テキストキー", heading.Text);
        CatalogProbe.Equal("詳細設定", advanced.Title);
        CatalogProbe.Equal("フォント", fonts.Title);
        if (fonts.Folded || !advanced.Folded)
        {
            throw new InvalidOperationException("Language switch reset the Inspector sections.");
        }
        fonts.Fold();
        CatalogProbe.Equal("Studio で開く", open.Text);
        CatalogProbe.Equal("アクセサーとカタログを生成", ((Button)panel.FindChild("LocGenerate", true, false)).Text);
        panel.Hide();
        CatalogProbe.Equal("開始", ((Label)inspector.FindChild("LocPreview", true, false)).Text);
        CatalogProbe.Equal("menu.start", ((Button)inspector.FindChild("LocCurrentKey", true, false)).Text);
        if (!original.SequenceEqual(File.ReadAllBytes(project)))
        {
            throw new InvalidOperationException("Changing the interface language rewrote project settings.");
        }
    }

    private static async Task Settle(Node node)
    {
        await node.ToSignal(node.GetTree(), SceneTree.SignalName.ProcessFrame);
        await node.ToSignal(node.GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private static async Task<ConfirmationDialog> OpenPicker(Control owner)
    {
        Press(owner, "LocCurrentKey");
        await Settle(owner);
        if (owner.FindChild("LocPicker", true, false) is not ConfirmationDialog { Visible: true, Unresizable: false } dialog ||
            dialog.FindChild("LocSearch", true, false) is not LineEdit search || !search.HasFocus() || !search.IsEditing())
        {
            throw new InvalidOperationException("The resizable picker did not open ready for typing.");
        }
        VerifyPrivate(owner);
        return dialog;
    }

    private static void VerifyPrivate(Control owner)
    {
        if (owner.FindChild("LocCopyId", true, false) != null || owner.FindChild("LocDetails", true, false) != null)
        {
            throw new InvalidOperationException("The Inspector still offers raw binding details.");
        }
        foreach (var control in owner.FindChildren("*", "Control", true, false).OfType<Control>())
        {
            var text = control switch
            {
                Label label => label.Text,
                Button button => button.Text,
                LineEdit input => input.Text + input.PlaceholderText,
                _ => ""
            };
            if (Regex.IsMatch(text + control.TooltipText, @"guid|uuid|[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}", RegexOptions.IgnoreCase))
            {
                throw new InvalidOperationException("Technical identity exposed by " + control.Name + ".");
            }
        }
    }

    private static void Click(Window picker, Control row, bool doubleClick = false)
    {
        var position = row.GetGlobalRect().GetCenter();
        var target = picker.IsEmbedded() ? picker.GetTree().Root : picker;
        if (target != picker)
        {
            position += picker.Position;
        }
        target.NotifyMouseEntered();
        target.PushInput(new InputEventMouseMotion { Position = position, GlobalPosition = position }, true);
        foreach (var pressed in new[] { true, false })
        {
            target.PushInput(new InputEventMouseButton
            {
                ButtonIndex = MouseButton.Left,
                Position = position,
                GlobalPosition = position,
                Pressed = pressed,
                ButtonMask = pressed ? MouseButtonMask.Left : 0,
                DoubleClick = doubleClick && pressed
            }, true);
        }
        target.NotifyMouseExited();
    }

    private static void KeyPress(Window picker, Key key, bool control = false)
    {
        picker.PushInput(new InputEventKey { Keycode = key, CtrlPressed = control, Pressed = true }, true);
        picker.PushInput(new InputEventKey { Keycode = key, CtrlPressed = control }, true);
    }

    private static string Candidate(Window picker) => ((Label)picker.FindChild("LocCandidateKey", true, false)).Text;

    private static async Task VerifySearch(EditorInspector inspector, LocalizedLabel binder)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        ProjectSettings.SetSetting("locc/generated", "res://.loc/Large");
        Press(inspector, "LocReload");
        if (inspector.FindChild("LocPreview", true, false) != null ||
            inspector.FindChild("LocOpenInStudio", true, false) != null ||
            inspector.FindChild("LocRefresh", true, false) != null)
        {
            throw new InvalidOperationException("The missing identity resolved by its obsolete key.");
        }
        var picker = await OpenPicker(inspector);
        var results = (ScrollContainer)picker.FindChild("LocResults", true, false);
        var groups = (ScrollContainer)picker.FindChild("LocNamespaces", true, false);
        var feedback = (Label)picker.FindChild("LocSearchStatus", true, false);
        var description = (Label)picker.FindChild("LocCandidateDescription", true, false);
        CatalogProbe.Equal("选择画面n00000.", description.Text);
        var rows = results.FindChildren("*", "Button", true, false).Count;
        var namespaces = groups.FindChildren("*", "Button", true, false).Count;
        if (rows is < 1 or > 50 || namespaces is < 1 or > 100 || !feedback.Text.Contains("60000", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Unbounded picker or missing count ({rows}, {namespaces}, {feedback.Text}).");
        }
        var first = (Button)results.FindChild("LocResult0", true, false);
        var title = (Label)first.FindChild("LocResultKey", true, false);
        var excerpt = (Label)first.FindChild("LocResultSource", true, false);
        if (first.Flat || !first.ButtonPressed || title.GetRect().End.Y > excerpt.Position.Y ||
            excerpt.GetRect().End.Y > first.Size.Y)
        {
            throw new InvalidOperationException("Result lines overlap or the selection has no visible background.");
        }
        CatalogProbe.Equal("n00000.menu.play", title.Text);
        CatalogProbe.Equal("開始n00000.", excerpt.Text);
        CatalogProbe.Equal("n00000.menu.play", Candidate(picker));
        KeyPress(picker, Key.Down);
        CatalogProbe.Equal("n00001.menu.play", Candidate(picker));
        KeyPress(picker, Key.Pagedown);
        if (Candidate(picker) == "n00001.menu.play")
        {
            throw new InvalidOperationException("Page Down did not advance the highlight.");
        }
        KeyPress(picker, Key.Pageup);
        CatalogProbe.Equal("n00001.menu.play", Candidate(picker));
        KeyPress(picker, Key.End);
        CatalogProbe.Equal("menu.play", Candidate(picker));
        if (results.ScrollVertical == 0)
        {
            throw new InvalidOperationException("The last key was selected offscreen.");
        }
        KeyPress(picker, Key.Up);
        var source = (Label)picker.FindChild("LocCandidate", true, false);
        if (!source.Text.EndsWith("末尾", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The candidate dropped part of the long source.");
        }
        KeyPress(picker, Key.Home);
        results.ScrollVertical = int.MaxValue;
        groups.ScrollVertical = int.MaxValue;
        await Settle(inspector);
        var last = results.FindChildren("LocResultKey", "Label", true, false).OfType<Label>()
            .Single(label => label.IsVisibleInTree() && label.Text == "menu.play");
        Click(picker, (Button)last.GetParent());
        CatalogProbe.Equal("menu.play", Candidate(picker));
        CatalogProbe.Equal("開始", source.Text);
        var group = groups.FindChildren("*", "Button", true, false).OfType<Button>()
            .Single(button => button.Visible && button.TooltipText == "n59998");
        CatalogProbe.Equal("1", ((Label)group.FindChild("LocScopeCount", true, false)).Text);
        Click(picker, group);
        CatalogProbe.Equal("n59998.menu.play", Candidate(picker));
        Set(picker, "LocSearch", "menu.play");
        CatalogProbe.Equal("n59998.menu.play", Candidate(picker));
        Press(picker, "LocAll");
        foreach (var query in new[] { " MENU.PLAY ", "開始", "选择画面", "MENU 选择画面" })
        {
            Set(picker, "LocSearch", query);
            if (!feedback.Text.Contains("60000", StringComparison.Ordinal) || !feedback.Visible)
            {
                throw new InvalidOperationException("Missing broad result count for " + query);
            }
            if (query != "MENU 选择画面")
            {
                CatalogProbe.Equal("menu.play", Candidate(picker));
            }
        }
        KeyPress(picker, Key.End, true);
        CatalogProbe.Equal("menu.play", Candidate(picker));
        Set(picker, "LocSearch", "E98DA103-D660-4CA5-8412-000000059999");
        CatalogProbe.Equal("menu.play", Candidate(picker));
        Set(picker, "LocSearch", "no matches");
        if (!picker.GetOkButton().Disabled || source.Visible || !feedback.Visible || Candidate(picker).Length > 0)
        {
            throw new InvalidOperationException("An empty search left a stale result.");
        }
        KeyPress(picker, Key.Enter);
        if (!picker.Visible)
        {
            throw new InvalidOperationException("Submitting an empty search closed the picker.");
        }
        Set(picker, "LocSearch", "menu.play");
        KeyPress(picker, Key.Escape);
        if (picker.Visible)
        {
            throw new InvalidOperationException("Escape did not cancel the picker.");
        }
        CatalogProbe.Equal(CatalogProbe.PlayId.ToUpperInvariant(), binder.MessageUuid);
        GD.Print($"LOCC GODOT SEARCH PASS 60000 messages in {started.ElapsedMilliseconds} ms with {rows} result and {namespaces} namespace buttons");
        picker = await OpenPicker(inspector);
        var path = ProjectSettings.GlobalizePath("res://.loc/Large/index.json");
        File.WriteAllText(path, """{"schemaVersion":1,"messages":[null]}""");
        Press(inspector, "LocReload");
        if (picker.Visible || inspector.FindChild("LocProjectSettings", true, false) == null ||
            inspector.FindChild("LocResults", true, false) != null)
        {
            throw new InvalidOperationException("An invalid index did not offer recovery or left selectable rows.");
        }
        VerifyPrivate(inspector);
        ProjectSettings.SetSetting("locc/generated", "res://.loc/Generated");
        Press(inspector, "LocReload");
        CatalogProbe.Equal(CatalogProbe.PlayId.ToUpperInvariant(), binder.MessageUuid);
        CatalogProbe.Equal("menu.start", ((Button)inspector.FindChild("LocCurrentKey", true, false)).Text);
    }

    private static async Task VerifyPublishedIndex(EditorInspector inspector, LocalizedLabel binder, Window picker)
    {
        Set(picker, "LocSearch", "purchase");
        var path = ProjectSettings.GlobalizePath("res://.loc/Generated/index.json");
        var original = File.ReadAllBytes(path);
        try
        {
            var index = JsonNode.Parse(original)!;
            var candidate = index["messages"]!.AsArray().Single(row => row!["id"]!.GetValue<string>() == CatalogProbe.PurchaseId)!;
            candidate["id"] = "16369eae-7ba6-43c0-862d-000000000001";
            File.WriteAllText(path, index.ToJsonString());
            Press(picker, "LocSelect");
            await Settle(inspector);
            CatalogProbe.Equal(CatalogProbe.PlayId.ToUpperInvariant(), binder.MessageUuid);
            if (inspector.FindChild("LocSelectionError", true, false) == null)
            {
                throw new InvalidOperationException("A replaced key did not report the stale selection.");
            }
            VerifyPrivate(inspector);
        }
        finally
        {
            File.WriteAllBytes(path, original);
            Press(inspector, "LocReload");
        }
        picker = await OpenPicker(inspector);
        Press(picker, "LocSelect");
        await Settle(inspector);
        CatalogProbe.Equal(CatalogProbe.PlayId.ToUpperInvariant(), binder.MessageUuid);
        CatalogProbe.Equal("menu.play", binder.KeyHint);
    }

    private static void VerifyArguments(EditorInspector inspector)
    {
        string Preview() => ((Label)inspector.FindChild("LocPreview", true, false)).Text;
        CatalogProbe.Equal("She obtained exactly one.", Preview());
        if (inspector.FindChild("LocArgument1", true, false) is not OptionButton gender ||
            gender.ItemCount != 3 || gender.GetItemText(1) != "male")
        {
            throw new InvalidOperationException("The enum argument did not expose its declared choices.");
        }
        var original = (Label)inspector.FindChild("LocCurrentSource", true, false);
        var expand = (Button)inspector.FindChild("LocExpandSource", true, false);
        if (!expand.Visible || original.MaxLinesVisible != 2 || gender.TooltipText != "enum")
        {
            throw new InvalidOperationException("The source or argument type did not use the compact layout.");
        }
        Press(inspector, "LocExpandSource");
        if (original.MaxLinesVisible != -1)
        {
            throw new InvalidOperationException("The full source is inaccessible.");
        }
        Press(inspector, "LocExpandSource");
        Set(inspector, "LocArgument0", "NaN");
        if (!Preview().Contains("count", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Invalid integer did not identify the affected argument.");
        }
        Set(inspector, "LocArgument0", "2");
        CatalogProbe.Equal("She obtained items.", Preview());
        Choose(inspector, "LocArgument1", 1);
        CatalogProbe.Equal("They obtained items.", Preview());
        Choose(inspector, "LocLocale", 1);
        CatalogProbe.Equal("入手した", Preview());
        Press(inspector, "LocReload");
        CatalogProbe.Equal("入手した", Preview());
        CatalogProbe.Equal("2", ((LineEdit)inspector.FindChild("LocArgument0", true, false)).Text);
    }

    private static async Task VerifyIndexRecovery(EditorInspector inspector)
    {
        var path = ProjectSettings.GlobalizePath("res://.loc/Generated/index.json");
        var original = File.ReadAllBytes(path);
        var index = JsonNode.Parse(original)!;
        var message = index["messages"]!.AsArray().Single(row => row!["key"]!.GetValue<string>() == "test.multi_select")!;
        var arguments = message["args"]!.AsArray();
        arguments.Add(arguments[0]!.DeepClone());
        var duplicate = index.ToJsonString();
        arguments[2]!["type"] = "string";
        foreach (var damaged in new[] { "{", duplicate, index.ToJsonString() })
        {
            try
            {
                File.WriteAllText(path, damaged);
                Press(inspector, "LocReload");
                // Let queued controls be freed before trying to restore the preview.
                await inspector.ToSignal(inspector.GetTree(), SceneTree.SignalName.ProcessFrame);
                if (inspector.FindChild("LocProjectSettings", true, false) == null ||
                    inspector.FindChild("LocCurrentKey", true, false) != null ||
                    inspector.FindChild("LocLocale", true, false) != null ||
                    inspector.FindChildren("LocClearBinding", "Button", true, false).Count != 1)
                {
                    throw new InvalidOperationException("A broken index left partial Inspector controls or duplicate details.");
                }
            }
            finally
            {
                File.WriteAllBytes(path, original);
            }
            Press(inspector, "LocReload");
            CatalogProbe.Equal("ja", ((OptionButton)inspector.FindChild("LocLocale", true, false)).Text);
            CatalogProbe.Equal("2", ((LineEdit)inspector.FindChild("LocArgument0", true, false)).Text);
            CatalogProbe.Equal("male", ((OptionButton)inspector.FindChild("LocArgument1", true, false)).Text);
            CatalogProbe.Equal("入手した", ((Label)inspector.FindChild("LocPreview", true, false)).Text);
        }
        GD.Print("LOCC GODOT INDEX RECOVERY PASS");
    }

    private static async Task VerifyCatalogDiscovery(EditorInspector inspector, LocalizedLabel binder, UndoRedo history)
    {
        var directory = ProjectSettings.GlobalizePath("res://.loc/Generated/catalogs");

        void CheckUnavailable()
        {
            if (inspector.FindChild("LocPreview", true, false) is not Label preview ||
                !preview.Text.Contains("Cannot read preview catalogs", StringComparison.Ordinal) ||
                inspector.FindChild("LocLocale", true, false) is not OptionButton { Disabled: true } ||
                inspector.FindChild("LocRetry", true, false) is not Button { Visible: true } ||
                inspector.FindChild("LocReload", true, false) is not Button { Disabled: false })
            {
                throw new InvalidOperationException("Catalog discovery did not leave a recoverable preview.");
            }
            CatalogProbe.Equal("test.multi_select", ((Button)inspector.FindChild("LocCurrentKey", true, false)).Text);
            CatalogProbe.Equal("2", ((LineEdit)inspector.FindChild("LocArgument0", true, false)).Text);
        }

        void CheckRecovered(string expected)
        {
            if (inspector.FindChild("LocLocale", true, false) is not OptionButton { Disabled: false, Text: "ja" } ||
                inspector.FindChild("LocRetry", true, false) is not Button { Visible: false })
            {
                throw new InvalidOperationException("Catalog discovery did not restore the selected locale.");
            }
            CatalogProbe.Equal("2", ((LineEdit)inspector.FindChild("LocArgument0", true, false)).Text);
            CatalogProbe.Equal(expected, ((Label)inspector.FindChild("LocPreview", true, false)).Text);
        }

        if (OperatingSystem.IsMacOS())
        {
            var permissions = File.GetUnixFileMode(directory);
            try
            {
                File.SetUnixFileMode(directory, UnixFileMode.UserExecute);
                Press(inspector, "LocReload");
                CheckUnavailable();
            }
            finally
            {
                File.SetUnixFileMode(directory, permissions);
            }
            Press(inspector, "LocRetry");
            CatalogProbe.Equal("male", ((OptionButton)inspector.FindChild("LocArgument1", true, false)).Text);
            CheckRecovered("入手した");
        }

        // A file occupying the catalog path exercises the I/O failure even on privileged hosts.
        var backup = directory + ".held";
        Directory.Move(directory, backup);
        try
        {
            File.WriteAllText(directory, "unavailable");
            Press(inspector, "LocReload");
            CheckUnavailable();
            Choose(inspector, "LocArgument1", 0);
            CheckUnavailable();
        }
        finally
        {
            File.Delete(directory);
            Directory.Move(backup, directory);
        }
        Press(inspector, "LocReload");
        CheckRecovered("彼女が入手した");

        // Confirm a different identity while catalogs are unavailable, so a dropped callback fails the test.
        var original = binder.MessageUuid;
        var picker = await OpenPicker(inspector);
        Set(picker, "LocSearch", "shop.purchase_success");
        Directory.Move(directory, backup);
        try
        {
            File.WriteAllText(directory, "unavailable");
            Press(picker, "LocSelect");
            await Settle(inspector);
            CatalogProbe.Equal(CatalogProbe.PurchaseId, binder.MessageUuid);
            CatalogProbe.Equal("shop.purchase_success", binder.KeyHint);
        }
        finally
        {
            File.Delete(directory);
            Directory.Move(backup, directory);
        }
        history.Undo();
        await Settle(inspector);
        CatalogProbe.Equal(original, binder.MessageUuid);
        GD.Print("LOCC GODOT CATALOG DISCOVERY PASS");
    }

    private static async Task VerifyCompact(EditorInterface editor, LocalizedLabel binder)
    {
        var project = (LocProject)OpenProject(editor);
        var width = Mathf.RoundToInt(editor.GetEditorScale() * 260);
        var panel = new LocBindingPanel(binder, project).View;
        var host = new Control();
        editor.GetBaseControl().AddChild(host);
        host.AddChild(panel);
        try
        {
            panel.Size = new Vector2(width, 0);
            project.Hide();
            var picker = await OpenPicker(panel);
            picker.Size = new Vector2I(LocControls.Scale(490), LocControls.Scale(360));
            Set(picker, "LocSearch", "shop");
            Set(panel, "LocArgument0", "2");
            Choose(panel, "LocLocale", 1);
            foreach (var language in new[] { 0, 1, 2 })
            {
                Choose(project, "LocInterfaceLanguage", language);
                await panel.ToSignal(panel.GetTree(), SceneTree.SignalName.ProcessFrame);
                await panel.ToSignal(panel.GetTree(), SceneTree.SignalName.ProcessFrame);
                VerifyPrivate(panel);
                CatalogProbe.Equal(LocUi.ChooseKey, picker.Title);
                CatalogProbe.Equal(LocUi.Select, picker.OkButtonText);
                CatalogProbe.Equal(LocUi.Cancel, picker.CancelButtonText);
                foreach (var name in new[] { "LocCurrentKey", "LocCurrentSource", "LocOpenInStudio", "LocCopyKey",
                    "LocClearBinding", "LocPreview", "LocArgument1" })
                {
                    var control = (Control)panel.FindChild(name, true, false);
                    var x = control.GlobalPosition.X - panel.GlobalPosition.X;
                    if (!control.IsVisibleInTree() || control.Size.X <= 0 || x < 0 || x + control.Size.X > width + 1)
                    {
                        throw new InvalidOperationException($"{name} exceeds a compact Inspector in {language} ({x}, {control.Size.X}, {width}).");
                    }
                }
                foreach (var name in new[] { "LocSearch", "LocAll", "LocRecent", "LocResults", "LocNamespaces", "LocCandidate" })
                {
                    var control = (Control)picker.FindChild(name, true, false);
                    if (!control.IsVisibleInTree() || control.Size.X <= 0 || control.Size.Y <= 0 ||
                        control.GlobalPosition.X + control.Size.X > picker.Size.X + 1 ||
                        control.GlobalPosition.Y + control.Size.Y > picker.Size.Y + 1)
                    {
                        throw new InvalidOperationException($"{name} exceeds a compact picker in {language}.");
                    }
                }
                CatalogProbe.Equal("shop", ((LineEdit)picker.FindChild("LocSearch", true, false)).Text);
                CatalogProbe.Equal("彼女が入手した", ((Label)panel.FindChild("LocPreview", true, false)).Text);
            }
            Press(picker, "LocCancel");
            GD.Print("LOCC GODOT COMPACT PASS 260 points, 3 interface languages");
        }
        finally
        {
            project.Hide();
            host.QueueFree();
        }
    }

    private static void VerifyNested(EditorInspector inspector)
    {
        var preview = (Label)inspector.FindChild("LocPreview", true, false);
        var argument = (LineEdit)inspector.FindChild("LocArgument0", true, false);
        if (argument.Text == "" || !preview.Text.StartsWith("「", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The nested argument did not default to a usable key.");
        }
        for (var i = 0; i < 2; i++)
        {
            Set(inspector, "LocArgument0", "missing.message");
            if (!preview.Text.Contains("Cannot format", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("A failed nested lookup appeared to succeed.");
            }
            Set(inspector, "LocArgument0", "menu.start");
            CatalogProbe.Equal("「Play」", preview.Text);
        }
    }

    private static async Task Setup(EditorInterface editor)
    {
        const string Host = "autoload/LocHost";
        const string Expected = "*res://addons/locc/Runtime/LocHost.cs";
        CatalogProbe.Equal(Expected, ProjectSettings.GetSetting(Host).AsString());
        editor.SetPluginEnabled("locc", false);
        if (ProjectSettings.HasSetting(Host))
        {
            throw new InvalidOperationException("Disabling the plugin left its Autoload in the game.");
        }
        const string Conflict = "*res://Main.cs";
        ProjectSettings.SetSetting(Host, Conflict);
        editor.SetPluginEnabled("locc", true);
        CatalogProbe.Equal(Conflict, ProjectSettings.GetSetting(Host).AsString());
        if (LocBuild.TryBuild("dev", (_, _) => { }, out var error) || !error.Contains("LocHost", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Export did not report the conflicting LocHost.");
        }
        editor.SetPluginEnabled("locc", false);
        CatalogProbe.Equal(Conflict, ProjectSettings.GetSetting(Host).AsString());
        ProjectSettings.Clear(Host);
        editor.SetPluginEnabled("locc", true);
        CatalogProbe.Equal("*" + ResourceUid.PathToUid(Expected[1..]), ProjectSettings.GetSetting(Host).AsString());
        editor.SetPluginEnabled("locc", false);
        if (ProjectSettings.HasSetting(Host))
        {
            throw new InvalidOperationException("Disabling the plugin left its UID Autoload in the game.");
        }
        editor.SetPluginEnabled("locc", true);
        var panel = OpenProject(editor);
        if (((OptionButton)panel.FindChild("LocInterfaceLanguage", true, false)).Selected != 2)
        {
            throw new InvalidOperationException("The local editor language did not survive a restart.");
        }
        Choose(panel, "LocInterfaceLanguage", 0);
        const string Executable = "res://.loc/配布 CLI/locc";
        const string Data = "res://.loc/新しい data";
        var directory = ProjectSettings.GlobalizePath(Data);
        if (!File.Exists(ProjectSettings.GlobalizePath(Executable)))
        {
            throw new InvalidOperationException("Use check-editor.py to prepare the disposable setup project.");
        }
        var path = System.Environment.GetEnvironmentVariable("PATH");
        try
        {
            System.Environment.SetEnvironmentVariable("PATH", "/usr/bin:/bin");
            var current = LocCli.Read();
            var start = current.Command("--version");
            if (start.WorkingDirectory != ProjectSettings.GlobalizePath("res://") ||
                !start.Environment.TryGetValue("DOTNET_NOLOGO", out var logo) || logo != "1")
            {
                throw new InvalidOperationException("Editor CLI missing project root or clean protocol environment.");
            }
            if (!current.Run("--version").Contains(LocToolchain.Version, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The editor and the sample CLI have different versions.");
            }
            ProjectSettings.SetSetting("locc/cli", "");
            Press(panel, "LocRetryProject");
            if (!Status(panel).Contains("dotnet tool install Locc.Cli", StringComparison.Ordinal) ||
                !Field<Button>(panel, "LocCopyCommand").Visible || !Field<Button>(panel, "LocOpenStudio").Disabled)
            {
                throw new InvalidOperationException("A missing project tool must name the command that installs it. " + Status(panel));
            }
            ProjectSettings.SetSetting("locc/cli", "res://.loc/missing/locc");
            Press(panel, "LocRetryProject");
            if (!Status(panel).Contains(Path.Combine(".loc", "missing", "locc"), StringComparison.Ordinal) ||
                Field<Button>(panel, "LocCopyCommand").Visible || !Field<Button>(panel, "LocOpenStudio").Disabled)
            {
                throw new InvalidOperationException("A missing CLI must be reported with its configured path. " + Status(panel));
            }
            ProjectSettings.SetSetting("locc/cli", Executable);
            ProjectSettings.SetSetting("locc/project", default);
            Press(panel, "LocRetryProject");
            if (!Status(panel).Contains("dotnet locc setup", StringComparison.Ordinal) || !Field<Button>(panel, "LocCopyCommand").Visible)
            {
                throw new InvalidOperationException("A game without settings must name the setup command. " + Status(panel));
            }
            ProjectSettings.SetSetting("locc/project", Data);
            Press(panel, "LocRetryProject");
            if (!Status(panel).Contains("新しい data", StringComparison.Ordinal) || Field<Button>(panel, "LocCopyCommand").Visible ||
                Directory.Exists(directory))
            {
                throw new InvalidOperationException("Missing data must be reported and never initialized. " + Status(panel));
            }
            LocCli.Read().Run("project", "init", "--source", "en", "--targets", "ja");
            Press(panel, "LocRetryProject");
            CatalogProbe.Equal(LocUi.EmptySource, Status(panel));
            if (!Field<Label>(panel, "LocTool").Text.Contains(Executable, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The project window must show an explicit CLI path.");
            }
            if (LocCli.HasSourceFiles(directory) || !Field<Button>(panel, "LocGenerate").Disabled)
            {
                throw new InvalidOperationException("An empty project cannot be generated.");
            }
            Choose(panel, "LocInterfaceLanguage", 1);
            CatalogProbe.Equal(LocUi.EmptySource, Status(panel));
            Choose(panel, "LocInterfaceLanguage", 0);
            var dialog = await OpenSource(panel, "LocCreateSource");
            Set(dialog, "LocSourceKey", "bad key");
            PutText(dialog, "LocSourceText", "--Play \"開始\"");
            await SaveSource(dialog);
            if (LocCli.HasSourceFiles(directory) || !SourceStatus(dialog).Contains("E-", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("A failed first add should keep the draft and allow correction.");
            }
            CatalogProbe.Equal("--Play \"開始\"", Field<TextEdit>(dialog, "LocSourceText").Text);
            Press(dialog, "LocSourceClose");
            var discard = (ConfirmationDialog)dialog.FindChild("LocDiscardDraft", true, false);
            discard.GetOkButton().EmitSignal(BaseButton.SignalName.Pressed);
            await Settle(panel);
            // Keep the initial accessor absent for the foreign-file publication test below.
            LocCli.Read().Run("message", "add", "title.start", "--text=--Play \"開始\"");
            if (File.Exists(LocCli.Accessors))
            {
                throw new InvalidOperationException("Generated scripts without an explicit request.");
            }
            Press(panel, "LocRetryProject");
            Generate(panel);
            Studio(editor, panel);
        }
        finally
        {
            System.Environment.SetEnvironmentVariable("PATH", path);
        }
    }

    private static void Studio(EditorInterface editor, Window panel)
    {
        static int Start(Window dialog)
        {
            Press(dialog, "LocOpenStudio");
            if (!LocStudio.Running)
            {
                throw new InvalidOperationException("The project dialog did not start Studio.");
            }
            var address = LocStudio.Start(LocCli.Read());
            var uri = new Uri(address);
            Press(dialog, "LocOpenStudio");
            if (uri.Host != "127.0.0.1" || uri.Fragment.Length != 65 || address != LocStudio.Start(LocCli.Read()))
            {
                throw new InvalidOperationException("Studio did not reuse its local session.");
            }
            using var client = new TcpClient(uri.Host, uri.Port);
            return uri.Port;
        }

        static void VerifyClosed(int port)
        {
            using var client = new TcpClient();
            try
            {
                client.Connect("127.0.0.1", port);
            }
            catch (SocketException)
            {
                return;
            }
            throw new InvalidOperationException("Studio remained reachable after stopping it.");
        }

        var token = new string('a', 64);
        foreach (var prefix in new[] { "https://example.org/", "http://127.0.0.1:8123@evil.invalid/", "http://127.0.0.1:8123/path" })
        {
            try
            {
                LocStudio.ReadSession(JsonSerializer.Serialize(new { success = true, url = prefix + "#" + token }));
            }
            catch (InvalidOperationException error) when (!error.Message.Contains(token, StringComparison.Ordinal))
            {
                continue;
            }
            throw new InvalidOperationException("Studio accepted a foreign address.");
        }
        var port = Start(panel);
        Press(panel, "LocStopStudio");
        VerifyClosed(port);
        port = Start(panel);
        ((ISerializationListener)panel.GetParent()).OnBeforeSerialize();
        VerifyClosed(port);
        port = Start(panel);
        editor.SetPluginEnabled("locc", false);
        VerifyClosed(port);
        editor.SetPluginEnabled("locc", true);
        panel = OpenProject(editor);
        var data = Setting("project");
        ProjectSettings.SetSetting("locc/project", "res://.loc/missing");
        Press(panel, "LocOpenStudio");
        if (LocStudio.Running || !Status(panel).Contains("Cannot start Studio", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Studio did not handle failed startup.");
        }
        ProjectSettings.SetSetting("locc/project", data);
        File.WriteAllText(ProjectSettings.GlobalizePath("res://.loc/studio.port"), Start(panel).ToString());
    }

    private static void Generate(Window panel)
    {
        var accessors = LocCli.Accessors;
        var generated = LocCli.Generated;
        var index = Path.Combine(generated, "index.json");
        var english = ProjectSettings.GlobalizePath("res://catalogs/en/common.json");
        var japanese = ProjectSettings.GlobalizePath("res://catalogs/ja/common.json");
        File.WriteAllText(accessors, "// handwritten");
        Press(panel, "LocGenerate");
        CatalogProbe.Equal("// handwritten", File.ReadAllText(accessors));
        if (File.Exists(index) || File.Exists(english) || !Status(panel).Contains("L.g.cs", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Generation did not reject a foreign C# file. " + Status(panel));
        }
        File.Delete(accessors);
        Press(panel, "LocGenerate");
        if (!File.Exists(index) || !File.ReadAllText(accessors).Contains("Start()", StringComparison.Ordinal) ||
            !File.Exists(english) || !File.Exists(japanese))
        {
            throw new InvalidOperationException("Generation did not publish the project. " + Status(panel));
        }
        var previous = File.ReadAllBytes(index);
        using var document = JsonDocument.Parse(previous);
        var entry = document.RootElement.GetProperty("messages").EnumerateArray().Single();
        CatalogProbe.Equal("title.start", entry.GetProperty("key").GetString()!);
        CatalogProbe.Equal("--Play \"開始\"", entry.GetProperty("text").GetString()!);
        var savedCatalog = File.ReadAllBytes(japanese);
        var savedManifest = File.ReadAllBytes(Path.Combine(generated, "build-manifest.json"));
        LocCli.Read().Run("translation", "edit", "title.start", "--locale", "ja", "--text", "開始", "--by", "Sample");
        // Only the Japanese translation changed. The unchanged files are still part of the generation.
        VerifyConcurrentEdit(accessors, true);
        VerifyConcurrentEdit(english, true, delete: true);
        if (!savedCatalog.SequenceEqual(File.ReadAllBytes(japanese)) ||
            !savedManifest.SequenceEqual(File.ReadAllBytes(Path.Combine(generated, "build-manifest.json"))))
        {
            throw new InvalidOperationException("A concurrent edit left a partially published translation.");
        }
        Press(panel, "LocGenerate");
        if (savedCatalog.SequenceEqual(File.ReadAllBytes(japanese)))
        {
            throw new InvalidOperationException("A translation-only generation did not update its catalog.");
        }
        ProjectSettings.SetSetting("locc/project", "res://.loc/次の data");
        LocCli.Read().Run("project", "init", "--source", "ja");
        LocCli.Read().Run("message", "add", "title.retry", "--text", "やり直す");
        Press(panel, "LocRetryProject");
        var note = Path.Combine(Path.GetDirectoryName(english)!, "notes.txt");
        File.WriteAllText(note, "keep me");
        foreach (var path in new[] { accessors, english, japanese })
        {
            var contents = File.ReadAllBytes(path);
            File.WriteAllText(path, "edited");
            Press(panel, "LocGenerate");
            CatalogProbe.Equal("edited", File.ReadAllText(path));
            if (!previous.SequenceEqual(File.ReadAllBytes(index)) || !Status(panel).Contains(Path.GetFileName(path), StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Generation failed to protect " + path + ". " + Status(panel));
            }
            File.WriteAllBytes(path, contents);
        }
        VerifyConcurrentEdit(accessors, true);
        VerifyConcurrentEdit(accessors, false);
        VerifyConcurrentEdit(index, true);
        if (!previous.SequenceEqual(File.ReadAllBytes(index)) || !File.Exists(english))
        {
            throw new InvalidOperationException("A failed publication changed the previous generation.");
        }
        Press(panel, "LocGenerate");
        CatalogProbe.Equal("keep me", File.ReadAllText(note));
        if (File.Exists(english) || Directory.Exists(Path.Combine(generated, "catalogs", "en")) ||
            !File.ReadAllText(accessors).Contains("Retry()", StringComparison.Ordinal) ||
            !File.ReadAllBytes(japanese).SequenceEqual(File.ReadAllBytes(Path.Combine(generated, "catalogs", "ja", "common.json"))))
        {
            throw new InvalidOperationException("Regeneration left a stale locale, catalog or script. " + Status(panel));
        }
    }

    private static void VerifyConcurrentEdit(string path, bool existing, bool delete = false)
    {
        var original = File.ReadAllBytes(path);
        if (!existing)
        {
            File.Delete(path);
        }
        using var stage = new LocStage();
        stage.Prepare(LocCli.Read());
        if (delete)
        {
            File.Delete(path);
        }
        else
        {
            File.WriteAllText(path, "concurrent edit");
        }
        try
        {
            stage.Publish();
        }
        catch (IOException)
        {
            if (delete && File.Exists(path))
            {
                throw new InvalidOperationException("Publication restored an externally deleted file.");
            }
            if (!delete)
            {
                CatalogProbe.Equal("concurrent edit", File.ReadAllText(path));
            }
            File.WriteAllBytes(path, original);
            return;
        }
        throw new InvalidOperationException("Publication ignored a concurrent change to " + path);
    }

    private static string Setting(string key) => ProjectSettings.GetSetting("locc/" + key, "").AsString();

    private static string Status(Window panel) => ((Label)panel.FindChild("LocStatus", true, false)).Text;

    private static void Choose(Node panel, string name, int row)
    {
        var options = panel.FindChild(name, true, false) as OptionButton ??
            throw new InvalidOperationException("Missing editor choice " + name);
        options.Select(row);
        options.EmitSignal(OptionButton.SignalName.ItemSelected, row);
    }

    private static void Set(Node panel, string name, string text)
    {
        var input = panel.FindChild(name, true, false) as LineEdit ??
            throw new InvalidOperationException("Missing project field " + name);
        input.Text = text;
        input.EmitSignal(LineEdit.SignalName.TextChanged, text);
    }

    private static void Press(Node panel, string name)
    {
        var button = panel.FindChild(name, true, false) as Button ??
            throw new InvalidOperationException("Missing project action " + name);
        if (button.Disabled)
        {
            throw new InvalidOperationException(name + " disabled. " + (panel is Window window ? Status(window) : ""));
        }
        button.EmitSignal(BaseButton.SignalName.Pressed);
    }

    private static Window OpenProject(EditorInterface editor)
    {
        var root = editor.GetBaseControl().GetTree().Root;
        foreach (var menu in root.FindChildren("*", "PopupMenu", true, false).OfType<PopupMenu>())
        {
            for (var i = 0; i < menu.ItemCount; i++)
            {
                if (menu.GetItemText(i) == "Locc Project…")
                {
                    menu.EmitSignal(PopupMenu.SignalName.IndexPressed, i);
                    return root.FindChildren("LocProject", "Window", true, false).OfType<Window>().Single(dialog => dialog.Visible);
                }
            }
        }
        throw new InvalidOperationException("Missing Project > Tools > Locc Project menu item.");
    }
}
#endif
