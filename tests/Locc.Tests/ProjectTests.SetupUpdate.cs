using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Locc.Cli;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        private string Installed(string engine, string file = "") => Path.Combine(Game, Adapter.Folder(engine), file);

        private static string Descriptor(string engine) => engine == "unity" ? "package.json" : "plugin.cfg";

        private static string[] Reported(JsonNode operation, string name)
        {
            return operation[name]!.AsArray().Select(file => file!.ToString()).ToArray();
        }

        private void InstallAdapterVersion(string engine, string version)
        {
            PrepareGame(engine);
            SetupGame(engine);
            var descriptor = Installed(engine, Descriptor(engine));
            File.WriteAllText(descriptor, File.ReadAllText(descriptor).Replace(ProductVersion, version));
        }

        private string[] InstallOlderAdapter(string engine)
        {
            InstallAdapterVersion(engine, "0.9.0");
            File.AppendAllText(Installed(engine, "Editor/LocStage.cs"), "// previous version\n");
            var removed = new List<string> { "Editor/Previous/LocRemoved.cs" };
            if (engine == "unity")
            {
                removed.AddRange(new[] { "Editor/Previous.meta", "Editor/Previous/LocRemoved.cs.meta" });
            }
            Directory.CreateDirectory(Installed(engine, "Editor/Previous"));
            foreach (var file in removed)
            {
                File.WriteAllText(Installed(engine, file), "previous");
            }
            return removed.Select(file => Adapter.Folder(engine) + "/" + file).ToArray();
        }

        [TestCase("unity")]
        [TestCase("godot")]
        public void Setup_OlderAdapter_IsReplacedAndStaleFilesRemoved(string engine)
        {
            var stale = InstallOlderAdapter(engine);
            var before = GameFiles();
            var preview = SetupGame(engine, dryRun: true)["operation"]!;
            Assert.That(GameFiles(), Is.EqualTo(before));
            var folder = Adapter.Folder(engine) + "/";
            Assert.That(Reported(preview, "files"), Is.EquivalentTo(new[] { folder + Descriptor(engine), folder + "Editor/LocStage.cs" }));
            Assert.That(Reported(preview, "removed"), Is.EquivalentTo(stale));
            var written = SetupGame(engine)["operation"]!;
            Assert.That(Reported(written, "files"), Is.EqualTo(Reported(preview, "files")));
            Assert.That(Reported(written, "removed"), Is.EqualTo(Reported(preview, "removed")));
            ExpectCurrentAdapter(engine);
            Assert.That(Directory.Exists(Installed(engine, "Editor/Previous")), Is.False);
        }

        [TestCase("unity")]
        [TestCase("godot")]
        public void Setup_NewerAdapter_RefusesToDowngrade(string engine)
        {
            InstallAdapterVersion(engine, "99.0.0");
            var before = GameFiles();
            var message = Diagnostic(SetupGame(engine, 1), "E-SETUP")["message"]!.ToString();
            Assert.That(message, Does.Contain("99.0.0").And.Contain(ProductVersion).And.Contain("dotnet tool restore"));
            Assert.That(GameFiles(), Is.EqualTo(before));
        }

        [TestCase("unity")]
        [TestCase("godot")]
        public void Setup_AdapterWithCrlf_ReportsNoChanges(string engine)
        {
            PrepareGame(engine);
            SetupGame(engine);
            var text = Directory.GetFiles(Installed(engine), "*", SearchOption.AllDirectories)
                .Where(file => Path.GetExtension(file) != ".dll");
            foreach (var file in text)
            {
                var content = Encoding.UTF8.GetString(File.ReadAllBytes(file));
                File.WriteAllBytes(file, Encoding.UTF8.GetBytes(content.ReplaceLineEndings("\r\n")));
            }
            var before = GameFiles();
            var operation = SetupGame(engine)["operation"]!;
            Assert.That(Reported(operation, "files"), Is.Empty);
            Assert.That(Reported(operation, "removed"), Is.Empty);
            Assert.That(GameFiles(), Is.EqualTo(before));
        }

        [TestCase("unity", "package.json", """{"name":"com.other","version":"1.0.0"}""")]
        [TestCase("unity", "package.json", "<<<<<<< HEAD")]
        [TestCase("unity", "Editor/Other.cs", "class Other {}")]
        [TestCase("godot", "plugin.cfg", "[plugin]\nname=\"other\"\nversion=\"1.0.0\"")]
        [TestCase("godot", "Editor/Other.cs", "class Other {}")]
        public void Setup_ForeignAdapterFolder_IsNeverReplaced(string engine, string file, string content)
        {
            PrepareGame(engine);
            var path = Installed(engine, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
            var before = GameFiles();
            var message = Diagnostic(SetupGame(engine, 1), "E-SETUP")["message"]!.ToString();
            Assert.That(message, Does.Contain(Adapter.Folder(engine)));
            Assert.That(GameFiles(), Is.EqualTo(before));
        }

        [TestCase("unity")]
        [TestCase("godot")]
        public void Setup_UnknownFileTypeInAdapterFolder_IsKept(string engine)
        {
            InstallOlderAdapter(engine);
            var kept = new List<string> { "notes.md", ".git/HEAD", ".git/config.json" };
            if (engine == "unity")
            {
                kept.Add("notes.md.meta");
            }
            Directory.CreateDirectory(Installed(engine, ".git"));
            foreach (var file in kept)
            {
                File.WriteAllText(Installed(engine, file), "mine");
            }
            SetupGame(engine);
            foreach (var file in kept)
            {
                Assert.That(File.ReadAllText(Installed(engine, file)), Is.EqualTo("mine"));
            }
            Assert.That(Reported(SetupGame(engine)["operation"]!, "removed"), Is.Empty);
        }

        [Test]
        public void Setup_GodotBuildFailureDuringUpdate_RestoresThePreviousAdapter()
        {
            InstallOlderAdapter("godot");
            File.WriteAllText(Path.Combine(Game, "Broken.cs"), "#error broken");
            var before = GameFiles();
            Diagnostic(SetupGame("godot", 1), "E-SETUP");
            Assert.That(GameFiles(), Is.EqualTo(before));
        }

        [Test]
        public void Setup_GodotBuildFailureOnFirstInstall_LeavesNoFilesOrFolders()
        {
            PrepareGame("godot");
            File.WriteAllText(Path.Combine(Game, "Broken.cs"), "#error broken");
            Directory.CreateDirectory(Path.Combine(Game, "addons/empty"));
            var before = Directory.GetFileSystemEntries(Game, "*", SearchOption.AllDirectories);
            Diagnostic(SetupGame("godot", 1), "E-SETUP");
            Assert.That(Directory.GetFileSystemEntries(Game, "*", SearchOption.AllDirectories), Is.EquivalentTo(before));
        }

        [TestCase("\uFEFF", "\r\n", "\r\n")]
        [TestCase("", "\r\n", "")]
        [TestCase("", "\n", "\n")]
        public void Setup_GodotProjectFile_KeepsItsEncodingAndLineEndings(string mark, string newline, string end)
        {
            PrepareGame("godot");
            var path = Path.Combine(Game, "Game.csproj");
            var before = mark + string.Join(newline, "<Project Sdk=\"Godot.NET.Sdk\" DefaultTargets=\"Build\">", "  <!-- 日本語 -->",
                "  <PropertyGroup />", "</Project>") + end;
            File.WriteAllBytes(path, Encoding.UTF8.GetBytes(before));
            SetupGame("godot");
            var after = Encoding.UTF8.GetString(File.ReadAllBytes(path));
            var added = string.Join(newline, "  <ItemGroup>", "    <Reference Include=\"Locc.Runtime\">",
                "      <HintPath>addons/locc/lib/Locc.Runtime.dll</HintPath>", "    </Reference>", "  </ItemGroup>", "");
            Assert.That(after, Is.EqualTo(before.Replace("</Project>", added + "</Project>")));
        }

        [TestCase("unity", "Assets/LoccGenerated/L.g.cs", "Assets/LoccGenerated/Resources/Locc/en.bytes", "Library/Locc/generated")]
        [TestCase("godot", "Generated/L.g.cs", "catalogs/en/common.json", ".godot/locc/dev")]
        public void Setup_OutdatedGeneratedFiles_AreRefreshedButEditedOnesAreKept(string engine, string code, string catalog, string generated)
        {
            PrepareGame(engine);
            SetupGame(engine);
            // Unity records what it last staged. Setup must not leave a record that rejects the refreshed files.
            var record = Path.Combine(Game, "Library/Locc/staged.sha256");
            if (engine == "unity")
            {
                File.WriteAllText(record, "L.g.cs previous\n");
            }
            FromGame(0, "message", "add", "ui.begin", "--text", "開始");
            var files = Reported(SetupGame(engine)["operation"]!, "files");
            Assert.That(files, Does.Contain(code).And.Contain(catalog).And.Contain(generated + "/"));
            Assert.That(Hash(Path.Combine(Game, code)), Is.EqualTo(Hash(Path.Combine(Game, generated, "L.g.cs"))));
            Assert.That(Hash(Path.Combine(Game, catalog)), Is.EqualTo(Hash(Path.Combine(Game, generated, "catalogs/en/common.json"))));
            Assert.That(File.ReadAllText(Path.Combine(Game, code)), Does.Contain("Begin"));
            Assert.That(File.Exists(record), Is.False);
            Assert.That(Reported(SetupGame(engine)["operation"]!, "files"), Is.Empty);

            foreach (var (file, content) in new[] { (code, "// local"), (catalog, "{\"locale\":\"en\"}") })
            {
                var path = Path.Combine(Game, file);
                var original = File.ReadAllBytes(path);
                File.WriteAllText(path, content);
                Diagnostic(SetupGame(engine, 1), "E-SETUP");
                Assert.That(File.ReadAllText(path), Is.EqualTo(content));
                File.WriteAllBytes(path, original);
            }
        }
    }
}
