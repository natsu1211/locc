using System;
using System.Threading.Tasks;
using Godot;
using Locc.Samples;

namespace Locc.Gdt.Samples;

[Tool]
public partial class Main : VBoxContainer
{
    public override async void _Ready()
    {
        try
        {
#if TOOLS
            var args = OS.GetCmdlineUserArgs();
            if (Engine.IsEditorHint())
            {
                if (Array.IndexOf(args, "--locc-editor") >= 0)
                {
                    await Refresh();
                    await EditorProbe.Run(this);
                    GD.Print("LOCC GODOT EDITOR PASS");
                    GetTree().Quit();
                }
                return;
            }
            if (Array.IndexOf(args, "--locc-rename") >= 0)
            {
                var host = GetNode<LocHost>("/root/LocHost");
                await host.Localizer.LoadAsync("en");
                await Refresh();
                CatalogProbe.Equal("Other", host.Localizer.Format("menu.play"));
                CatalogProbe.Equal("Play", GetNode<Label>("Plain").Text);
                GD.Print("LOCC GODOT RENAME PASS");
                GetTree().Quit();
                return;
            }
#endif
            await RunSample();
            GD.Print("LOCC GODOT PASS");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError("LOCC GODOT FAIL " + error);
            GetTree().Quit(1);
        }
    }

    private async Task RunSample()
    {
        CatalogProbe.VerifyReader();
        var host = GetNode<LocHost>("/root/LocHost");
        var plain = GetNode<Label>("Plain");
        var rich = GetNode<RichTextLabel>("Rich");
        var binding = rich.GetNode<LocalizedLabel>("Binder");
        binding.Bind(CatalogProbe.Purchase());
        var changes = 0;
        host.Refreshed += () => changes++;
        foreach (var locale in new[] { "en", "ja", "ja", "en" })
        {
            await host.Localizer.LoadAsync(locale);
            await Refresh();
            CatalogProbe.Verify(host.Localizer, locale);
            CatalogProbe.Equal(locale == "en" ? "Play" : "開始", plain.Text);
            var font = plain.GetThemeFont("font");
            CatalogProbe.Equal(locale == "en" ? "English" : "Original", font.ResourceName);
            CatalogProbe.Equal(locale == "en" ? "English" : "Fallback", rich.GetThemeFont("normal_font").ResourceName);
            if (locale == "en")
            {
                VerifyFallback(font);
            }
            var expected = locale == "en"
                ? "You obtained " + CatalogProbe.Untrusted + "!"
                : CatalogProbe.Untrusted + "を入手しました！";
            CatalogProbe.Equal(expected, rich.GetParsedText());
        }
        if (changes != 4 || plain.AutoTranslateMode != AutoTranslateModeEnum.Disabled ||
            rich.AutoTranslateMode != AutoTranslateModeEnum.Disabled)
        {
            throw new InvalidOperationException("Missed a refresh or left engine translation enabled.");
        }
        var menu = plain.GetNode<LocalizedLabel>("Binder");
        await host.Localizer.LoadAsync("ja");
        plain.ProcessMode = ProcessModeEnum.Disabled;
        await Refresh();
        CatalogProbe.Equal("Play", plain.Text);
        CatalogProbe.Equal("Original", plain.GetThemeFont("font").ResourceName);
        if (plain.AutoTranslateMode != AutoTranslateModeEnum.Inherit)
        {
            throw new InvalidOperationException("The disabled binder still owns its target.");
        }
        menu.Bind(L.Test.Literal());
        CatalogProbe.Equal("Play", plain.Text);
        plain.ProcessMode = ProcessModeEnum.Inherit;
        CatalogProbe.Equal("1,200枚", plain.Text);
        menu.Bind(L.Menu.Play());
        await host.Localizer.LoadAsync("en");
        await Refresh();

        rich.RemoveChild(binding);
        try
        {
            if (rich.HasThemeFontOverride("normal_font"))
            {
                throw new InvalidOperationException("Detached binder left a font override.");
            }
            await host.Localizer.LoadAsync("ja");
            await Refresh();
            CatalogProbe.Equal("You obtained " + CatalogProbe.Untrusted + "!", rich.GetParsedText());
        }
        finally
        {
            rich.AddChild(binding);
        }
        CatalogProbe.Equal(CatalogProbe.Untrusted + "を入手しました！", rich.GetParsedText());
        await VerifyReuse(host, plain, rich);
    }

    private async Task VerifyReuse(LocHost host, Label plain, RichTextLabel rich)
    {
        var menu = plain.GetNode<LocalizedLabel>("Binder");
        var binding = rich.GetNode<LocalizedLabel>("Binder");
        await host.Localizer.LoadAsync("en");
        await Refresh();
        await host.Localizer.LoadAsync("ja");
        plain.ProcessMode = ProcessModeEnum.Disabled;
        menu.Bind(L.Test.Literal());
        plain.ProcessMode = ProcessModeEnum.Inherit;
        rich.RemoveChild(binding);
        rich.AddChild(binding);
        binding.Bind(L.Menu.Play());
        CatalogProbe.Equal("1,200枚", plain.Text);
        CatalogProbe.Equal("開始", rich.GetParsedText());
        plain.Text = "Recycled";
        rich.AddText("!");
        await Refresh();
        CatalogProbe.Equal("Recycled", plain.Text);
        CatalogProbe.Equal("開始!", rich.GetParsedText());

        await host.Localizer.LoadAsync("ja");
        binding.Bind(L.Test.Literal());
        rich.AddText("!");
        await Refresh();
        CatalogProbe.Equal("1,200枚", plain.Text);
        CatalogProbe.Equal("1,200枚!", rich.GetParsedText());

        await host.Localizer.LoadAsync("ja");
        await Refresh();
        CatalogProbe.Equal("1,200枚", rich.GetParsedText());
    }

    internal static void VerifyFallback(Font font)
    {
        CatalogProbe.Equal("Fallback", font.Fallbacks[0].ResourceName);
        if (OS.GetName() == "macOS")
        {
            foreach (var glyph in "開始")
            {
                if (!font.Fallbacks[0].HasChar(glyph) || !font.HasChar(glyph))
                {
                    throw new InvalidOperationException("Missing mapped Japanese glyph " + glyph);
                }
            }
        }
    }

    private async Task Refresh()
    {
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }
}
