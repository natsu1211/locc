using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Locc.Cli;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        private string Game => Path.Combine(_root, "Game 日本語");

        private static string ProductVersion => typeof(Localizer).Assembly.GetName().Version!.ToString(3);

        private void PrepareGame(string engine)
        {
            Directory.CreateDirectory(Game);
            if (engine == "unity")
            {
                Directory.CreateDirectory(Path.Combine(Game, "Assets"));
                Directory.CreateDirectory(Path.Combine(Game, "Packages"));
                File.WriteAllText(Path.Combine(Game, "Packages/manifest.json"),
                    """{"dependencies":{"existing":"2.0.0"},"testables":["existing"]}""");
                return;
            }
            // Keep CLI tests offline. The delivery check also compiles a real Godot.NET.Sdk project.
            var sdk = Directory.CreateDirectory(Path.Combine(_root, "test-sdk/Godot.NET.Sdk/Sdk"));
            File.WriteAllText(Path.Combine(sdk.FullName, "Sdk.props"), "<Project />");
            File.WriteAllText(Path.Combine(sdk.FullName, "Sdk.targets"), """
                <Project>
                    <Target Name="Restore" />
                    <Target Name="Build">
                        <Error Condition="!Exists('addons/locc/lib/Locc.Runtime.dll')" Text="Missing Runtime" />
                        <Error Condition="Exists('Broken.cs')" File="$(MSBuildProjectDirectory)/Broken.cs" Text="Broken game code" />
                        <Touch Files="compiled" AlwaysCreate="true" />
                    </Target>
                </Project>
                """);
            File.WriteAllText(Path.Combine(Game, "Game.csproj"),
                """<Project Sdk="Godot.NET.Sdk" DefaultTargets="Build"><!--keep--><PropertyGroup /></Project>""");
            File.WriteAllText(Path.Combine(Game, "project.godot"),
                "config_version=5\r\n[autoload]\r\nGlobal=\"*res://Global.cs\"\r\n[editor_plugins]\r\n" +
                "enabled=PackedStringArray(\"res://addons/other/plugin.cfg\")\r\n[display]\r\n; keep\r\n");
        }

        private JsonObject SetupGame(string engine, int expected = 0, bool dryRun = false)
        {
            var args = new[] { "setup", engine, "--project", _project };
            return FromGame(expected, dryRun ? args.Append("--dry-run").ToArray() : args);
        }

        private Dictionary<string, string> GameFiles()
        {
            return Directory.GetFiles(Game, "*", SearchOption.AllDirectories)
                .ToDictionary(file => Path.GetRelativePath(Game, file).Replace('\\', '/'), Hash);
        }

        private void ExpectCurrentAdapter(string engine)
        {
            var folder = Path.Combine(Game, Adapter.Folder(engine));
            var expected = AdapterFiles(engine);
            var installed = Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
                .Select(file => Path.GetRelativePath(folder, file).Replace('\\', '/'));
            Assert.That(installed, Is.EquivalentTo(expected.Keys));
            foreach (var (name, bytes) in expected)
            {
                Assert.That(File.ReadAllBytes(Path.Combine(folder, name)).AsSpan().SequenceEqual(bytes), Is.True, name);
            }
        }

        [TestCase("unity", "")]
        [TestCase("unity", "/Data")]
        [TestCase("godot", "/Data")]
        public void Setup_DataInsideAdapter_IsRefused(string engine, string directory)
        {
            PrepareGame(engine);
            var before = GameFiles();
            _project = Path.Combine(Game, Adapter.Folder(engine) + directory);
            var result = FromGame(1, "setup", engine, "--project", _project, "--source", "ja", "--targets", "en");
            Assert.That(Diagnostic(result, "E-SETUP")["message"]!.ToString(), Does.Contain(Adapter.Folder(engine)));
            Assert.That(GameFiles(), Is.EqualTo(before));
        }

        [TestCase("unity", "Assets/LoccGenerated/L.g.cs", "Assets/LoccGenerated/Resources/Locc/en.bytes", "Library/Locc/generated")]
        [TestCase("godot", "Generated/L.g.cs", "catalogs/en/common.json", ".godot/locc/dev")]
        public void Setup_NewHost_PreviewsInstallsAndReplays(string engine, string code, string catalog, string generated)
        {
            PrepareGame(engine);
            var before = GameFiles();
            var preview = SetupGame(engine, dryRun: true)["operation"]!;
            Assert.That(preview["dryRun"]!.GetValue<bool>(), Is.True);
            Assert.That(preview["files"]!.AsArray().Select(f => f!.ToString()), Does.Contain(code));
            Assert.That(GameFiles(), Is.EqualTo(before));
            Assert.That(Directory.Exists(Path.Combine(Game, generated)), Is.False);
            var written = SetupGame(engine)["operation"]!;
            Assert.That(written["dryRun"]!.GetValue<bool>(), Is.False);
            Assert.That(written["files"]!.ToJsonString(), Is.EqualTo(preview["files"]!.ToJsonString()));
            Assert.That(Hash(Path.Combine(Game, code)), Is.EqualTo(Hash(Path.Combine(Game, generated, "L.g.cs"))));
            Assert.That(Hash(Path.Combine(Game, catalog)), Is.EqualTo(Hash(Path.Combine(Game, generated, "catalogs/en/common.json"))));
            Assert.That(File.Exists(Path.Combine(Game, generated, "index.json")), Is.True);
            ExpectCurrentAdapter(engine);
            if (engine == "unity")
            {
                Assert.That(Hash(Path.Combine(Game, "Library/Locc/index.json")), Is.EqualTo(Hash(Path.Combine(Game, generated, "index.json"))));
                var settings = JsonNode.Parse(File.ReadAllBytes(Path.Combine(Game, "LoccSettings.json")))!;
                Assert.That(settings["Project"]!.ToString(), Is.EqualTo("../source project"));
                Assert.That(settings["DevPlayer"]?.GetValue<bool>() ?? false, Is.False);
            }
            else
            {
                var settings = File.ReadAllText(Path.Combine(Game, "project.godot"));
                Assert.That(settings, Does.Contain("Global=\"*res://Global.cs\"").And.Contain("[display]\r\n; keep"));
                Assert.That(settings, Does.Contain("LocHost=\"*res://addons/locc/Runtime/LocHost.cs\""));
                Assert.That(settings, Does.Contain("\"res://addons/other/plugin.cfg\"").And.Contain("\"res://addons/locc/plugin.cfg\""));
                Assert.That(settings, Does.Contain("project=\"res://../source project\""));
                var csproj = File.ReadAllText(Path.Combine(Game, "Game.csproj"));
                Assert.That(csproj, Does.Contain("<!--keep-->"));
                var hint = XDocument.Parse(csproj).Descendants("HintPath").Single().Value;
                Assert.That(hint, Is.EqualTo("addons/locc/lib/Locc.Runtime.dll"));
                Assert.That(File.Exists(Path.Combine(Game, hint)), Is.True);
                Assert.That(File.Exists(Path.Combine(Game, "compiled")), Is.True);
            }
            Assert.That(SetupGame(engine)["operation"]!["files"]!.AsArray(), Is.Empty);
        }

        [TestCase("unity")]
        [TestCase("godot")]
        public void Setup_NewHost_WritesNoToolState(string engine)
        {
            PrepareGame(engine);
            var manifest = Path.Combine(Game, "Packages/manifest.json");
            var before = engine == "unity" ? Hash(manifest) : null;
            SetupGame(engine);
            foreach (var path in new[] { ".config", ".locc", "LocalPackages", "NuGet.Config", ".gitignore" })
            {
                Assert.That(Path.Exists(Path.Combine(Game, path)), Is.False, path);
            }
            if (engine == "unity")
            {
                Assert.That(Hash(manifest), Is.EqualTo(before));
                var settings = JsonNode.Parse(File.ReadAllBytes(Path.Combine(Game, "LoccSettings.json")))!.AsObject();
                Assert.That(settings.Select(pair => pair.Key), Is.EquivalentTo(new[] { "Project", "Bootstrap", "Accessors" }));
                return;
            }
            Assert.That(File.ReadAllText(Path.Combine(Game, "project.godot")), Does.Not.Contain("cli="));
        }

        [TestCase("--sdk", "value")]
        [TestCase("--packages", "value")]
        [TestCase("--feed", "value")]
        [TestCase("--checksums", "value")]
        [TestCase("--unity-git", "value")]
        [TestCase("--lifetime", "stdin")]
        [TestCase("--restore")]
        [TestCase("--upgrade")]
        public void Setup_RemovedOption_IsAUsageError(params string[] option)
        {
            PrepareGame("unity");
            var before = GameFiles();
            Diagnostic(FromGame(2, new[] { "setup", "unity", "--project", _project }.Concat(option).ToArray()), "E-USAGE");
            Assert.That(GameFiles(), Is.EqualTo(before));
        }

        [TestCase("https://github.com/example/locc.git#upm-1.0.0")]
        [TestCase("file:../LocalPackages/com.locc.unity-1.0.0.tgz")]
        public void Setup_ManifestNamesTheUnityPackage_AsksToRemoveTheEntry(string value)
        {
            PrepareGame("unity");
            File.WriteAllText(Path.Combine(Game, "Packages/manifest.json"),
                new JsonObject { ["dependencies"] = new JsonObject { ["com.locc.unity"] = value } }.ToJsonString());
            var before = GameFiles();
            var message = Diagnostic(SetupGame("unity", 1), "E-SETUP")["message"]!.ToString();
            Assert.That(message, Does.Contain("com.locc.unity").And.Contain("Packages/manifest.json"));
            Assert.That(GameFiles(), Is.EqualTo(before));
        }

        [TestCase("unity", "Assets/LoccGenerated", "Library")]
        [TestCase("godot", "Generated", "catalogs", ".godot", "compiled")]
        public void Setup_FreshClone_RebuildsMissingGeneratedFiles(string engine, params string[] generated)
        {
            PrepareGame(engine);
            SetupGame(engine);
            var installed = GameFiles();
            var data = Directory.GetFiles(_project, "*", SearchOption.AllDirectories).ToDictionary(file => file, Hash);
            foreach (var path in generated.Select(path => Path.Combine(Game, path)))
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
                else
                {
                    Directory.Delete(path, true);
                }
            }
            FromGame(0, "setup");
            Assert.That(GameFiles(), Is.EqualTo(installed));
            Assert.That(Directory.GetFiles(_project, "*", SearchOption.AllDirectories).ToDictionary(file => file, Hash), Is.EqualTo(data));
        }

        [TestCase("unity")]
        [TestCase("godot")]
        public void Setup_ExplicitCliPath_IsPreserved(string engine)
        {
            PrepareGame(engine);
            SetupGame(engine);
            var settings = Path.Combine(Game, engine == "unity" ? "LoccSettings.json" : "project.godot");
            var text = File.ReadAllText(settings);
            File.WriteAllText(settings, engine == "unity"
                ? text.Replace("{", """{ "Cli": "../tools/locc.dll",""")
                : text.Replace("[locc]", "[locc]\r\ncli=\"res://../tools/locc.dll\""));
            var before = Hash(settings);
            Assert.That(FromGame(0, "setup")["operation"]!["files"]!.AsArray(), Is.Empty);
            Assert.That(Hash(settings), Is.EqualTo(before));
        }

        [TestCase("unity", "Assets/LoccGenerated/L.g.cs")]
        [TestCase("unity", "LoccSettings.json")]
        [TestCase("godot", "addons/locc/plugin.cfg")]
        [TestCase("godot", "catalogs/ja/common.json")]
        [TestCase("godot", "Generated/L.g.cs")]
        public void Setup_ForeignFile_FailsBeforeStaging(string engine, string file)
        {
            PrepareGame(engine);
            var owned = Path.Combine(Game, file);
            Directory.CreateDirectory(Path.GetDirectoryName(owned)!);
            File.WriteAllText(owned, "handwritten");
            var before = GameFiles();
            Diagnostic(SetupGame(engine, 1), "E-SETUP");
            Assert.That(GameFiles(), Is.EqualTo(before));
        }

        [Test]
        public void Build_StagedAccessorOutsideOutput_DoesNotWriteScript()
        {
            var script = Path.Combine(Game, "L.g.cs");
            Run(0, "build", "dev", _output, "--staged-accessors", script);
            Assert.That(File.Exists(script), Is.False);
            Assert.That(File.Exists(Path.Combine(_output, "L.g.cs")), Is.True);
        }

        [TestCase("directory")]
        [TestCase("file")]
        [TestCase("direct")]
        public void Build_StagedAccessorsAliasCompilerOutput_StopsBeforeRewriting(string alias)
        {
            Run(0, "build", output: _output);
            var actual = Path.Combine(_output, "L.g.cs");
            var before = Hash(actual);
            Directory.CreateDirectory(Game);
            var script = actual;
            if (alias == "directory")
            {
                var link = Directory.CreateSymbolicLink(Path.Combine(Game, "Generated"), _output);
                script = Path.Combine(link.FullName, "L.g.cs");
            }
            if (alias == "file")
            {
                script = File.CreateSymbolicLink(Path.Combine(Game, "L.g.cs"), actual).FullName;
            }
            Invoke(0, "message", "add", "menu.exit", "--text", "終了");
            Diagnostic(Run(1, "build", "dev", _output, "--staged-accessors", script), "E-ACCESSORS");
            Assert.That(Hash(actual), Is.EqualTo(before));
        }

        [Test]
        public void Setup_LinkedGameAncestor_ResolvesFromTheRealGameFolder()
        {
            PrepareGame("unity");
            var aliases = Path.Combine(_root, "aliases");
            Directory.CreateDirectory(aliases);
            var link = Directory.CreateSymbolicLink(Path.Combine(aliases, "workspace"), _root);
            var throughLink = Path.Combine(link.FullName, Path.GetFileName(Game));
            Invoke(0, "setup", "unity", "--host", throughLink);
            var settings = JsonNode.Parse(File.ReadAllText(Path.Combine(Game, "LoccSettings.json")))!;
            Assert.That(Path.GetFullPath(settings["Project"]!.ToString(), Game), Is.EqualTo(_project));
            ExpectCurrentAdapter("unity");
        }

        [TestCase("Assets/LoccGenerated/Plugins/Locc.Runtime.dll")]
        [TestCase("Assets/Game/Plugins/Locc.Runtime.dll")]
        public void Setup_ExistingUnityRuntime_RefusesDuplicate(string relative)
        {
            PrepareGame("unity");
            var path = Path.Combine(Game, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "existing");
            Diagnostic(SetupGame("unity", 1), "E-SETUP");
            Assert.That(File.Exists(Path.Combine(Game, "LoccSettings.json")), Is.False);
        }

        [Test]
        public void Setup_GodotIgnoresGeneratedCacheAndUnrelatedScript_InstallsNormally()
        {
            PrepareGame("godot");
            Directory.CreateDirectory(Path.Combine(Game, ".godot/cached"));
            Run(0, "build", output: _output);
            File.Copy(Path.Combine(_output, "L.g.cs"), Path.Combine(Game, ".godot/cached/L.g.cs"));
            File.WriteAllText(Path.Combine(Game, "L.g.cs"), "namespace Other { public class L {} }");
            SetupGame("godot");
            Assert.That(File.Exists(Path.Combine(Game, "Generated/L.g.cs")), Is.True);
        }

        [TestCase("unity", "Assets/Scripts/Generated/L.g.cs")]
        [TestCase("godot", "Scripts/Localization/L.g.cs")]
        public void Setup_LegacyAccessors_DoesNotCreateADuplicateClass(string engine, string relative)
        {
            PrepareGame(engine);
            Run(0, "build", output: _output);
            var file = Path.Combine(Game, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.Copy(Path.Combine(_output, "L.g.cs"), file);
            var before = GameFiles();
            Diagnostic(SetupGame(engine, 1, true), "E-SETUP");
            Diagnostic(SetupGame(engine, 1), "E-SETUP");
            Assert.That(GameFiles(), Is.EqualTo(before));
        }

        [TestCase("""<Reference Include="Locc.Runtime, Version=0.9.0.0" />""")]
        [TestCase("""<PackageReference Include="Locc.Runtime" Version="[1.0.0]" />""")]
        [TestCase("""<ProjectReference Include="../locc/Locc.Runtime.csproj" />""")]
        public void Setup_ExistingGodotRuntimeReference_RefusesDuplicate(string reference)
        {
            PrepareGame("godot");
            var csproj = Path.Combine(Game, "Game.csproj");
            File.WriteAllText(csproj, File.ReadAllText(csproj).Replace("</Project>",
                "<ItemGroup>" + reference + "</ItemGroup></Project>"));
            Diagnostic(SetupGame("godot", 1), "E-SETUP");
            Assert.That(File.ReadAllText(csproj), Does.Not.Contain("HintPath"));
        }

        [TestCase("unity", "Assets/LoccGenerated/Resources/Locc/de.bytes")]
        [TestCase("unity", "Assets/Other/Resources/Locc/en.bytes")]
        [TestCase("godot", "catalogs/de/common.json")]
        public void Setup_AdditionalRuntimeCatalog_RejectsBeforePublishing(string engine, string relative)
        {
            PrepareGame(engine);
            SetupGame(engine);
            var file = Path.Combine(Game, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "previous language");
            var before = GameFiles();
            Diagnostic(SetupGame(engine, 1, true), "E-SETUP");
            Diagnostic(SetupGame(engine, 1), "E-SETUP");
            Assert.That(GameFiles(), Is.EqualTo(before));
        }

        [Test]
        public void Setup_UnitySavedSettings_PreservesAdditionalOptions()
        {
            PrepareGame("unity");
            SetupGame("unity");
            var path = Path.Combine(Game, "LoccSettings.json");
            var settings = JsonNode.Parse(File.ReadAllBytes(path))!;
            settings["Dotnet"] = "dotnet";
            settings["DevPlayer"] = true;
            File.WriteAllText(path, settings.ToJsonString());
            var before = Hash(path);
            Assert.That(SetupGame("unity")["operation"]!["files"]!.AsArray(), Is.Empty);
            Assert.That(Hash(path), Is.EqualTo(before));
        }

        [TestCase("unity", "Packages/manifest.json", "null")]
        [TestCase("godot", "Game.csproj", "<Project")]
        [TestCase("godot", "project.godot", "not a project")]
        public void Setup_InvalidConfiguration_ExplainsFailureBeforeWriting(string engine, string name, string content)
        {
            PrepareGame(engine);
            File.WriteAllText(Path.Combine(Game, name), content);
            Diagnostic(SetupGame(engine, 1), "E-SETUP");
            Assert.That(Directory.Exists(Path.Combine(Game, "Library")), Is.False);
            Assert.That(Directory.Exists(Path.Combine(Game, ".godot")), Is.False);
        }

        [Test]
        public void Setup_DestinationParentIsFile_LeavesGameUntouched()
        {
            PrepareGame("godot");
            File.WriteAllText(Path.Combine(Game, "catalogs"), "not a folder");
            var before = GameFiles();
            Diagnostic(SetupGame("godot", 1), "E-SETUP");
            Assert.That(GameFiles(), Is.EqualTo(before));
        }

        [Test]
        public void Setup_GodotStoresHostByUid_KeepsTheMatchingReference()
        {
            PrepareGame("godot");
            SetupGame("godot");
            var uid = Encoding.UTF8.GetString(AdapterFiles("godot")["Runtime/LocHost.cs.uid"]).Trim();
            var project = Path.Combine(Game, "project.godot");
            var text = File.ReadAllText(project);
            File.WriteAllText(project, text.Replace("*res://addons/locc/Runtime/LocHost.cs", $"*{uid}"));
            var before = Hash(project);
            Assert.That(SetupGame("godot")["operation"]!["files"]!.AsArray(), Is.Empty);
            Assert.That(Hash(project), Is.EqualTo(before));
            File.WriteAllText(project, text.Replace("*res://addons/locc/Runtime/LocHost.cs", "*uid://different"));
            Diagnostic(SetupGame("godot", 1), "E-SETUP");
        }

        [Test]
        public void Setup_ExistingHostAutoload_RefusesToReplaceIt()
        {
            PrepareGame("godot");
            var project = Path.Combine(Game, "project.godot");
            File.WriteAllText(project, File.ReadAllText(project).Replace("Global=", "LocHost="));
            Diagnostic(SetupGame("godot", 1), "E-SETUP");
            Assert.That(File.ReadAllText(project), Does.Contain("LocHost=\"*res://Global.cs\""));
            Assert.That(Directory.Exists(Path.Combine(Game, "addons")), Is.False);
        }

        [Test]
        public void Setup_LinkedGenerationDirectory_DoesNotWriteThroughLink()
        {
            PrepareGame("unity");
            Directory.CreateSymbolicLink(Path.Combine(Game, "Assets/LoccGenerated"), _project);
            Diagnostic(SetupGame("unity", 1), "E-SETUP");
            Assert.That(File.Exists(Path.Combine(_project, "L.g.cs")), Is.False);
        }
    }
}
