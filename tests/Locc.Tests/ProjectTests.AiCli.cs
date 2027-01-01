using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Locc.Tooling;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        [Test]
        public async Task AiCli_TranslateAndReview_UsesLocalHttpAndNeverPersistsCredentials()
        {
            PrepareAi();
            var replies = new[] { ValidTranslation, ValidReview };
            var output = await WithProvider(replies, "ai", "translate", "--locale", "en", "--keys", "menu.play");
            var run = output["run"]!;
            Assert.That(run["calls"]!.GetValue<int>(), Is.EqualTo(2));
            Assert.That(run["inputTokens"]!.GetValue<long>(), Is.EqualTo(48));
            Assert.That(run["outputTokens"]!.GetValue<long>(), Is.EqualTo(12));
            Assert.That(run["costUsd"], Is.Null);
            Assert.That(Current(ReadFile(MenuFile))["state"]!.ToString(), Is.EqualTo("checked"));
            Diagnostic(Run(1, profile: "release"), "E-TIER-STATE");
            var local = Path.Combine(_project, ".loc");
            Assert.That(Directory.GetFiles(Path.Combine(local, "cache/ai"), "*.json"), Has.Length.EqualTo(2));
            Assert.That(Directory.GetFiles(Path.Combine(local, "runs"), "*.json"), Has.Length.EqualTo(1));
            foreach (var file in Directory.GetFiles(_project, "*", SearchOption.AllDirectories))
            {
                Assert.That(File.ReadAllText(file), Does.Not.Contain("fixture-access"));
            }
            var unrelated = Path.Combine(local, "runs", "manual.json");
            File.WriteAllText(unrelated, "preserve");
            Invoke(0, "ai", "clean", "--dry-run");
            Assert.That(Directory.GetFiles(Path.Combine(local, "cache/ai")), Has.Length.EqualTo(2));
            Invoke(0, "ai", "clean");
            Assert.That(Directory.GetFiles(Path.Combine(local, "cache/ai")), Is.Empty);
            Assert.That(Directory.GetFiles(Path.Combine(local, "runs")), Is.EqualTo(new[] { unrelated }));
            Assert.That(Current(ReadFile(MenuFile))["state"]!.ToString(), Is.EqualTo("checked"));
        }

        [Test]
        public async Task AiCli_MissingUsage_ReportsNoInventedTokenCounts()
        {
            PrepareAi();
            var result = await WithProvider(new[] { ValidTranslation }, "ai", "translate", "--locale", "en", "--stage", "draft");
            Assert.That(result["run"]!["calls"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(result["run"]!["inputTokens"]!.GetValue<int>(), Is.Zero);
            Assert.That(result["run"]!["outputTokens"]!.GetValue<int>(), Is.Zero);
        }

        [Test]
        public async Task AiCli_LintReviewAndEvaluate_UseTheConfiguredRole()
        {
            PrepareAi();
            var lint = await WithProvider(new[] { """{"items":[{"n":1,"issues":[]}]}""" }, "ai", "check-source");
            Assert.That(lint["run"]!["results"]![0]!["status"]!.ToString(), Is.EqualTo("clean"));
            Invoke(0, "translation", "edit", "menu.play", "--locale", "en", "--text", "Start", "--by", "fixture");
            await WithProvider(new[] { ValidReview }, "ai", "review", "--locale", "en", "--only", "draft");
            Assert.That(Current(ReadFile(MenuFile))["origin"]!.ToString(), Is.EqualTo("human:fixture"));
            WriteJson("eval/en.json", new JsonObject
            {
                ["schemaVersion"] = 1,
                ["cases"] = new JsonArray(new JsonObject { ["id"] = TestCatalog.Id, ["expected"] = "Start" })
            });
            var eval = await WithProvider(new[] { ValidTranslation }, "ai", "eval", "--locale", "en");
            Assert.That(eval["run"]!["results"]![0]!["status"]!.ToString(), Is.EqualTo("matched"));
        }

        [Test]
        public async Task AiCli_NoProvider_AllowsOnlyThePreview()
        {
            PrepareAi();
            using var endpoint = new ApiProbe();
            var request = endpoint.Next();
            var before = Hash(Path.Combine(_project, MenuFile));
            var preview = Invoke(0, "ai", "translate", "--locale", "en", "--dry-run");
            Assert.That(preview["run"]!["results"]![0]!["status"]!.ToString(), Is.EqualTo("planned"));
            var info = Invocation("ai", "translate", "--locale", "en");
            info.Environment["LOCC_AI_ENDPOINT"] = endpoint.Origin + "/v1/chat/completions";
            info.Environment["LOCC_AI_API_KEY"] = "fixture";
            using var child = Process.Start(info)!;
            var output = await child.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(10));
            await child.WaitForExitAsync();
            Assert.That(child.ExitCode, Is.EqualTo(2), output);
            Diagnostic(JsonNode.Parse(output)!.AsObject(), "E-USAGE");
            Assert.That(request.IsCompleted, Is.False);
            Assert.That(Hash(Path.Combine(_project, MenuFile)), Is.EqualTo(before));
            Assert.That(Directory.Exists(Path.Combine(_project, ".loc")), Is.False);
        }

        [Test]
        public void AiCli_ConfiguredProvider_IsUnknown()
        {
            PrepareAi();
            var result = Invoke(2, "ai", "translate", "--locale", "en", "--provider", "configured", "--dry-run");
            var message = Diagnostic(result, "E-USAGE")["message"]!.ToString();
            foreach (var id in new[] { "claude-code", "codex", "anthropic", "chatgpt", "google-ai", "openrouter", "custom-api", "custom-cli" })
            {
                Assert.That(message, Does.Contain(id));
                Assert.That(LocalAiProvider.Create(id, _project), Is.Not.Null);
            }
        }

        [Test]
        public async Task AiPipeline_WithoutLocalProvider_RefusesRunsAndLabelsExternalProviders()
        {
            PrepareAi();
            var error = Assert.ThrowsAsync<ProjectError>(() => new AiPipeline(_project, (IAiProvider)null!).RunAsync(Drafts()));
            Assert.That(error!.Code, Is.EqualTo("E-AI-CONFIG"));
            Assert.That(Directory.Exists(Path.Combine(_project, ".loc")), Is.False);
            var report = await new AiPipeline(_project, new ScriptedProvider(_ => ValidTranslation)).RunAsync(Drafts());
            Assert.That(report.Activity!.Provider, Is.EqualTo("external"));
        }

        [Test]
        public void AiCli_InvalidOptions_RefusesBeforeCallingModels()
        {
            PrepareAi();
            Diagnostic(Invoke(2, "ai", "translate", "--locale", "en", "--batch-size", "bad"), "E-USAGE");
            Diagnostic(Invoke(2, "ai", "review", "--locale", "en", "--stage", "draft"), "E-USAGE");
            Diagnostic(Invoke(2, "ai", "eval", "--locale", "en", "--cache", "maybe"), "E-USAGE");
        }

        private async Task<JsonObject> WithProvider(string[] replies, params string[] args)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var socket = new TcpListener(IPAddress.Loopback, 0);
            socket.Start();
            var port = ((IPEndPoint)socket.LocalEndpoint).Port;
            socket.Stop();
            var prefix = $"http://127.0.0.1:{port}/";
            using var listener = new HttpListener();
            listener.Prefixes.Add(prefix);
            listener.Start();
            var service = new JsonObject { ["baseUrl"] = prefix + "v1", ["apiKey"] = "fixture-access" };
            File.WriteAllText(ProviderFile, new JsonObject { ["custom-api"] = service }.ToJsonString());
            var info = LocalInvocation(args.Append("--provider").Append("custom-api").ToArray());
            using var child = Process.Start(info)!;
            var output = child.StandardOutput.ReadToEndAsync();
            var errors = child.StandardError.ReadToEndAsync();
            var exit = child.WaitForExitAsync(timeout.Token);
            foreach (var reply in replies)
            {
                var incoming = listener.GetContextAsync();
                if (await Task.WhenAny(exit, incoming) == exit)
                {
                    Assert.Fail("CLI exited before its request. " + await output + await errors);
                }
                var context = await incoming;
                using var reader = new StreamReader(context.Request.InputStream);
                var request = JsonNode.Parse(await reader.ReadToEndAsync())!;
                var model = args[1] == "check-source" ? "reading" : reply == ValidReview ? "checking" : "writing";
                Assert.That(context.Request.RawUrl, Is.EqualTo("/v1/chat/completions"));
                Assert.That(context.Request.Headers["Authorization"], Is.EqualTo("Bearer fixture-access"));
                Assert.That(request["model"]!.ToString(), Is.EqualTo(model));
                Assert.That(request["messages"]![0]!["role"]!.ToString(), Is.EqualTo("system"));
                Assert.That(request["messages"]![1]!["role"]!.ToString(), Is.EqualTo("user"));
                Assert.That(request["response_format"], Is.Null);
                Assert.That(request["max_tokens"]!.GetValue<int>(), Is.EqualTo(4096));
                Assert.That(request["tools"], Is.Null);
                var body = new JsonObject
                {
                    ["choices"] = new JsonArray(new JsonObject
                    {
                        ["finish_reason"] = "stop",
                        ["message"] = new JsonObject { ["content"] = reply }
                    }),
                    ["usage"] = args.Contains("--stage") ? null : new JsonObject { ["prompt_tokens"] = 24, ["completion_tokens"] = 6 }
                };
                var data = Encoding.UTF8.GetBytes(body.ToJsonString());
                context.Response.ContentType = "application/json";
                context.Response.Close(data, false);
            }
            await exit;
            var json = await output;
            Assert.That(child.ExitCode, Is.Zero, json + await errors);
            Assert.That(json, Does.Not.Contain("fixture-access"));
            return JsonNode.Parse(json)!.AsObject();
        }
    }
}
