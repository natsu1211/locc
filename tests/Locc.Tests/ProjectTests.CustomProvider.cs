using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        [Test]
        public async Task CustomProvider_ArgumentsAndUnicode_UsesOnlyStdinForProjectText()
        {
            PrepareAi();
            InstallTools();
            Invoke(0, "message", "set", "menu.play", "--text", "開始 「🌐」\n続ける");
            var config = JsonNode.Parse(File.ReadAllText(ProviderFile))!;
            config["custom-cli"]!["args"] = new JsonArray("--label", "私用 command", "--label", "$(exit 9)", "");
            File.WriteAllText(ProviderFile, config.ToJsonString());

            await RunTool(0, "ai", "translate", "--provider", "custom-cli", "--locale", "en", "--dry-run");
            Assert.That(Directory.GetFiles(ToolFolder, "*.jsonl"), Is.Empty);
            var result = await RunTool(0, "ai", "translate", "--provider", "custom-cli", "--locale", "en");
            var activity = result["run"]!["activity"]!;
            Assert.That(activity["provider"]!.ToString(), Is.EqualTo("custom-cli"));
            Assert.That(activity.ToJsonString(), Does.Not.Contain("私用").And.Not.Contain("login"));
            var slot = Current(ReadFile(MenuFile));
            Assert.That(slot["text"]!.ToString(), Is.EqualTo("Play"));
            Assert.That(slot["origin"]!.ToString(), Is.EqualTo("ai:custom-cli/writing@t1"));
            Assert.That(slot["by"]!.ToString(), Is.EqualTo("ai:custom-cli/checking@r1"));
            var runs = Invocations("local tool");
            Assert.That(runs.Select(row => row["role"]!.ToString()), Is.EqualTo(new[] { "translator", "reviewer" }));
            Assert.That(runs.Select(row => row["model"]!.ToString()), Is.EqualTo(new[] { "writing", "checking" }));
            foreach (var row in runs)
            {
                Assert.That(row["budget"]!.ToString(), Is.EqualTo("4096"));
                Assert.That(row["args"]!.AsArray().Select(a => a!.ToString()),
                    Is.EqualTo(new[] { "--label", "私用 command", "--label", "$(exit 9)", "" }));
                Assert.That(row["leaked"]!.GetValue<bool>(), Is.False);
                Assert.That(Directory.Exists(row["cwd"]!.ToString()), Is.False);
            }
            var prompt = File.ReadAllText(Path.Combine(ToolFolder, "local tool.prompt"));
            var data = JsonNode.Parse(prompt.Split("\n\n").Last())!;
            Assert.That(data["items"]![0]!["source"]!.ToString(), Is.EqualTo("開始 「🌐」\n続ける"));
        }

        [Test]
        public async Task CustomProvider_NewArguments_DoNotReuseThePreviousCache()
        {
            PrepareAi(false);
            InstallTools();
            await RunTool(0, "ai", "check-source", "--provider", "custom-cli");
            var cached = await RunTool(0, "ai", "check-source", "--provider", "custom-cli");
            Assert.That(cached["run"]!["cacheHits"]!.GetValue<int>(), Is.EqualTo(1));
            var config = JsonNode.Parse(File.ReadAllText(ProviderFile))!;
            config["custom-cli"]!["args"] = new JsonArray("--other");
            File.WriteAllText(ProviderFile, config.ToJsonString());
            await RunTool(0, "ai", "check-source", "--provider", "custom-cli");
            Assert.That(Invocations("local tool"), Has.Length.EqualTo(2));
        }

        [Test]
        public async Task CustomProvider_InvalidEnvelope_ReportsNoCommandOutput()
        {
            PrepareAi();
            InstallTools("invalid-envelope");
            var result = await RunTool(1, "ai", "check-source", "--provider", "custom-cli");
            Diagnostic(result, "E-SCHEMA");
            var report = Directory.GetFiles(Path.Combine(_project, ".loc/runs"), "*.json").Single();
            Assert.That(File.ReadAllText(report), Does.Not.Contain("SECRET-CLI"));
        }

        [Test]
        public async Task CustomProvider_InvalidUtf8_DoesNotSaveReplacementCharacters()
        {
            PrepareAi(false);
            InstallTools("invalid-encoding");
            var result = await RunTool(1, "ai", "translate", "--provider", "custom-cli", "--locale", "en");
            Diagnostic(result, "E-AI-CLI");
            Assert.That(Entry(ReadFile(MenuFile))["current"], Is.Null);
            Assert.That(Directory.Exists(Path.Combine(_project, ".loc/cache/ai")), Is.False);
        }

        [TestCase("fail", "E-AI-CLI")]
        [TestCase("timeout", "E-AI-TIMEOUT")]
        public async Task CustomProvider_FailedCommand_KeepsTheProjectUnchanged(string behavior, string code)
        {
            PrepareAi();
            // Allow the launcher to start even on a busy host. Only the blocked fixture should reach its deadline.
            InstallTools(behavior, behavior == "timeout" ? 5 : 10);
            var result = await RunTool(1, "ai", "translate", "--provider", "custom-cli", "--locale", "en");
            Diagnostic(result, code);
            Assert.That(Entry(ReadFile(MenuFile))["current"], Is.Null);
            Assert.That(Directory.Exists(Invocations("local tool").Single()["cwd"]!.ToString()), Is.False);
            if (behavior == "timeout")
            {
                AssertToolChildExited();
            }
            else
            {
                var events = result["run"]!["activity"]!["events"]!.AsArray();
                var exit = events.Single(row => row!["kind"]!.ToString() == "exit");
                Assert.That(exit!["exitCode"]!.GetValue<int>(), Is.EqualTo(9));
            }
        }

        [Test]
        public async Task CustomProvider_MissingExecutableOrInvalidArguments_NeverRunsACommand()
        {
            PrepareAi();
            InstallTools();
            var tool = Path.Combine(ToolFolder, "local tool");
            foreach (var section in new[]
            {
                new JsonObject(), new JsonObject { ["executable"] = "./tool" },
                new JsonObject { ["executable"] = tool, ["args"] = "--wrong" },
                new JsonObject { ["executable"] = tool, ["args"] = new JsonArray("ok", null) },
                new JsonObject { ["executable"] = tool, ["args"] = new JsonArray("bad\0arg") },
                new JsonObject { ["executable"] = tool, ["apiKey"] = "PRIVATE-TEST" }
            })
            {
                File.WriteAllText(ProviderFile, new JsonObject { ["custom-cli"] = section }.ToJsonString());
                Diagnostic(await RunTool(1, "ai", "check-source", "--provider", "custom-cli"), "E-AI-CONFIG");
            }
            Assert.That(Directory.GetFiles(ToolFolder, "*.jsonl"), Is.Empty);
        }
    }
}
