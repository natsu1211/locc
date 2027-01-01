using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Locc.Tooling;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        private const string ValidTranslation = """{"items":[{"n":1,"text":"Start"}]}""";
        private const string ValidReview = """{"items":[{"n":1,"verdict":"pass","issues":[]}]}""";

        private void PrepareAi(bool reviewEnabled = true)
        {
            OnlyMenu();
            if (reviewEnabled)
            {
                EnableReview();
            }
            Change(MenuFile, file => Entry(file).Remove("current"));
            Change("loc.json", config => config["ai"] = JsonNode.Parse("""
                {"roles":{"translator":"writing","reviewer":"checking","linter":"reading"},"confidentialNamespaces":["secret"]}
                """));
        }

        private static JsonArray Inputs(AiRequest request) => JsonNode.Parse(request.Input)!["items"]!.AsArray();

        private static AiOptions Drafts() => new AiOptions("translate", "en") { DraftOnly = true };

        [Test]
        public async Task AiRun_DuplicatesUnknownAndMissingNumbers_RetriesOnlyUnresolvedRows()
        {
            PrepareAi();
            var store = new ProjectStore(_project);
            store.Add("menu.back", "戻る");
            store.Add("menu.quit", "終了");
            var round = 0;
            var provider = new ScriptedProvider(request =>
            {
                var items = Inputs(request);
                Assert.That(request.Role, Is.EqualTo("translator"));
                Assert.That(request.Model, Is.EqualTo("writing"));
                Assert.That(request.Input, Does.Not.Contain(TestCatalog.Id));
                if (round++ == 0)
                {
                    Assert.That(items.Select(i => i!["key"]!.ToString()), Is.EqualTo(new[] { "menu.back", "menu.play", "menu.quit" }));
                    return """{"items":[{"n":3,"text":"Exit"},{"n":1,"text":"A"},{"n":8,"text":"Bad"},{"n":1,"text":"B"}]}""";
                }
                Assert.That(items.Select(i => i!["n"]!.GetValue<int>()), Is.EqualTo(new[] { 1, 2 }));
                return """{"items":[{"n":2,"text":"Play"},{"n":1,"text":"Back"}]}""";
            });
            var report = await new AiPipeline(_project, provider).RunAsync(Drafts());
            Assert.That(report.Success, Is.True);
            Assert.That(report.Calls, Is.EqualTo(2));
            Assert.That(report.InputTokens, Is.EqualTo(30));
            Assert.That(report.OutputTokens, Is.EqualTo(12));
            Assert.That(report.CostUsd, Is.EqualTo(0.02m));
            Assert.That(report.Diagnostics.Select(d => d.Code), Does.Contain("W-AI-UNEXPECTED"));
            Assert.That(store.Capture("menu.play", "en").Current, Is.EqualTo("Play"));
            Assert.That(store.Capture("menu.back", "en").Current, Is.EqualTo("Back"));
            Assert.That(store.Capture("menu.quit", "en").Current, Is.EqualTo("Exit"));
            Assert.That(EnglishStatusFor("menu.play")["current"]!["sealValid"]!.GetValue<bool>(), Is.True);
        }

        private JsonNode EnglishStatusFor(string key)
        {
            return Run(0, "status")["status"]!["messages"]!.AsArray().Single(row =>
                row!["key"]!.ToString() == key && row["locale"]!.ToString() == "en")!;
        }

        [TestCase("{")]
        [TestCase("""{"items":[{"n":1,"text":"{$absent}"}]}""")]
        [TestCase("""{"items":[{"n":0,"text":"Bad"}]}""")]
        [TestCase("""{"items":[{"n":1,"text":"OK","state":"approved"}]}""")]
        public async Task AiRun_RepeatedInvalidResult_StopsAfterTwoRepairsWithoutWriting(string content)
        {
            PrepareAi();
            var before = File.ReadAllBytes(Path.Combine(_project, MenuFile));
            var provider = new ScriptedProvider(_ => content);
            var report = await new AiPipeline(_project, provider).RunAsync(Drafts());
            Assert.That(report.Calls, Is.EqualTo(3));
            Assert.That(report.Success, Is.False);
            Assert.That(File.ReadAllBytes(Path.Combine(_project, MenuFile)), Is.EqualTo(before));
            Assert.That(Directory.Exists(Path.Combine(_project, ".loc/cache")), Is.False);
            Assert.That(report.Diagnostics.Any(d => d.Key == "menu.play" && d.Severity == "error"), Is.True);
        }

        [Test]
        public async Task AiRun_InvalidUnicodeInOneRow_SavesOthersOnceAndRepairsOnlyThatRow()
        {
            PrepareAi();
            var store = new ProjectStore(_project);
            store.Add("menu.quit", "終了");
            var attempt = 0;
            var provider = new ScriptedProvider(request =>
            {
                if (attempt++ == 0)
                {
                    return """{"items":[{"n":1,"text":"Play"},{"n":2,"text":"\ud800"}]}""";
                }
                Assert.That(Inputs(request).Select(item => item!["n"]!.GetValue<int>()), Is.EqualTo(new[] { 2 }));
                return """{"items":[{"n":2,"text":"Quit"}]}""";
            });
            var report = await new AiPipeline(_project, provider).RunAsync(Drafts());
            Assert.That(report.Calls, Is.EqualTo(2));
            Assert.That(report.Success, Is.True);
            Assert.That(store.Capture("menu.play", "en").Current, Is.EqualTo("Play"));
            Assert.That(store.Capture("menu.quit", "en").Current, Is.EqualTo("Quit"));
        }

        [Test]
        public async Task AiRun_ConcurrentEditDuringCall_RefusesDelayedTranslation()
        {
            PrepareAi();
            var store = new ProjectStore(_project);
            var provider = new ScriptedProvider(_ =>
            {
                store.SaveDraft(store.Capture("menu.play", "en"), "Human first", "human");
                return ValidTranslation;
            });
            var report = await new AiPipeline(_project, provider).RunAsync(Drafts());
            Assert.That(report.Diagnostics.Select(d => d.Code), Does.Contain("E-CONFLICT"));
            Assert.That(report.Calls, Is.EqualTo(1));
            Assert.That(store.Capture("menu.play", "en").Current, Is.EqualTo("Human first"));
        }

        [Test]
        public async Task AiRun_CachedTranslation_RevalidatesRequestAndHonorsSourceChanges()
        {
            PrepareAi();
            var provider = new ScriptedProvider(_ => ValidTranslation);
            var pipeline = new AiPipeline(_project, provider);
            Assert.That((await pipeline.RunAsync(Drafts())).Success, Is.True);
            Change(MenuFile, root => Entry(root).Remove("current"));
            var replay = await pipeline.RunAsync(Drafts());
            Assert.That(replay.CacheHits, Is.EqualTo(1));
            Assert.That(replay.Calls, Is.Zero);
            Assert.That(Current(ReadFile(MenuFile))["text"]!.ToString(), Is.EqualTo("Start"));
            Change(MenuFile, root => Entry(root).Remove("current"));
            Change(JapaneseMenu, file => file["messages"]!["play"]!["desc"] = "Different context");
            Assert.That((await pipeline.RunAsync(Drafts())).Calls, Is.EqualTo(1));
        }

        [Test]
        public async Task AiRun_CancelledBeforeCommit_DiscardsPendingResponse()
        {
            PrepareAi();
            using var stop = new CancellationTokenSource();
            var provider = new ScriptedProvider(_ =>
            {
                stop.Cancel();
                return ValidTranslation;
            });
            var result = await new AiPipeline(_project, provider).RunAsync(Drafts(), cancellationToken: stop.Token);
            Assert.That(result.Cancelled, Is.True);
            Assert.That(result.Success, Is.False);
            Assert.That(Entry(ReadFile(MenuFile))["current"], Is.Null);
        }

        [Test]
        public async Task AiRun_HardCallBudget_KeepsCompletedBatchAndResumesFromDisk()
        {
            PrepareAi();
            var store = new ProjectStore(_project);
            store.Add("menu.quit", "終了");
            var provider = new ScriptedProvider(_ => ValidTranslation);
            var pipeline = new AiPipeline(_project, provider);
            var options = new AiOptions("translate", "en") { DraftOnly = true, MaxCalls = 1, BatchSize = 1 };
            var interrupted = await pipeline.RunAsync(options);
            Assert.That(interrupted.Success, Is.False);
            Assert.That(interrupted.Diagnostics.Select(d => d.Code), Does.Contain("E-AI-BUDGET"));
            Assert.That(interrupted.Calls, Is.EqualTo(1));
            Assert.That(store.Capture("menu.play", "en").Current, Is.EqualTo("Start"));
            Assert.That(store.Capture("menu.quit", "en").Current, Is.Null);
            Assert.That((await pipeline.RunAsync(options)).Success, Is.True);
            Assert.That(store.Capture("menu.quit", "en").Current, Is.EqualTo("Start"));
            Assert.That(provider.Requests, Has.Count.EqualTo(2));
        }

        [Test]
        public async Task AiRun_DryRun_ReportsTargetsWithoutCreatingFilesOrCallingModels()
        {
            PrepareAi();
            var provider = new ScriptedProvider(_ => throw new InvalidOperationException("Unexpected call"));
            var result = await new AiPipeline(_project, provider).RunAsync(new AiOptions("translate", "en") { DryRun = true });
            Assert.That(result.Success, Is.True);
            Assert.That(result.Results.Single().Status, Is.EqualTo("planned"));
            Assert.That(Directory.Exists(Path.Combine(_project, ".loc")), Is.False);
            Assert.That(provider.Requests, Is.Empty);
        }
    }
}
