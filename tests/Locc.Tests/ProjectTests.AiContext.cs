using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Locc.Tooling;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        [TestCase("context/project.md", "translate")]
        [TestCase("context/style/en.md", "translate")]
        [TestCase("memory/en.jsonl", "translate")]
        [TestCase("eval/en.json", "eval")]
        [TestCase("context/project.md", "lint-source")]
        public async Task AiConfirmation_ChangedPromptInput_StopsBeforeDispatchOrCache(string path, string operation)
        {
            PrepareAi();
            var file = Path.Combine(_project, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            if (operation == "eval")
            {
                WriteJson(path, new JsonObject
                {
                    ["schemaVersion"] = 1,
                    ["cases"] = new JsonArray(new JsonObject { ["id"] = TestCatalog.Id, ["expected"] = "Start" })
                });
            }
            var provider = new ScriptedProvider(_ => ValidTranslation);
            var pipeline = new AiPipeline(_project, provider);
            var options = new AiOptions(operation, operation == "lint-source" ? "" : "en") { DraftOnly = true };
            var preview = await pipeline.RunAsync(options with { DryRun = true });
            File.WriteAllText(file, operation switch
            {
                "eval" => File.ReadAllText(file).Replace("Start", "Changed"),
                "translate" when path.StartsWith("memory/", StringComparison.Ordinal) => "{}",
                "lint-source" => "",
                _ => "Changed after confirmation"
            });
            Assert.That(async () => await pipeline.RunAsync(options, expectedVersion: preview.InputVersion),
                Throws.TypeOf<ProjectError>().With.Property("Code").EqualTo("E-INPUT-CHANGED"));
            Assert.That(provider.Requests, Is.Empty);
            Assert.That(Directory.Exists(Path.Combine(_project, ".loc")), Is.False);
            Assert.That(Entry(ReadFile(MenuFile))["current"], Is.Null);
        }

        [Test]
        public async Task AiContext_PrivateNamespace_ExcludesRowsAndAllRelatedContext()
        {
            PrepareAi();
            var store = new ProjectStore(_project);
            var hidden = store.Add("secret.ending", "HIDDEN plot").Changes[0].Id;
            Change("loc.json", file => file["ai"]!["sendScreenshots"] = false);
            WriteJson("glossary.json", JsonNode.Parse("""
                {"schemaVersion":1,"terms":[
                    {"source":"開始","locale":"en","policy":"preferred","target":"Launch"},
                    {"source":"開始","locale":"en","policy":"preferred","target":"HIDDEN term","scope":["secret"]}]}
                """)!);
            WriteJson("context/characters.json", JsonNode.Parse("""
                {"schemaVersion":1,"characters":{"hero":{"name":"Amy"},"villain":{"name":"HIDDEN role"}}}
                """)!);
            Change(JapaneseMenu, file =>
            {
                var message = file["messages"]!["play"]!;
                message["characters"] = new JsonArray("hero");
                message["screenshots"] = new JsonArray("HIDDEN.png");
                file["sequence"] = new JsonArray(hidden, TestCatalog.Id);
            });
            Change("messages/secret.json", file => file["messages"]!["ending"]!["characters"] = new JsonArray("villain"));
            store.ApplyMachineDraft(store.Capture("secret.ending", "en"), "HIDDEN machine", "ai:t@v1");
            store.SaveDraft(store.Capture("secret.ending", "en"), "HIDDEN fix", "editor");
            store.Approve(store.Capture("secret.ending", "en"), "reviewer");
            Directory.CreateDirectory(Path.Combine(_project, "context/style"));
            File.WriteAllText(Path.Combine(_project, "context/project.md"), "Adventure game");
            File.WriteAllText(Path.Combine(_project, "context/style/en.md"), "Use verbs");
            var provider = new ScriptedProvider(request =>
            {
                var input = JsonNode.Parse(request.Input)!.ToJsonString();
                Assert.That(input, Does.Not.Contain("HIDDEN").And.Not.Contain("secret.ending"));
                Assert.That(input, Does.Contain("Adventure game").And.Contain("Use verbs").And.Contain("Launch").And.Contain("Amy"));
                Assert.That(Inputs(request), Has.Count.EqualTo(1));
                return ValidTranslation;
            });
            var result = await new AiPipeline(_project, provider).RunAsync(new AiOptions("translate", "en")
            {
                DraftOnly = true,
                Only = "all"
            });
            Assert.That(result.Success, Is.True);
            Assert.That(result.Calls, Is.EqualTo(1));
            Assert.That(result.Results.Single(row => row.Key == "secret.ending").Status, Is.EqualTo("confidential"));
            Assert.That(store.Capture("secret.ending", "en").Candidate, Is.Null);
            foreach (var path in Directory.GetFiles(Path.Combine(_project, ".loc"), "*.json", SearchOption.AllDirectories))
            {
                Assert.That(File.ReadAllText(path), Does.Not.Contain("HIDDEN"));
            }
        }

        [Test]
        public async Task AiContext_Sequence_KeepsDialogueOrderAndNeighborAcrossBatches()
        {
            PrepareAi();
            var store = new ProjectStore(_project);
            var second = store.Add("menu.second", "Second line").Changes[0].Id;
            var first = store.Add("menu.first", "First line").Changes[0].Id;
            Change(JapaneseMenu, root => root["sequence"] = new JsonArray(first, second, TestCatalog.Id));
            var provider = new ScriptedProvider(request =>
            {
                var items = Inputs(request);
                return items.Count == 2
                    ? """{"items":[{"n":1,"text":"One"},{"n":2,"text":"Two"}]}"""
                    : ValidTranslation;
            });
            var report = await new AiPipeline(_project, provider).RunAsync(new AiOptions("translate", "en")
            {
                BatchSize = 2,
                DraftOnly = true
            });
            Assert.That(report.Success, Is.True);
            Assert.That(provider.Requests.SelectMany(request => Inputs(request).Select(row => row!["key"]!.ToString())),
                Is.EqualTo(new[] { "menu.first", "menu.second", "menu.play" }));
            Assert.That(Inputs(provider.Requests.Last())[0]!["nearby"]![0]!.ToString(), Is.EqualTo("Second line"));
        }

        [Test]
        public async Task AiContext_ResumeWithPendingCandidate_DoesNotOverwriteCompletedWork()
        {
            PrepareAi();
            var store = new ProjectStore(_project);
            store.SaveDraft(store.Capture("menu.play", "en"), "Human version", "editor");
            SetSource(store, "menu.play", "Start now");
            var provider = new ScriptedProvider(_ => ValidTranslation);
            var service = new AiPipeline(_project, provider);
            var first = await service.RunAsync(Drafts());
            Assert.That(first.Results.Single().Slot, Is.EqualTo("candidate"));
            var resumed = await service.RunAsync(Drafts());
            Assert.That(resumed.Calls + resumed.CacheHits, Is.Zero);
            Assert.That(store.Capture("menu.play", "en").Current, Is.EqualTo("Human version"));
        }

        [Test]
        public async Task AiContext_Correction_OnlyUsesVerifiedApproval()
        {
            PrepareAi();
            var store = new ProjectStore(_project);
            store.Add("menu.begin", "開始");
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "First", "ai:writer");
            store.SaveDraft(store.Capture("menu.play", "en"), "Corrected", "editor");
            var provider = new ScriptedProvider(_ => ValidTranslation);
            var pipeline = new AiPipeline(_project, provider);
            await pipeline.RunAsync(Drafts());
            Assert.That(provider.Requests.First().Input, Does.Not.Contain("First").And.Not.Contain("Corrected"));
            store.Approve(store.Capture("menu.play", "en"), "reviewer");
            var rerun = new AiOptions("translate", "en") { Keys = new[] { "menu.begin" }, Only = "all", DraftOnly = true };
            await pipeline.RunAsync(rerun);
            Assert.That(provider.Requests.Last().Input, Does.Contain("Corrected").And.Contain("First"));
            Change(MenuFile, root => Current(root)["text"] = "Tampered");
            await pipeline.RunAsync(rerun);
            Assert.That(provider.Requests.Last().Input, Does.Not.Contain("Tampered").And.Not.Contain("First"));
        }

        [Test]
        public async Task AiContext_PolicyChangesWhileWaiting_DoesNotSaveOrCache()
        {
            PrepareAi();
            var provider = new ScriptedProvider(_ =>
            {
                Change("loc.json", root => root["ai"]!["confidentialNamespaces"] = new JsonArray("menu"));
                return ValidTranslation;
            });
            var result = await new AiPipeline(_project, provider).RunAsync(Drafts());
            Assert.That(result.Diagnostics.Select(d => d.Code), Does.Contain("E-CONFLICT"));
            Assert.That(Entry(ReadFile(MenuFile))["current"], Is.Null);
            Assert.That(Directory.Exists(Path.Combine(_project, ".loc/cache")), Is.False);
        }

        [Test]
        public async Task AiContext_OutputBudget_LimitsRequestsAcrossRetries()
        {
            PrepareAi();
            var provider = new ScriptedProvider(_ => """{"items":[]}""");
            var options = new AiOptions("translate", "en") { OutputBudget = 12 };
            var result = await new AiPipeline(_project, provider).RunAsync(options);
            Assert.That(provider.Requests.Select(r => r.MaxOutputTokens), Is.EqualTo(new[] { 12, 6 }));
            Assert.That(result.Diagnostics.Select(d => d.Code), Does.Contain("E-AI-BUDGET"));
        }

        [Test]
        public async Task AiContext_UnknownUsage_CountsTheWholeReservation()
        {
            PrepareAi();
            var provider = new ScriptedProvider((_, _) => Task.FromResult(new AiResponse("""{"items":[]}""")));
            var options = new AiOptions("translate", "en") { OutputBudget = 5000 };
            var result = await new AiPipeline(_project, provider).RunAsync(options);
            Assert.That(provider.Requests.Select(r => r.MaxOutputTokens), Is.EqualTo(new[] { 4096, 904 }));
            Assert.That(result.Diagnostics.Select(d => d.Code), Does.Contain("E-AI-BUDGET"));
        }

        [Test]
        public async Task AiContext_ThrottleAndConcurrency_KeepOneSharedBudget()
        {
            PrepareAi();
            var store = new ProjectStore(_project);
            store.Add("menu.b", "B");
            store.Add("menu.c", "C");
            var active = 0;
            var concurrency = new ConcurrentBag<int>();
            var overlap = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            var provider = new ScriptedProvider(async (_, cancellation) =>
            {
                var current = Interlocked.Increment(ref active);
                concurrency.Add(current);
                // Hold the first request until the second one actually arrives, even on a busy build host.
                if (current == 2)
                {
                    overlap.TrySetResult();
                }
                await overlap.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellation);
                Interlocked.Decrement(ref active);
                if (Interlocked.Increment(ref calls) == 1)
                {
                    throw new HttpRequestException("Busy", null, HttpStatusCode.TooManyRequests);
                }
                return new AiResponse(ValidTranslation, 2, 3);
            });
            var result = await new AiPipeline(_project, provider).RunAsync(new AiOptions("translate", "en")
            {
                DraftOnly = true,
                BatchSize = 1,
                Parallelism = 2,
                MaxCalls = 4
            });
            Assert.That(concurrency.Max(), Is.EqualTo(2));
            Assert.That(result.Calls, Is.EqualTo(4));
            Assert.That(result.Success, Is.True);
        }
    }
}
