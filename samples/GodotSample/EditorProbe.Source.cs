#if TOOLS
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Locc.Samples;

namespace Locc.Gdt.Samples;

internal static partial class EditorProbe
{
    private static async Task CrossEdit(Main scene)
    {
        var root = ProjectSettings.GlobalizePath("res://.loc/cross");
        if (!Directory.Exists(root))
        {
            throw new InvalidOperationException("Missing disposable game marker.");
        }
        var editor = EditorInterface.Singleton;
        var inspector = editor.GetInspector();
        var binder = scene.GetNode<LocalizedLabel>("Plain/Binder");
        var original = binder.MessageUuid;
        editor.InspectObject(binder);
        await Settle(inspector);
        var dialog = await OpenSource(inspector, "LocEditSource");
        CatalogProbe.Equal("開始", Field<TextEdit>(dialog, "LocSourceText").Text);
        PutText(dialog, "LocSourceDesc", "Godot draft");
        File.WriteAllText(Path.Combine(root, "ready"), original);
        var timeout = DateTime.UtcNow.AddMinutes(3);
        while (!File.Exists(Path.Combine(root, "continue")))
        {
            if (DateTime.UtcNow > timeout)
            {
                throw new TimeoutException("Waiting for the Unity edit.");
            }
            await Task.Delay(50);
        }
        await SaveSource(dialog);
        if (!SourceStatus(dialog).Contains("E-CONFLICT", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The stale Inspector did not show a conflict. " + SourceStatus(dialog));
        }
        CatalogProbe.Equal("Godot draft", Field<TextEdit>(dialog, "LocSourceDesc").Text);
        Press(dialog, "LocKeepEdits");
        CatalogProbe.Equal("スタート", Field<TextEdit>(dialog, "LocSourceText").Text);
        await SaveSource(dialog);
        RequireSaved(dialog);
        CatalogProbe.Equal(original, binder.MessageUuid);
        Press(dialog, "LocSourceClose");
        GD.Print("LOCC GODOT CROSS PASS");
    }

    private static async Task VerifySourceEditor(Main scene)
    {
        var editor = EditorInterface.Singleton;
        var inspector = editor.GetInspector();
        var binder = scene.GetNode<LocalizedLabel>("Plain/Binder");
        var other = scene.GetNode<LocalizedLabel>("Rich/Binder");
        var unsaved = editor.GetUnsavedScenes();
        var originalId = binder.MessageUuid;
        var cli = LocCli.Read();
        var compiled = ProjectSettings.GlobalizePath("res://.godot/locc/compiled/LoccGodot.dll");
        editor.InspectObject(binder);
        await Settle(inspector);
        var config = Path.Combine(cli.Project, "loc.json");
        File.Move(config, config + ".held");
        try
        {
            Press(inspector, "LocReload");
            if (inspector.FindChild("LocCurrentKey", true, false) != null ||
                !Field<Button>(inspector, "LocEditSource").Disabled)
            {
                throw new InvalidOperationException("The Inspector kept a cached definition for a missing project.");
            }
        }
        finally
        {
            File.Move(config + ".held", config);
            Press(inspector, "LocReload");
        }

        var dialog = await OpenSource(inspector, "LocEditSource");
        CatalogProbe.Equal("menu.play", Field<LineEdit>(dialog, "LocSourceKey").Text);
        CatalogProbe.Equal("開始", Field<TextEdit>(dialog, "LocSourceText").Text);
        if (!Field<Label>(dialog, "LocSourceUndo").Text.Contains("Git", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Missing Git rollback notice.");
        }
        var file = Path.Combine(cli.Project, "messages/menu.json");
        var initial = File.ReadAllBytes(file);
        PutText(dialog, "LocSourceText", "First\n🎁開始 {");
        await Settle(dialog);
        if (!initial.SequenceEqual(File.ReadAllBytes(file)))
        {
            throw new InvalidOperationException("Typing wrote localization data.");
        }
        await SaveSource(dialog);
        var text = Field<TextEdit>(dialog, "LocSourceText");
        if (!SourceStatus(dialog).Contains("E-SYNTAX", StringComparison.Ordinal) || text.GetCaretLine() != 1 || text.GetCaretColumn() != 5)
        {
            throw new InvalidOperationException("The source editor lost the compiler location. " + SourceStatus(dialog));
        }
        CatalogProbe.Equal("First\n🎁開始 {", text.Text);
        PutText(dialog, "LocSourceText", "冒険へ");
        PutText(dialog, "LocSourceDesc", "Title button");
        editor.InspectObject(other);
        await Settle(dialog);
        if (!dialog.Visible)
        {
            throw new InvalidOperationException("Changing the Inspector disposed an independent source draft.");
        }
        await SaveSource(dialog);
        RequireSaved(dialog);
        if (File.Exists(compiled))
        {
            throw new InvalidOperationException("A text-only edit recompiled the project.");
        }
        CatalogProbe.Equal("menu.play", binder.KeyHint);
        CatalogProbe.Equal(CatalogProbe.PurchaseId, other.MessageUuid);
        Press(dialog, "LocSourceClose");
        editor.InspectObject(binder);
        await Settle(inspector);
        CatalogProbe.Equal("冒険へ", Field<Label>(inspector, "LocCurrentSource").Text);

        dialog = await OpenSource(inspector, "LocEditSource");
        PutText(dialog, "LocSourceDesc", "My note");
        cli.Run("message", "move", "menu.play", "menu.start");
        cli.Run("message", "add", "menu.play", "--text", "Replacement");
        await SaveSource(dialog);
        if (!SourceStatus(dialog).Contains("E-CONFLICT", StringComparison.Ordinal) ||
            !Field<Label>(dialog, "LocLatestSource").Text.Contains("menu.start", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Missing conflict comparison. " + SourceStatus(dialog));
        }
        CatalogProbe.Equal("My note", Field<TextEdit>(dialog, "LocSourceDesc").Text);
        Press(dialog, "LocKeepEdits");
        CatalogProbe.Equal("menu.start", Field<LineEdit>(dialog, "LocSourceKey").Text);
        Set(dialog, "LocSourceKey", "menu.begin");
        await SaveSource(dialog);
        RequireSaved(dialog);
        Press(dialog, "LocSourceClose");
        await Settle(inspector);
        CatalogProbe.Equal("menu.begin", Field<Button>(inspector, "LocCurrentKey").Text);
        CatalogProbe.Equal("menu.play", binder.KeyHint);
        CatalogProbe.Equal(originalId, binder.MessageUuid);
        if (!cli.Run("message", "get", originalId).Contains("My note", StringComparison.Ordinal) ||
            cli.Run("message", "get", "menu.play").Contains("My note", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("A reused key redirected the source write.");
        }
        await CreateSource(inspector);
        if (!File.Exists(compiled))
        {
            throw new InvalidOperationException("The updated accessors were not compiled.");
        }
        CatalogProbe.Equal(originalId, binder.MessageUuid);
        CatalogProbe.Equal("menu.play", binder.KeyHint);
        await VerifyGeneratedSource(editor, other);
        if (!unsaved.SequenceEqual(editor.GetUnsavedScenes()))
        {
            throw new InvalidOperationException("Source authoring changed scene bindings.");
        }
        GD.Print("LOCC GODOT SOURCE PASS");
    }

    private static async Task VerifyGeneratedSource(EditorInterface editor, LocalizedLabel binder)
    {
        var file = Path.Combine(LocCli.Read().Project, "messages/shop.json");
        var original = File.ReadAllBytes(file);
        try
        {
            File.WriteAllText(file, File.ReadAllText(file).Replace("\"namespace\":", "\"generated\":true, \"namespace\":"));
            editor.InspectObject(binder);
            var inspector = editor.GetInspector();
            await Settle(inspector);
            var dialog = await OpenSource(inspector, "LocEditSource");
            if (Field<LineEdit>(dialog, "LocSourceKey").Editable || Field<TextEdit>(dialog, "LocSourceText").Editable ||
                Field<Button>(dialog, "LocSourceSave").Visible || !dialog.FindChildren("*", "Label", true, false)
                    .OfType<Label>().Any(l => l.Text.Contains("locc message sync") && l.Text.Contains("messages/shop.json")))
            {
                throw new InvalidOperationException("The generated source is editable or missing upstream guidance.");
            }
            Press(dialog, "LocSourceClose");
        }
        finally
        {
            File.WriteAllBytes(file, original);
        }
    }

    private static async Task CreateSource(EditorInspector inspector)
    {
        var dialog = await OpenSource(inspector, "LocNewSource");
        Set(dialog, "LocSourceKey", "dialogue.reward");
        PutText(dialog, "LocSourceText", "獲得 {$__type :integer} / {$quality}");
        PutText(dialog, "LocSourceDesc", "Loot");
        Press(dialog, "LocAddParameter");
        Set(dialog, "LocParamName0", "__type");
        Choose(dialog, "LocParamType0", 1);
        PutText(dialog, "LocParamDesc0", "Item count");
        Press(dialog, "LocAddExample0");
        PutText(dialog, "LocExample0_0", "9223372036854775807");
        Press(dialog, "LocAddParameter");
        Set(dialog, "LocParamName1", "quality");
        Choose(dialog, "LocParamType1", 2);
        Choose(dialog, "LocParamUsage1", 2);
        Press(dialog, "LocAddValue1");
        PutText(dialog, "LocValue1_0", "common");
        Press(dialog, "LocAddValue1");
        PutText(dialog, "LocValue1_1", "rare");

        var accessors = LocCli.Accessors;
        var original = File.ReadAllBytes(accessors);
        var index = Path.Combine(LocCli.Generated, "index.json");
        var snapshot = File.ReadAllBytes(index);
        try
        {
            File.AppendAllText(accessors, "// local change");
            await SaveSource(dialog);
            if (!SourceStatus(dialog).Contains("L.g.cs", StringComparison.Ordinal) ||
                !snapshot.SequenceEqual(File.ReadAllBytes(index)))
            {
                throw new InvalidOperationException("Failed generation dropped the last valid preview. " + SourceStatus(dialog));
            }
            CatalogProbe.Equal(LocUi.RetryGeneration, Field<Button>(dialog, "LocSourceSave").Text);
        }
        finally
        {
            File.WriteAllBytes(accessors, original);
        }
        var fail = ProjectSettings.GlobalizePath("res://.loc/fail-build");
        File.WriteAllText(fail, "");
        try
        {
            await SaveSource(dialog);
            if (!SourceStatus(dialog).Contains("Expected temporary compile failure", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("C# failure was not reported. " + SourceStatus(dialog));
            }
        }
        finally
        {
            File.Delete(fail);
        }
        var published = File.GetLastWriteTimeUtc(index);
        Press(dialog, "LocSourceSave");
        var cancel = Field<Button>(dialog, "LocSourceClose");
        if (cancel.Disabled || cancel.Text != "Cancel build")
        {
            throw new InvalidOperationException("The editor was trapped in a modal build.");
        }
        Press(dialog, "LocSourceClose");
        await AwaitIdle(dialog);
        if (!SourceStatus(dialog).Contains("canceled", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Canceling compilation did not offer a retry.");
        }
        await SaveSource(dialog);
        RequireSaved(dialog);
        if (published != File.GetLastWriteTimeUtc(index))
        {
            throw new InvalidOperationException("Retrying the C# build generated the catalogs again.");
        }
        if (!File.ReadAllText(accessors).Contains("Reward(", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Missing generated method for a new message.");
        }
        CatalogProbe.Equal("__type", Field<LineEdit>(dialog, "LocParamName0").Text);
        CatalogProbe.Equal("9223372036854775807", Field<TextEdit>(dialog, "LocExample0_0").Text);
        CatalogProbe.Equal("rare", Field<TextEdit>(dialog, "LocValue1_1").Text);
        Press(dialog, "LocSourceClose");
        await Settle(inspector);
        CatalogProbe.Equal("menu.begin", Field<Button>(inspector, "LocCurrentKey").Text);
    }

    private static T Field<T>(Node owner, string name) where T : Control
    {
        return owner.FindChild(name, true, false) as T ??
            throw new InvalidOperationException($"Missing {name} in the source editor.");
    }

    private static void PutText(Node owner, string name, string text)
    {
        var edit = Field<TextEdit>(owner, name);
        edit.Text = text;
        edit.EmitSignal(TextEdit.SignalName.TextChanged);
    }

    private static async Task<Window> OpenSource(Node owner, string action)
    {
        Press(owner, action);
        var window = owner.GetTree().Root.FindChildren("LocSourceDialog", "Window", true, false).OfType<Window>().Single(w => w.Visible);
        if (action == "LocEditSource" && Field<Button>(window, "LocSourceClose").Disabled)
        {
            CatalogProbe.Equal(LocUi.Loading, SourceStatus(window));
        }
        await AwaitIdle(window);
        return window;
    }

    private static string SourceStatus(Window dialog) => Field<Label>(dialog, "LocSourceStatus").Text;

    private static async Task AwaitIdle(Window dialog)
    {
        var close = Field<Button>(dialog, "LocSourceClose");
        while (close.Disabled || close.Text == "Cancel build")
        {
            await dialog.ToSignal(dialog.GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        await Settle(dialog);
    }

    private static async Task SaveSource(Window dialog)
    {
        Press(dialog, "LocSourceSave");
        if (!Field<Button>(dialog, "LocSourceSave").Disabled)
        {
            throw new InvalidOperationException("Save did not disable duplicate submission.");
        }
        await AwaitIdle(dialog);
    }

    private static void RequireSaved(Window dialog)
    {
        if (!SourceStatus(dialog).Contains(LocUi.SourceSaved, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Could not save the source. " + SourceStatus(dialog));
        }
    }
}
#endif
