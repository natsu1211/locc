using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        private JsonObject FromGame(int expected, params string[] args)
        {
            var info = Invocation(args);
            var project = info.ArgumentList.IndexOf("--project");
            info.ArgumentList.RemoveAt(project + 1);
            info.ArgumentList.RemoveAt(project);
            info.WorkingDirectory = Game;
            info.RedirectStandardInput = true;
            info.Environment["MSBuildSDKsPath"] = Path.Combine(_root, "test-sdk");
            using var process = Process.Start(info)!;
            process.StandardInput.Close();
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            Assert.That(process.WaitForExit(60000), Is.True);
            var json = stdout.GetAwaiter().GetResult();
            Assert.That(process.ExitCode, Is.EqualTo(expected), json + stderr.GetAwaiter().GetResult());
            Assert.That(json, Does.Not.Contain(_root));
            return JsonNode.Parse(json)!.AsObject();
        }

        [Test]
        public void Setup_GodotBuildFailure_RollsBackBeforeEnablingThePlugin()
        {
            PrepareGame("godot");
            var broken = Path.Combine(Game, "Broken.cs");
            File.WriteAllText(broken, "#error broken");
            var before = GameFiles();
            var setup = new[] { "setup", "godot", "--host", Game, "--source", "ja", "--targets", "en" };
            var message = Diagnostic(FromGame(1, setup), "E-SETUP")["message"]!.ToString();
            Assert.That(message, Does.Contain("Broken.cs").And.Contain("Broken game code"));
            Assert.That(GameFiles(), Is.EqualTo(before));
            File.Delete(broken);
            FromGame(0, setup);
            var compiled = Path.Combine(Game, "compiled");
            Assert.That(File.Exists(compiled), Is.True);
            File.Delete(compiled);
            FromGame(0, "setup");
            Assert.That(File.Exists(compiled), Is.True);
        }

        [TestCase("unity", "Assets/LoccGenerated/L.g.cs")]
        [TestCase("godot", "Generated/L.g.cs")]
        public void Setup_EmptyGame_PreviewsInitializesAndRestoresFromGameRoot(string engine, string accessors)
        {
            PrepareGame(engine);
            var data = Path.Combine(Game, "LocalizationData");
            var script = Path.Combine(Game, accessors);
            var setup = new[] { "setup", "--source", "zh-Hans", "--targets", "ja,en" };
            var before = GameFiles();
            var plan = FromGame(0, setup.Append("--dry-run").ToArray())["operation"]!;
            Assert.That(plan["engine"]!.ToString(), Is.EqualTo(engine));
            Assert.That(plan["version"]!.ToString(), Is.EqualTo(ProductVersion));
            Assert.That(plan["files"]!.AsArray().Select(item => item!.ToString()), Contains.Item("LocalizationData/loc.json"));
            Assert.That(Directory.Exists(data), Is.False);
            Assert.That(GameFiles(), Is.EqualTo(before));
            var result = FromGame(0, setup)["operation"]!;
            Assert.That(JsonNode.DeepEquals(result["files"], plan["files"]), Is.True);
            Assert.That(File.Exists(script), Is.False);
            var config = JsonNode.Parse(File.ReadAllBytes(Path.Combine(data, "loc.json")))!;
            Assert.That(config["locales"]!.AsArray().Select(l => l!.ToString()), Is.EqualTo(new[] { "zh-Hans", "ja", "en" }));
            Assert.That(File.Exists(Path.Combine(data, "messages/.gitkeep")), Is.True);
            Assert.That(File.Exists(Path.Combine(data, ".gdignore")), Is.EqualTo(engine == "godot"));
            Assert.That(FromGame(0, setup)["operation"]!["files"]!.AsArray(), Is.Empty);
            Diagnostic(FromGame(1, "check", "--profile", "dev"), "E-SCHEMA");
            FromGame(0, "message", "add", "ui.begin", "--text", "开始");
            FromGame(0, "check", "--profile", "dev");
            FromGame(0, "setup");
            Assert.That(File.ReadAllText(script), Does.Contain("Begin"));
            var hash = Hash(script);
            File.Delete(script);
            FromGame(0, "setup", "--dry-run");
            Assert.That(File.Exists(script), Is.False);
            FromGame(0, "setup");
            Assert.That(Hash(script), Is.EqualTo(hash));
            Assert.That(FromGame(0, "setup")["operation"]!["files"]!.AsArray(), Is.Empty);
            File.WriteAllText(script, "// local");
            Diagnostic(FromGame(1, "setup"), "E-SETUP");
            Assert.That(File.ReadAllText(script), Is.EqualTo("// local"));
        }

        [Test]
        public void Setup_ExistingEmptyProject_PreservesRequiredDirectoryOnCheckout()
        {
            PrepareGame("unity");
            var data = Path.Combine(Game, "LocalizationData");
            var marker = Path.Combine(data, "messages/.gitkeep");
            FromGame(0, "project", "init", "--project", data, "--source", "ja", "--targets", "en");
            Assert.That(File.Exists(marker), Is.True);
            // Projects initialized by earlier CLIs have empty directories without tracked placeholders.
            File.Delete(marker);
            var args = new[] { "setup", "--project", data };
            var plan = FromGame(0, args.Append("--dry-run").ToArray())["operation"]!;
            Assert.That(plan["files"]!.AsArray().Select(file => file!.ToString()), Contains.Item("LocalizationData/messages/.gitkeep"));
            Assert.That(File.Exists(marker), Is.False);
            FromGame(0, args);
            Assert.That(File.Exists(marker), Is.True);
            File.WriteAllText(marker, "keep");
            Directory.Delete(Path.Combine(data, "translations"));
            Assert.That(FromGame(0, "setup")["operation"]!["files"]!.AsArray(), Is.Empty);
            Assert.That(File.ReadAllText(marker), Is.EqualTo("keep"));
            FromGame(0, "message", "add", "game.start", "--text", "開始");
            FromGame(0, "setup");
            Assert.That(File.Exists(Path.Combine(Game, "Assets/LoccGenerated/L.g.cs")), Is.True);
        }

        [Test]
        public void Setup_AmbiguousHost_RequiresAnExplicitEngine()
        {
            PrepareGame("unity");
            File.WriteAllText(Path.Combine(Game, "project.godot"), "config_version=5");
            File.WriteAllText(Path.Combine(Game, "Game.csproj"), "<Project />");
            Diagnostic(FromGame(1, "setup", "--project", _project), "E-SETUP");
            Assert.That(File.Exists(Path.Combine(Game, "LoccSettings.json")), Is.False);
            FromGame(0, "setup", "unity", "--project", _project);
            Assert.That(FromGame(0, "message", "get", "menu.play")["operation"]!["source"]!["message"]!["id"]!.ToString(), Is.EqualTo(TestCatalog.Id));
        }

        [Test]
        public void Setup_ConfiguredDataMissing_NeverInitializes()
        {
            PrepareGame("unity");
            Diagnostic(FromGame(2, "setup"), "E-USAGE");
            var data = Path.Combine(Game, "LocalizationData");
            Assert.That(Directory.Exists(data), Is.False);
            FromGame(0, "setup", "--source", "ja", "--targets", "en");
            Directory.Move(data, Path.Combine(Game, "backup"));
            Diagnostic(FromGame(1, "setup"), "E-SETUP");
            Diagnostic(FromGame(1, "setup", "--source", "ja", "--targets", "en"), "E-SETUP");
            Assert.That(Directory.Exists(data), Is.False);
        }

        [Test]
        public void Setup_UnityLocalCli_RejectsLinkedDataInAssetsBeforeReadingOrInitializing()
        {
            PrepareGame("unity");
            var assets = Directory.CreateDirectory(Path.Combine(Game, "Assets", "StreamingAssets"));
            var alias = Path.Combine(Game, "shared");
            Directory.CreateSymbolicLink(alias, assets.FullName);
            foreach (var path in new[] { "Assets/StreamingAssets/Data", "Assets/Resources/Data", "shared/Data" })
            {
                Diagnostic(FromGame(1, "project", "init", "--project", path, "--source", "ja", "--targets", "en"), "E-SETUP");
                Diagnostic(FromGame(1, "tool-info", "--project", path), "E-SETUP");
                Assert.That(Directory.Exists(Path.Combine(Game, path)), Is.False);
            }
            File.WriteAllText(Path.Combine(Game, "LoccSettings.json"), """{"Project":"shared/Data"}""");
            Diagnostic(FromGame(1, "check", "--profile", "dev"), "E-SETUP");
            FromGame(0, "project", "init", "--project", "AssetsBackup/Data", "--source", "ja", "--targets", "en");
        }

        [Test]
        public void Setup_InvalidLocationOrBlockedManifest_DoesNotLeaveAnEmptyProject()
        {
            PrepareGame("unity");
            var setup = new[] { "setup", "--source", "ja", "--targets", "en", "--project" };
            var inside = Path.Combine(Game, "Assets/LocalizationData");
            Diagnostic(FromGame(1, setup.Append(inside).ToArray()), "E-SETUP");
            Assert.That(Directory.Exists(inside), Is.False);
            File.WriteAllText(Path.Combine(Game, "Packages/manifest.json"), "null");
            var outside = Path.Combine(_root, "other data");
            Diagnostic(FromGame(1, setup.Append(outside).ToArray()), "E-SETUP");
            Assert.That(Directory.Exists(outside), Is.False);
        }

        [Test]
        public void Setup_CustomDataProject_ExplicitLocationWinsAndChangedLocalePlanStops()
        {
            PrepareGame("godot");
            FromGame(0, "setup", "--project", _project);
            FromGame(0, "setup");
            var source = FromGame(0, "message", "get", "menu.play")["operation"]!["source"]!;
            Assert.That(source["message"]!["id"]!.ToString(), Is.EqualTo(TestCatalog.Id));
            var other = Path.Combine(_root, "other");
            FromGame(0, "project", "init", "--project", other, "--source", "en", "--targets", "ja");
            FromGame(0, "message", "add", "menu.play", "--text", "Play", "--project", other);
            Assert.That(FromGame(0, "message", "get", "menu.play", "--project", other)["operation"]!["source"]!["sourceLocale"]!.ToString(),
                Is.EqualTo("en"));
            Diagnostic(FromGame(1, "setup", "--source", "zh-Hans", "--targets", "en"), "E-SETUP");
        }
    }
}
