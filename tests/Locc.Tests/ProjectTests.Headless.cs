using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        private string ProviderFile => Path.Combine(_root, "providers.json");

        private string ToolFolder => Path.Combine(_root, "工具 with spaces");

        private void InstallTools(string behavior = "ok", int timeout = 10)
        {
            if (OperatingSystem.IsWindows())
            {
                Assert.Ignore("The executable fixtures use a POSIX shebang.");
                return;
            }
            Directory.CreateDirectory(ToolFolder);
            var settings = new JsonObject();
            var programs = new[]
            {
                ("codex", "codex"), ("claude-code", "claude"), ("custom-cli", "local tool")
            };
            foreach (var (id, file) in programs)
            {
                var tool = Path.Combine(ToolFolder, file);
                File.Copy(Path.Combine(Workspace.Root, "tools/fixtures/headless.py"), tool);
                File.SetUnixFileMode(tool, UnixFileMode.UserRead | UnixFileMode.UserExecute | UnixFileMode.UserWrite);
                settings[id] = new JsonObject { ["executable"] = tool, ["timeoutSeconds"] = timeout };
            }
            File.WriteAllText(Path.Combine(ToolFolder, "behavior"), behavior);
            File.WriteAllText(ProviderFile, settings.ToJsonString());
        }

        private ProcessStartInfo LocalInvocation(params string[] arguments)
        {
            var info = Invocation(arguments);
            info.Environment["LOCC_AI_CONFIG"] = ProviderFile;
            info.Environment["CODEX_HOME"] = Path.Combine(_root, "codex-home");
            foreach (var key in new[] { "ANTHROPIC_API_KEY", "OPENAI_API_KEY", "CODEX_API_KEY", "CLAUDE_CODE_OAUTH_TOKEN",
                "ANTHROPIC_BASE_URL", "OPENAI_BASE_URL", "LOCC_AI_API_KEY", "PRIVATE_TEST_SECRET", "GH_TOKEN", "GITHUB_TOKEN",
                "COPILOT_GITHUB_TOKEN", "COPILOT_PROVIDER_API_KEY", "COPILOT_PROVIDER_BASE_URL", "GEMINI_API_KEY", "AGY_ADC_AUTH" })
            {
                info.Environment[key] = "PRIVATE-TEST-VALUE";
            }
            info.Environment["LOCC_AI_ENDPOINT"] = "http://127.0.0.1:1/no-fallback";
            return info;
        }

        private JsonObject[] Invocations(string name)
        {
            return File.ReadAllLines(Path.Combine(ToolFolder, name + ".jsonl"))
                .Select(line => JsonNode.Parse(line)!.AsObject()).Where(row => !row["auth"]!.GetValue<bool>()).ToArray();
        }

        private async Task<JsonObject> RunTool(int expected, params string[] arguments)
        {
            using var process = Process.Start(LocalInvocation(arguments))!;
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(25));
            var json = await output;
            Assert.That(process.ExitCode, Is.EqualTo(expected), json + await errors);
            Assert.That(json + await errors, Does.Not.Contain(_root).And.Not.Contain("SECRET-CLI").And.Not.Contain("PRIVATE-TEST"));
            return JsonNode.Parse(json)!.AsObject();
        }

        [TestCase("codex", "codex", "Play")]
        [TestCase("claude-code", "claude", "Start")]
        public async Task Headless_TranslationAndReview_UseIsolatedEphemeralProcesses(string provider, string name, string text)
        {
            PrepareAi();
            InstallTools("flood");
            Invoke(0, "message", "set", "menu.play", "--text", "開始 「🌐」\n続ける");
            Invoke(0, "translation", "edit", "menu.play", "--locale", "en", "--by", "writer", "--comment", "LOCAL-NOTE");
            var result = await RunTool(0, "ai", "translate", "--provider", provider, "--locale", "en");
            var run = result["run"]!;
            Assert.That(run["calls"]!.GetValue<int>(), Is.EqualTo(2));
            Assert.That(run["inputTokens"]!.GetValue<int>(), Is.EqualTo(82));
            Assert.That(run["outputTokens"]!.GetValue<int>(), Is.EqualTo(14));
            Assert.That(run["costUsd"], Is.Null);
            var slot = Current(ReadFile(MenuFile));
            Assert.That(slot["text"]!.ToString(), Is.EqualTo(text));
            Assert.That(slot["state"]!.ToString(), Is.EqualTo("checked"));
            Assert.That(slot["origin"]!.ToString(), Is.EqualTo($"ai:{provider}/writing@t1"));
            Assert.That(slot["by"]!.ToString(), Is.EqualTo($"ai:{provider}/checking@r1"));
            var calls = Invocations(name);
            Assert.That(calls, Has.Length.EqualTo(2));
            Assert.That(calls.Select(c => c["cwd"]!.ToString()).Distinct().Count(), Is.EqualTo(2));
            foreach (var call in calls)
            {
                Assert.That(Directory.Exists(call["cwd"]!.ToString()), Is.False);
                Assert.That(call["leaked"]!.GetValue<bool>(), Is.False);
                var args = call["args"]!.AsArray().Select(v => v!.ToString()).ToArray();
                Assert.That(args, Does.Contain("--model"));
                Assert.That(args, Does.Not.Contain("resume"));
                Assert.That(string.Join(" ", args), Does.Not.Contain("menu.play").And.Not.Contain("開始"));
                if (name == "codex")
                {
                    Assert.That(args, Does.Contain("exec").And.Contain("--ephemeral").And.Contain("--json"));
                    Assert.That(args, Does.Contain("--ignore-user-config").And.Contain("--skip-git-repo-check"));
                    Assert.That(args, Does.Contain("read-only").And.Not.Contain("-p"));
                    Assert.That(args, Does.Contain("history.persistence=\"none\"").And.Contain("web_search=\"disabled\""));
                    Assert.That(args, Does.Contain("skills.include_instructions=false").And.Contain("goals"));
                    Assert.That(args.Last(), Is.EqualTo("-"));
                }
                else
                {
                    Assert.That(args, Does.Contain("-p").And.Contain("--no-session-persistence").And.Not.Contain("--bare"));
                    Assert.That(args, Does.Contain("--strict-mcp-config").And.Contain("--restricted").And.Contain("--safe-mode"));
                    Assert.That(args[Array.IndexOf(args, "--tools") + 1], Is.Empty);
                }
            }
            var prompt = File.ReadAllText(Path.Combine(ToolFolder, name + ".prompt"));
            Assert.That(prompt, Does.Contain("Review the supplied").And.Contain("menu.play").And.Not.Contain("LOCAL-NOTE"));
            foreach (var file in Directory.EnumerateFiles(_project, "*", SearchOption.AllDirectories))
            {
                Assert.That(File.ReadAllText(file), Does.Not.Contain("DO-NOT-PERSIST").And.Not.Contain("Intermediate note"));
            }
            Run(1, profile: "release");
        }

        [TestCase("codex")]
        [TestCase("claude-code")]
        public async Task Headless_NoRoleConfiguration_UsesTheSelectedToolDefault(string provider)
        {
            OnlyMenu();
            InstallTools("fenced");
            var result = await RunTool(0, "ai", "translate", "--provider", provider, "--locale", "en", "--only", "all", "--stage", "draft");
            Assert.That(result["run"]!["calls"]!.GetValue<int>(), Is.EqualTo(1));
            var entry = Entry(ReadFile(MenuFile));
            Assert.That(entry["current"]!["text"]!.ToString(), Is.EqualTo("Play"));
            Assert.That(entry["candidate"]!["origin"]!.ToString(), Is.EqualTo($"ai:{provider}/default@t1"));
            var args = Invocations(provider == "codex" ? "codex" : "claude").Single()["args"]!.AsArray();
            Assert.That(args.Select(a => a!.ToString()), Does.Not.Contain("--model"));
        }

        [TestCase("copilot-cli")]
        [TestCase("antigravity")]
        public async Task Headless_RemovedProvider_IsUnknownAndStartsNothing(string id)
        {
            PrepareAi(false);
            InstallTools();
            Diagnostic(await RunTool(2, "ai", "check-source", "--provider", id), "E-USAGE");
            Assert.That(Directory.GetFiles(ToolFolder, "*.jsonl"), Is.Empty);
        }

        [TestCase("codex", "key", "E-AI-AUTH")]
        [TestCase("codex", "not-signed-in", "E-AI-AUTH")]
        [TestCase("claude-code", "key", "E-AI-AUTH")]
        [TestCase("codex", "timeout", "E-AI-TIMEOUT")]
        [TestCase("claude-code", "fail", "E-AI-CLI")]
        [TestCase("codex", "bad", "E-AI-CLI")]
        [TestCase("claude-code", "empty", "E-AI-CLI")]
        [TestCase("codex", "overflow", "E-AI-CLI")]
        [TestCase("codex", "reported-error", "E-AI-CLI")]
        [TestCase("codex", "unfinished", "E-AI-CLI")]
        [TestCase("codex", "out-of-order", "E-AI-CLI")]
        [TestCase("codex", "duplicate-turn", "E-AI-CLI")]
        [TestCase("claude-code", "reported-error", "E-AI-CLI")]
        public async Task Headless_TransportFailure_LeavesNoTranslationOrRawOutput(string provider, string mode, string code)
        {
            PrepareAi();
            // The deadline includes login. Allow both CLI launches before testing a blocked model and its child.
            InstallTools(mode, mode == "timeout" ? 5 : 10);
            var result = await RunTool(1, "ai", "translate", "--provider", provider, "--locale", "en");
            Diagnostic(result, code);
            Assert.That(Entry(ReadFile(MenuFile))["current"], Is.Null);
            Assert.That(result["run"]!["calls"]!.GetValue<int>(), Is.EqualTo(1));
            foreach (var path in Directory.EnumerateFiles(_project, "*", SearchOption.AllDirectories))
            {
                Assert.That(File.ReadAllText(path), Does.Not.Contain("SECRET-CLI").And.Not.Contain("PRIVATE-TEST"));
            }
            var calls = Invocations(provider == "codex" ? "codex" : "claude");
            Assert.That(calls.Length, Is.EqualTo(code == "E-AI-AUTH" ? 0 : 1));
            foreach (var call in calls)
            {
                Assert.That(Directory.Exists(call["cwd"]!.ToString()), Is.False);
            }
            if (mode == "timeout")
            {
                AssertToolChildExited();
            }
        }

        private void AssertToolChildExited()
        {
            var pid = int.Parse(File.ReadAllText(Path.Combine(ToolFolder, "child")));
            Assert.That(() => Process.GetProcesses().Any(p => p.Id == pid), Is.False.After(3000, 100));
        }

        [Test]
        public async Task Headless_ExitedWrapper_DoesNotLeaveItsChildHoldingPipes()
        {
            PrepareAi();
            InstallTools("orphan", 2);
            var watch = Stopwatch.StartNew();
            var result = await RunTool(1, "ai", "translate", "--provider", "codex", "--locale", "en");
            Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(6)));
            Assert.That(result["success"]!.GetValue<bool>(), Is.False);
            AssertToolChildExited();
            Assert.That(Entry(ReadFile(MenuFile))["current"], Is.Null);
        }

        [Test]
        public async Task Headless_ProjectPathEntry_CannotReplaceTheProviderInterpreter()
        {
            if (OperatingSystem.IsWindows())
            {
                Assert.Ignore("The executable fixture uses a POSIX shebang.");
                return;
            }
            PrepareAi();
            InstallTools();
            var bin = Directory.CreateDirectory(Path.Combine(_project, "bin")).FullName;
            var shadow = Path.Combine(bin, "python3");
            File.WriteAllText(shadow, "#!/bin/sh\nexit 33\n");
            File.SetUnixFileMode(shadow, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            var link = Path.Combine(_root, "indirect");
            Directory.CreateSymbolicLink(link, bin);
            var info = LocalInvocation("ai", "translate", "--provider", "codex", "--locale", "en", "--stage", "draft");
            info.Environment["PATH"] = $":.:{link}:{bin}:" + info.Environment["PATH"];
            using var child = Process.Start(info)!;
            var output = await child.StandardOutput.ReadToEndAsync();
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.That(child.ExitCode, Is.Zero, output);
            Assert.That(Current(ReadFile(MenuFile))["text"]!.ToString(), Is.EqualTo("Play"));
        }

        [Test]
        public async Task Headless_CodexGlobalInstructions_PreventUnrelatedContextFromLeavingTheMachine()
        {
            PrepareAi();
            InstallTools();
            var home = Directory.CreateDirectory(Path.Combine(_root, "codex-home"));
            File.WriteAllText(Path.Combine(home.FullName, "AGENTS.md"), "Private instructions");
            var result = await RunTool(1, "ai", "translate", "--locale", "en", "--provider", "codex");
            Diagnostic(result, "E-AI-CONTEXT");
            Assert.That(Directory.GetFiles(ToolFolder, "*.jsonl"), Is.Empty);
        }

        [Test]
        public async Task Headless_InvalidSettingsAndUnknownProviders_NeverStartAProcess()
        {
            PrepareAi();
            InstallTools();
            Diagnostic(await RunTool(2, "ai", "translate", "--provider", "any-command", "--locale", "en"), "E-USAGE");
            var executable = Path.Combine(ToolFolder, "codex");
            var local = Path.Combine(_project, "codex");
            File.Copy(executable, local);
            foreach (var config in new object[]
            {
                new { executable = "relative/path" }, new { executable = local }, new { executable, timeoutSeconds = 0 },
                new { executable, model = "--profile" }, new { executable, arguments = "PRIVATE-TEST" }
            })
            {
                File.WriteAllText(ProviderFile, System.Text.Json.JsonSerializer.Serialize(new { codex = config }));
                Diagnostic(await RunTool(1, "ai", "translate", "--locale", "en", "--provider", "codex"), "E-AI-CONFIG");
            }
            Assert.That(Directory.GetFiles(ToolFolder, "*.jsonl"), Is.Empty);
        }

        [Test]
        public async Task Headless_UserModelAndRepair_SeparateEveryCallAndKeepTheBudget()
        {
            PrepareAi();
            InstallTools("repair");
            var settings = JsonNode.Parse(File.ReadAllText(ProviderFile))!;
            settings["codex"]!["model"] = "test-model";
            File.WriteAllText(ProviderFile, settings.ToJsonString());
            var result = await RunTool(0, "ai", "translate", "--locale", "en", "--provider", "codex", "--stage", "draft");
            Assert.That(result["run"]!["calls"]!.GetValue<int>(), Is.EqualTo(2));
            var calls = Invocations("codex");
            Assert.That(calls, Has.Length.EqualTo(2));
            foreach (var row in calls)
            {
                var args = row["args"]!.AsArray().Select(v => v!.ToString()).ToArray();
                Assert.That(args, Does.Contain("--ephemeral").And.Contain("test-model"));
            }
            Assert.That(Current(ReadFile(MenuFile))["origin"]!.ToString(), Is.EqualTo("ai:codex/test-model@t1"));
            var before = Hash(Path.Combine(_project, MenuFile));
            File.WriteAllText(Path.Combine(ToolFolder, "behavior"), "ok");
            Diagnostic(await RunTool(1, "ai", "translate", "--locale", "en", "--provider", "claude-code", "--only", "all",
                "--stage", "draft", "--output-budget", "3"), "E-AI-BUDGET");
            Assert.That(Hash(Path.Combine(_project, MenuFile)), Is.EqualTo(before));
        }

        [Test]
        public async Task Headless_LintReviewAndEval_UseTheSameTransportAndLeaveApprovalManual()
        {
            PrepareAi();
            InstallTools("no-usage");
            var lint = await RunTool(0, "ai", "check-source", "--provider", "codex");
            Assert.That(lint["run"]!["results"]![0]!["status"]!.ToString(), Is.EqualTo("clean"));
            Assert.That(lint["run"]!["outputTokens"]!.GetValue<int>(), Is.Zero);
            Invoke(0, "translation", "edit", "menu.play", "--by", "author", "--locale", "en", "--text", "Start");
            await RunTool(0, "ai", "review", "--provider", "claude-code", "--locale", "en");
            Assert.That(Current(ReadFile(MenuFile))["state"]!.ToString(), Is.EqualTo("checked"));
            WriteJson("eval/en.json", new JsonObject
            {
                ["schemaVersion"] = 1,
                ["cases"] = new JsonArray(new JsonObject { ["id"] = TestCatalog.Id, ["expected"] = "Start" })
            });
            var eval = await RunTool(0, "ai", "eval", "--provider", "claude-code", "--locale", "en");
            Assert.That(eval["run"]!["results"]![0]!["status"]!.ToString(), Is.EqualTo("matched"));
            Run(1, profile: "release");
        }

        [Test]
        public async Task Headless_PreviewAndCache_KeepCallsAndIdentitiesSeparate()
        {
            PrepareAi();
            InstallTools();
            async Task<JsonObject> Draft(string provider, params string[] extra)
            {
                return await RunTool(0, new[] { "ai", "translate", "--locale", "en", "--provider", provider, "--only", "all",
                    "--stage", "draft" }.Concat(extra).ToArray());
            }

            await Draft("codex", "--dry-run");
            Assert.That(Directory.GetFiles(ToolFolder, "*.jsonl"), Is.Empty);
            await Draft("codex");
            Invoke(0, "translation", "clear", "menu.play", "--locale", "en");
            var cached = await Draft("codex");
            Assert.That(cached["run"]!["cacheHits"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(Invocations("codex"), Has.Length.EqualTo(1));
            Invoke(0, "translation", "clear", "menu.play", "--locale", "en");
            await Draft("claude-code");
            Assert.That(Current(ReadFile(MenuFile))["text"]!.ToString(), Is.EqualTo("Start"));
            Assert.That(Invocations("claude"), Has.Length.EqualTo(1));
        }
    }
}
