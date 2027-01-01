using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Locc.Tooling;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        private static string[] LogEvents(JsonNode activity)
        {
            return activity["events"]!.AsArray().Select(item => item!["kind"]!.ToString()).ToArray();
        }

        [Test]
        public async Task AiActivity_BlockedProvider_ShowsProgressBeforeFirstResultAndRetainsCancellation()
        {
            PrepareAi();
            InstallTools("timeout", 30);
            using var app = new StudioProbe(LocalInvocation("studio", "--port", "0"));
            var confirmation = await HeadlessPlan(app, "codex");
            Assert.That((await app.Get("/api/ai/activity"))["activity"], Is.Null);
            await app.Post("/api/ai/start", new { confirmation });
            Assert.That(() => File.Exists(Path.Combine(ToolFolder, "child")), Is.True.After(7000, 50));
            var summary = await app.Get("/api/ai/activity");
            var live = (await app.Get("/api/ai/activity?details=true"))["activity"]!;
            Assert.That(summary["activity"]!["events"], Is.Null);
            Assert.That(summary["running"]!.GetValue<bool>(), Is.True);
            Assert.That(live["id"]!.ToString(), Is.EqualTo(summary["activity"]!["id"]!.ToString()));
            Assert.That(live["total"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(live["completed"]!.GetValue<int>(), Is.Zero);
            Assert.That(live["calls"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(live["provider"]!.ToString(), Is.EqualTo("codex"));
            Assert.That(live["operation"]!.ToString(), Is.EqualTo("translate"));
            Assert.That(live["locale"]!.ToString(), Is.EqualTo("en"));
            Assert.That(LogEvents(live), Does.Contain("login").And.Contain("request"));
            Assert.That(live["events"]!.AsArray().Last()!["key"]!.ToString(), Is.EqualTo("menu.play"));
            await app.Post("/api/ai/cancel?run=" + Guid.NewGuid().ToString("N"), new { }, HttpStatusCode.Conflict);
            Assert.That((await app.Get("/api/ai/activity"))["running"]!.GetValue<bool>(), Is.True);
            await app.Post("/api/ai/cancel?run=" + live["id"]!.ToString(), new { });
            var done = (await WaitForJob(app))["report"]!["activity"]!;
            Assert.That(done["status"]!.ToString(), Is.EqualTo("cancelled"));
            Assert.That(done["completed"]!.GetValue<int>(), Is.Zero);
            Assert.That(LogEvents(done).Last(), Is.EqualTo("cancelled"));
            AssertToolChildExited();
        }

        [Test]
        public async Task AiActivity_ConfirmedStaleInput_LeavesADiagnosticWithoutSendingOrWritingTranslations()
        {
            PrepareAi();
            InstallTools();
            using var app = new StudioProbe(LocalInvocation("studio", "--port", "0"));
            var confirmation = await HeadlessPlan(app, "codex");
            Invoke(0, "message", "set", "menu.play", "--text", "変更あり");
            await app.Post("/api/ai/start", new { confirmation });
            var state = await WaitForJob(app);
            Assert.That(state["report"], Is.Null);
            var current = (await app.Get("/api/ai/activity?details=true"))["activity"]!;
            Assert.That(current["status"]!.ToString(), Is.EqualTo("failed"));
            Assert.That(current["calls"]!.GetValue<int>(), Is.Zero);
            Assert.That(current["events"]!.AsArray().Last()!["code"]!.ToString(), Is.EqualTo("E-INPUT-CHANGED"));
            Assert.That(Directory.GetFiles(ToolFolder, "*.jsonl"), Is.Empty);
            Assert.That(Entry(ReadFile(MenuFile))["current"], Is.Null);
            var history = await app.Get("/api/ai/history");
            Assert.That(history["runs"]!.AsArray(), Has.Count.EqualTo(1));
            Assert.That(history["runs"]![0]!["id"]!.ToString(), Is.EqualTo(current["id"]!.ToString()));
        }

        [Test]
        public async Task AiActivity_FailedCli_RecordsSafeExitCodeAndRemainsReadableAfterRestart()
        {
            PrepareAi();
            InstallTools("fail");
            Invoke(0, "message", "set", "menu.play", "--text", "NEVER-LOG-THIS-SOURCE");
            string id;
            using (var app = new StudioProbe(LocalInvocation("studio", "--port", "0")))
            {
                var confirmation = await HeadlessPlan(app, "claude-code");
                await app.Post("/api/ai/start", new { confirmation });
                var result = await WaitForJob(app);
                var log = result["report"]!["activity"]!;
                Assert.That(log, Is.Not.Null);
                id = log["id"]!.ToString();
                Assert.That(log["completed"]!.GetValue<int>(), Is.EqualTo(1));
                Assert.That(log["failed"]!.GetValue<int>(), Is.EqualTo(1));
                Assert.That(log["status"]!.ToString(), Is.EqualTo("failed"));
                var events = log["events"]!.AsArray();
                Assert.That(events.Any(e => e!["code"]?.ToString() == "E-AI-CLI" && e["key"]!.ToString() == "menu.play"), Is.True);
                Assert.That(events.Any(e => e!["exitCode"]?.GetValue<int>() == 9), Is.True);
                Assert.That(events.Select(e => DateTimeOffset.Parse(e!["at"]!.ToString())), Is.Ordered);
            }
            var file = Path.Combine(_project, ".loc", "runs", "ai-" + id + ".json");
            Assert.That(File.Exists(file), Is.True);
            using var next = new StudioProbe(LocalInvocation("studio", "--port", "0"));
            var history = await next.Get("/api/ai/history");
            Assert.That(history["runs"]!.AsArray().Single()!["id"]!.ToString(), Is.EqualTo(id));
            Assert.That(history.ToJsonString(), Does.Not.Contain("NEVER-LOG-THIS-SOURCE").And.Not.Contain("SECRET-CLI")
                .And.Not.Contain("PRIVATE-TEST").And.Not.Contain(ToolFolder).And.Not.Contain("127.0.0.1"));
            Invoke(0, "ai", "clean");
            Assert.That((await next.Get("/api/ai/history"))["runs"]!.AsArray(), Is.Empty);
        }

        [Test]
        public async Task AiActivity_RetryAndReview_CountOneMessageAndExposeNoProviderEnvelope()
        {
            PrepareAi();
            InstallTools("repair");
            var dry = await RunTool(0, "ai", "translate", "--locale", "en", "--provider", "codex", "--dry-run");
            Assert.That(dry["run"]!["activity"], Is.Null);
            var result = await RunTool(0, "ai", "translate", "--locale", "en", "--provider", "codex");
            var activity = result["run"]!["activity"];
            Assert.That(activity, Is.Not.Null);
            Assert.That(activity!["completed"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(activity["total"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(activity["failed"]!.GetValue<int>(), Is.Zero);
            // The repair fixture produces an invalid first reply for each role.
            Assert.That(activity["calls"]!.GetValue<int>(), Is.EqualTo(4));
            Assert.That(LogEvents(activity).Count(kind => kind == "retry"), Is.EqualTo(2));
            Assert.That(LogEvents(activity), Does.Contain("retry").And.Contain("validate").And.Contain("checked"));
            Assert.That(activity["events"]!.AsArray().Any(e => e!["role"]?.ToString() == "reviewer"), Is.True);
            Assert.That(activity.ToJsonString(), Does.Not.Contain("DO-NOT-PERSIST").And.Not.Contain("Bad {").And.Not.Contain("Intermediate note"));
            Assert.That(activity["status"]!.ToString(), Is.EqualTo("completed"));
            Assert.That(activity["endedAt"], Is.Not.Null);
        }

        [Test]
        public async Task AiActivity_ReviewRevision_OnlyCountsTheFinalPass()
        {
            PrepareAi();
            var replies = new[] { ValidTranslation, Revise, ValidTranslation, ValidReview };
            var index = 0;
            var pipeline = new AiPipeline(_project, new ScriptedProvider(_ => replies[index++]));
            var counts = new List<int>();
            var run = await pipeline.RunAsync(new AiOptions("translate", "en"), report => counts.Add(report.Activity!.Completed));
            Assert.That(counts, Is.EqualTo(new[] { 0, 0, 0, 1 }));
            Assert.That(run.Activity!.Completed, Is.EqualTo(1));
            Assert.That(run.Activity.Failed, Is.Zero);
        }

        [Test]
        public async Task AiActivity_CacheWriteConflict_CountsTheAffectedKeyOnce()
        {
            PrepareAi();
            var pipeline = new AiPipeline(_project, new ScriptedProvider(_ => ValidTranslation));
            var report = await pipeline.RunAsync(Drafts(), progress =>
            {
                if (progress.Success && progress.Results.Any())
                {
                    Change("loc.json", file => file["ai"]!["confidentialNamespaces"] = new JsonArray("menu"));
                }
            });
            Assert.That(report.Success, Is.False);
            Assert.That(report.Activity!.Completed, Is.EqualTo(1));
            Assert.That(report.Activity.Failed, Is.EqualTo(1));
        }

        [Test]
        public async Task AiActivity_ParallelBatches_BoundTheLogAndPreserveExactCounts()
        {
            PrepareAi();
            var store = new ProjectStore(_project);
            for (var i = 0; i < 69; i++)
            {
                store.Add("menu.extra" + i, "Next");
            }
            var provider = new ScriptedProvider(_ => """{"items":[{"n":1,"issues":[]}]}""");
            var pipeline = new AiPipeline(_project, provider);
            var options = new AiOptions("lint-source") { BatchSize = 1, Parallelism = 8, MaxCalls = 100, OutputBudget = 500000 };
            var report = await pipeline.RunAsync(options);
            Assert.That(report.Activity!.Completed, Is.EqualTo(70));
            Assert.That(report.Activity.Total, Is.EqualTo(70));
            Assert.That(report.Activity.Events, Has.Length.EqualTo(200));
            Assert.That(report.Activity.Omitted, Is.Positive);
            var cached = await pipeline.RunAsync(options);
            Assert.That(cached.Activity!.CacheHits, Is.EqualTo(70));
            Assert.That(cached.Activity.Calls, Is.Zero);
            Assert.That(cached.Activity.Events!.Any(item => item.Kind == "cache"), Is.True);
            Assert.That(cached.Activity.Id, Is.Not.EqualTo(report.Activity.Id));
        }

        [Test]
        public async Task AiActivity_HttpLimit_LogsAttemptsAndStatusWithoutTheRawError()
        {
            PrepareAi();
            var provider = new ScriptedProvider((_, _) =>
                throw new HttpRequestException("PRIVATE-HTTP-DETAIL", null, HttpStatusCode.TooManyRequests));
            var result = await new AiPipeline(_project, provider).RunAsync(Drafts());
            var activity = result.Activity!;
            Assert.That(activity.Status, Is.EqualTo("failed"));
            Assert.That(activity.Failed, Is.EqualTo(1));
            var failures = activity.Events!.Where(entry => entry.HttpStatus == 429).ToArray();
            Assert.That(failures.Select(entry => entry.Kind), Is.EqualTo(new[] { "retry", "retry", "transport" }));
            Assert.That(activity.Events!.Where(entry => entry.Kind == "request").Select(entry => entry.Attempt),
                Is.EqualTo(new[] { 1, 2, 3 }));
            Assert.That(result.Diagnostics.Single().Message, Does.Contain("429"));
            Assert.That(JsonSerializer.Serialize(activity), Does.Not.Contain("PRIVATE-HTTP-DETAIL"));
        }

        [Test]
        public async Task AiActivity_WriteEvents_IdentifyTheAffectedSlotWithoutText()
        {
            PrepareAi();
            var result = await new AiPipeline(_project, new ScriptedProvider(_ => ValidTranslation)).RunAsync(Drafts());
            var activity = JsonSerializer.SerializeToNode(result.Activity, JsonSerializerOptions.Web)!;
            var events = activity["events"]!.AsArray();
            Assert.That(LogEvents(activity), Does.Contain("write"));
            var written = events.Single(e => e!["kind"]!.ToString() == "draft")!;
            Assert.That(written["slot"]!.ToString(), Is.EqualTo("current"));
            Assert.That(activity.ToJsonString(), Does.Not.Contain("Start"));
        }

        [Test]
        public async Task AiActivity_RecentRuns_SkipBrokenReportsAndNeverExposeCliSecrets()
        {
            PrepareAi();
            var pipeline = new AiPipeline(_project, new ScriptedProvider(_ => ValidTranslation));
            var report = await pipeline.RunAsync(Drafts());
            var folder = Path.Combine(_project, ".loc", "runs");
            for (var i = 0; i < 12; i++)
            {
                var damaged = Path.Combine(folder, $"ai-{Guid.NewGuid():N}.json");
                File.WriteAllText(damaged, "{");
                File.SetLastWriteTimeUtc(damaged, DateTime.UtcNow.AddMinutes(1));
            }
            File.WriteAllText(Path.Combine(folder, $"ai-{Guid.NewGuid():N}.json"), """{"report":{"results":[]}}""");
            var invalidId = Guid.NewGuid().ToString("N");
            var invalid = report.Activity! with { Id = invalidId, Locale = "invalid locale", Operation = "unsupported" };
            var data = new { report = new { activity = invalid } };
            File.WriteAllText(Path.Combine(folder, $"ai-{invalidId}.json"), JsonSerializer.Serialize(data, JsonSerializerOptions.Web));
            if (!OperatingSystem.IsWindows())
            {
                var link = Path.Combine(folder, $"ai-{Guid.NewGuid():N}.json");
                var outside = Path.Combine(_root, "external-report.json");
                File.WriteAllText(outside, File.ReadAllText(Path.Combine(folder, $"ai-{report.Activity!.Id}.json"))
                    .Replace(report.Activity.Id, Path.GetFileNameWithoutExtension(link)[3..], StringComparison.Ordinal));
                File.CreateSymbolicLink(link, outside);
            }
            using var app = LaunchStudio();
            using var outsideClient = new HttpClient { BaseAddress = app.Client.BaseAddress };
            foreach (var path in new[] { "/api/ai/history", "/api/ai/activity" })
            {
                using var denied = await outsideClient.GetAsync(path);
                Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            }
            var history = await app.Get("/api/ai/history");
            Assert.That(history["runs"]!.AsArray().Single()!["id"]!.ToString(), Is.EqualTo(report.Activity!.Id));
            Assert.That(history.ToJsonString(), Does.Not.Contain("translation").And.Not.Contain("Start"));
        }
    }
}
