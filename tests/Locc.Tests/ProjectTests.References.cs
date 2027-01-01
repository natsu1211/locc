using System;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Locc.Tooling;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        private string References(string id, string asset = "Assets/Menu.prefab")
        {
            var path = Path.Combine(_root, "static references.json");
            var reference = new JsonObject { ["asset"] = asset, ["id"] = id, ["key"] = "menu.play" };
            var list = new JsonObject { ["schemaVersion"] = 1, ["references"] = new JsonArray(reference) };
            File.WriteAllText(path, list.ToJsonString());
            return path;
        }

        [TestCase("Assets/Menu.prefab")]
        [TestCase("res://ui/main.tscn")]
        public async Task References_OldKeyReusedByAnotherMessage_ResolvesOnlyByUuid(string asset)
        {
            var path = References(TestCatalog.Id.ToUpperInvariant(), asset);
            Invoke(0, "message", "move", "menu.play", "menu.start");
            Invoke(0, "message", "add", "menu.play", "--text", "Different message");
            var response = Run(0, "build", "dev", _output, "--references", path);
            var warning = Diagnostic(response, "W-KEY-HINT");
            Assert.That(warning["file"]!.ToString(), Is.EqualTo(asset));
            Assert.That(warning["id"]!.ToString(), Is.EqualTo(TestCatalog.Id));
            Assert.That(warning["key"]!.ToString(), Is.EqualTo("menu.start"));
            Assert.That(OutputJson("build-manifest.json")["inputs"]!["references.json"]!.ToString(), Is.EqualTo(Hash(path)));
            var source = new TestCatalog();
            source.Set("en", File.ReadAllBytes(Catalog("en")));
            var localizer = new Localizer(source);
            await localizer.LoadAsync("en");
            var reference = new LocText(new MessageId(Guid.Parse(TestCatalog.Id)), "menu.play");
            Assert.That(localizer.Format(reference), Is.EqualTo("Play"));
            Assert.That(localizer.Format("menu.play"), Is.EqualTo("Different message"));
        }

        [Test]
        public void References_StatusIncludesStaleHintsWithCoverage()
        {
            var path = References(TestCatalog.Id);
            Invoke(0, "message", "move", "menu.play", "menu.start");
            var status = Invoke(0, "status", "--references", path);
            Assert.That(Diagnostic(status, "W-KEY-HINT")["key"]!.ToString(), Is.EqualTo("menu.start"));
            Assert.That(status["status"]!["locales"]!.AsArray(), Has.Count.EqualTo(2));
        }

        [TestCase("../outside.prefab")]
        [TestCase("res://../outside.tscn")]
        [TestCase(@"C:\Users\name\Menu.prefab")]
        [TestCase("/Users/name/Menu.prefab")]
        [TestCase("res:///tmp/ui.tscn")]
        public void References_NonPortableAssetPath_RejectsOnAnyHost(string asset)
        {
            var path = References(TestCatalog.Id, asset);
            var error = Diagnostic(Invoke(1, "check", "--profile", "dev", "--references", path), "E-SCHEMA");
            Assert.That(error["file"]!.ToString(), Is.EqualTo("references.json"));
        }

        [Test]
        public void References_ExportChangedBeforePublication_RejectsStaleCheck()
        {
            var path = References(TestCatalog.Id);
            var result = ProjectCompiler.Compile(_project, references: path);
            Assert.That(result.Success, Is.True);
            References(Guid.NewGuid().ToString("D"));
            var error = Assert.Throws<ProjectError>(() => CatalogWriter.Publish(result, _output));
            Assert.That(error!.Code, Is.EqualTo("E-INPUT-CHANGED"));
            Assert.That(Directory.Exists(_output), Is.False);
        }

        [Test]
        public void References_MissingUuid_StopsCheckAndKeepsPriorBuild()
        {
            var path = References(TestCatalog.Id);
            Run(0, "build", "dev", _output, "--references", path, "--dry-run");
            Assert.That(Directory.Exists(_output), Is.False);
            Run(0, "build", "dev", _output, "--references", path);
            var original = Hash(Path.Combine(_output, "build-manifest.json"));
            var missing = Guid.NewGuid().ToString("D");
            References(missing);
            var check = Diagnostic(Run(1, "check", "dev", null, "--references", path), "E-REF-MISSING");
            Assert.That(check["id"]!.ToString(), Is.EqualTo(missing));
            Assert.That(check["file"]!.ToString(), Is.EqualTo("Assets/Menu.prefab"));
            Diagnostic(Run(1, "build", "dev", _output, "--references", path), "E-REF-MISSING");
            Assert.That(Hash(Path.Combine(_output, "build-manifest.json")), Is.EqualTo(original));
        }

        [TestCase("{}")]
        [TestCase("{\"schemaVersion\":1,\"references\":[null]}")]
        [TestCase("{\"schemaVersion\":1,\"references\":[],\"references\":[]}")]
        [TestCase("{\"schemaVersion\":1,\"references\":[{\"id\":\"missing\",\"key\":\"menu.play\",\"asset\":\"Menu\"}]}")]
        public void References_MalformedList_ReportsInputName(string json)
        {
            var path = References(TestCatalog.Id);
            File.WriteAllText(path, json);
            var error = Diagnostic(Run(1, "check", "dev", null, "--references", path), "E-SCHEMA");
            Assert.That(error["file"]!.ToString(), Is.EqualTo("references.json"));
        }
    }
}
