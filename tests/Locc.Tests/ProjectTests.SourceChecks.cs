using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Locc.Tooling;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        private const string ChecksPath = "/api/ai/source-checks";

        private const string SourceWarnings = """
            {"items":[{"n":1,"issues":[
              {"code":"context","severity":"warning","message":"What starts?","suggestion":"Specify <b>new game</b>."},
              {"code":"tone","severity":"info","message":"Check the tone."}
            ]}]}
            """;

        private async Task<string> CheckSource(string reply = SourceWarnings)
        {
            var service = new AiPipeline(_project, new ScriptedProvider(_ => reply));
            var report = await service.RunAsync(new AiOptions("lint-source") { UseCache = false });
            return report.Activity!.Id;
        }

        [Test]
        public async Task SourceChecks_LaterJobs_RetainSourceFindingsOutsideTheLog()
        {
            PrepareAi();
            new ProjectStore(_project).Add("menu.quit", "終了");
            var input = JsonNode.Parse(SourceWarnings)!;
            input["items"]!.AsArray().Add(new JsonObject { ["n"] = 2, ["issues"] = new JsonArray() });
            var id = await CheckSource(input.ToJsonString());
            var file = Path.Combine(_project, ".loc/runs", $"ai-{id}.json");
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-5));
            for (var i = 0; i < 11; i++)
            {
                var path = Path.Combine(_project, ".loc/runs", $"ai-{Guid.NewGuid():N}.json");
                var other = Path.GetFileNameWithoutExtension(path)[3..];
                File.WriteAllText(path, File.ReadAllText(file).Replace(id, other).Replace("lint-source", "translate"));
            }
            using var app = LaunchStudio();
            var history = (await app.Get("/api/ai/history"))["runs"]!.AsArray();
            Assert.That(history, Has.Count.EqualTo(10));
            Assert.That(history.ToJsonString(), Does.Not.Contain("What starts?").And.Not.Contain(id));
            var runs = (await app.Get(ChecksPath))["runs"]!.AsArray();
            var run = runs.Single()!;
            Assert.That(run["id"]!.ToString(), Is.EqualTo(id));
            Assert.That(run["checkedCount"]!.GetValue<int>(), Is.EqualTo(2));
            Assert.That(run["issueCount"]!.GetValue<int>(), Is.EqualTo(2));
            Assert.That(run["remaining"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(runs.ToJsonString(), Does.Not.Contain("What starts?"));
            var result = await app.Get(ChecksPath + "/" + id);
            var item = result["items"]!.AsArray().Single()!;
            Assert.That(item["key"]!.ToString(), Is.EqualTo("menu.play"));
            Assert.That(item["id"]!.ToString(), Is.EqualTo(TestCatalog.Id));
            Assert.That(item["source"]!.ToString(), Is.EqualTo("開始"));
            Assert.That(item["changed"]!.GetValue<bool>(), Is.False);
            Assert.That(item["issues"]![0]!["suggestion"]!.ToString(), Is.EqualTo("Specify <b>new game</b>."));
        }

        [Test]
        public async Task SourceChecks_ChangedAndReusedKey_LinksToTheCheckedIdentity()
        {
            PrepareAi();
            var id = await CheckSource();
            var store = new ProjectStore(_project);
            store.Move("menu.play", "menu.start");
            store.Add("menu.play", "別のボタン");
            SetSource(store, "menu.start", "ゲーム開始");
            using var app = LaunchStudio();
            var row = (await app.Get(ChecksPath + "/" + id))["items"]!.AsArray().Single()!;
            Assert.That(row["key"]!.ToString(), Is.EqualTo("menu.play"));
            Assert.That(row["currentKey"]!.ToString(), Is.EqualTo("menu.start"));
            Assert.That(row["id"]!.ToString(), Is.EqualTo(TestCatalog.Id));
            Assert.That(row["source"]!.ToString(), Is.EqualTo("ゲーム開始"));
            Assert.That(row["changed"]!.GetValue<bool>(), Is.True);
        }

        [Test]
        public async Task SourceChecks_LegacyReport_ShowsFindingsAndLabelsKeyLookup()
        {
            PrepareAi();
            var id = await CheckSource();
            Change($".loc/runs/ai-{id}.json", root =>
            {
                var item = root["report"]!["results"]![0]!.AsObject();
                item.Remove("id");
                item.Remove("revision");
                item.Remove("context");
                item["other"] = "private provider response";
            });
            using var app = LaunchStudio();
            var result = await app.Get(ChecksPath + "/" + id);
            Assert.That(result.ToJsonString(), Does.Not.Contain("private provider response"));
            var item = result["items"]!.AsArray().Single()!;
            Assert.That(item["legacy"]!.GetValue<bool>(), Is.True);
            Assert.That(item["id"]!.ToString(), Is.EqualTo(TestCatalog.Id));
            Assert.That(item["issues"]![0]!["message"]!.ToString(), Is.EqualTo("What starts?"));
        }

        [Test]
        public async Task SourceChecks_Confirmation_IsReversibleLocalToOneRunAndDoesNotChangeAuthoringFiles()
        {
            PrepareAi();
            var id = await CheckSource();
            var other = await CheckSource();
            var source = Hash(Path.Combine(_project, JapaneseMenu));
            var translation = Hash(Path.Combine(_project, MenuFile));
            var original = Hash(Path.Combine(_project, ".loc/runs", $"ai-{id}.json"));
            var url = ChecksPath + "/" + id;
            using (var app = LaunchStudio())
            {
                await app.Post(url + "/confirm", new { key = "missing.key", confirmed = true }, HttpStatusCode.UnprocessableEntity);
                var marked = await app.Post(url + "/confirm", new { key = "menu.play", confirmed = true });
                Assert.That(marked["remaining"]!.GetValue<int>(), Is.Zero);
                await app.Post(url + "/confirm", new { key = "menu.play", confirmed = true });
            }
            using var reopened = LaunchStudio();
            Assert.That((await reopened.Get(url))["items"]![0]!["confirmed"]!.GetValue<bool>(), Is.True);
            Assert.That((await reopened.Get(ChecksPath + "/" + other))["items"]![0]!["confirmed"]!.GetValue<bool>(), Is.False);
            var reset = await reopened.Post(url + "/confirm", new { key = "menu.play", confirmed = false });
            Assert.That(reset["remaining"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That((await reopened.Get(url))["items"]![0]!["confirmed"]!.GetValue<bool>(), Is.False);
            Assert.That(Hash(Path.Combine(_project, JapaneseMenu)), Is.EqualTo(source));
            Assert.That(Hash(Path.Combine(_project, MenuFile)), Is.EqualTo(translation));
            Assert.That(Hash(Path.Combine(_project, ".loc/runs", $"ai-{id}.json")), Is.EqualTo(original));
            await reopened.Post(url + "/confirm", new { key = "menu.play", confirmed = true });
            Invoke(0, "ai", "clean", "--dry-run");
            Assert.That((await reopened.Get(url))["items"]![0]!["confirmed"]!.GetValue<bool>(), Is.True);
            Invoke(0, "ai", "clean");
            Assert.That(Directory.EnumerateFiles(Path.Combine(_project, ".loc/runs")), Is.Empty);
            Assert.That((await reopened.Get(ChecksPath))["runs"]!.AsArray(), Is.Empty);
        }

        [Test]
        public async Task SourceChecks_BrokenResultRows_DoNotHideOtherChecks()
        {
            PrepareAi();
            var original = await CheckSource();
            foreach (var invalid in new[] { "null", """{"key":"menu.play","status":"issues","issues":[null]}""" })
            {
                var id = Guid.NewGuid().ToString("N");
                var file = $".loc/runs/ai-{id}.json";
                var data = ReadFile($".loc/runs/ai-{original}.json");
                data["report"]!["activity"]!["id"] = id;
                data["report"]!["results"]![0] = JsonNode.Parse(invalid);
                WriteJson(file, data);
            }
            using var app = LaunchStudio();
            var runs = (await app.Get(ChecksPath))["runs"]!.AsArray();
            Assert.That(runs.Single()!["id"]!.ToString(), Is.EqualTo(original));
        }

        [Test]
        public async Task SourceChecks_DamagedReadProgress_PreservesFindingsAndCanBeConfirmedAgain()
        {
            PrepareAi();
            var id = await CheckSource();
            var url = ChecksPath + "/" + id;
            using var app = LaunchStudio();
            await app.Post(url + "/confirm", new { key = "menu.play", confirmed = true });
            File.WriteAllText(Path.Combine(_project, $".loc/runs/ai-{id}.seen.json"), "[");
            var latest = (await app.Get(ChecksPath))["runs"]!.AsArray().Single()!;
            Assert.That(latest["remaining"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That((await app.Get(url))["items"]![0]!["confirmed"]!.GetValue<bool>(), Is.False);
            await app.Post(url + "/confirm", new { key = "menu.play", confirmed = true });
            Assert.That((await app.Get(url))["items"]![0]!["confirmed"]!.GetValue<bool>(), Is.True);
        }

        [Test]
        public async Task SourceChecks_OlderPropertyOrderAndPartialRun_ShowOnlyCompletedFindings()
        {
            PrepareAi();
            var id = await CheckSource();
            Change($".loc/runs/ai-{id}.json", run =>
            {
                run.Remove("operation");
                run["operation"] = "lint-source";
                var activity = run["report"]!["activity"]!;
                activity["status"] = "cancelled";
                activity["total"] = 3;
                activity["completed"] = 2;
                activity["failed"] = 1;
                run["report"]!["results"]!.AsArray().Add(JsonNode.Parse(
                    """{"key":"menu.back","status":"failed","issues":[]}"""));
            });
            using var app = LaunchStudio();
            var latest = (await app.Get(ChecksPath))["runs"]!.AsArray().Single()!;
            Assert.That(latest["status"]!.ToString(), Is.EqualTo("cancelled"));
            Assert.That(latest["total"]!.GetValue<int>(), Is.EqualTo(3));
            Assert.That(latest["checkedCount"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(latest["remaining"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(latest["issueCount"]!.GetValue<int>(), Is.EqualTo(2));
        }

        [Test]
        public async Task SourceChecks_ConcurrentConfirmations_MergeProgressWithoutRewritingTheReport()
        {
            PrepareAi();
            new ProjectStore(_project).Add("menu.quit", "終了");
            var input = JsonNode.Parse(SourceWarnings)!;
            var next = input["items"]![0]!.DeepClone();
            next["n"] = 2;
            input["items"]!.AsArray().Add(next);
            var id = await CheckSource(input.ToJsonString());
            var url = ChecksPath + "/" + id;
            using var app = LaunchStudio();
            await Task.WhenAll(new[] { "menu.play", "menu.quit" }.Select(key =>
                app.Post(url + "/confirm", new { key, confirmed = true })));
            var result = await app.Get(url);
            Assert.That(result["remaining"]!.GetValue<int>(), Is.Zero);
            Assert.That(result["items"]!.AsArray().All(row => row!["confirmed"]!.GetValue<bool>()), Is.True);
        }

        [Test]
        public async Task SourceChecks_DamagedAndUnrelatedReports_OnlyExposeValidLocalChecksToTheSession()
        {
            PrepareAi();
            var clean = await CheckSource("""{"items":[{"n":1,"issues":[]}]}""");
            var other = await new AiPipeline(_project, new ScriptedProvider(_ => ValidTranslation)).RunAsync(Drafts());
            var folder = Path.Combine(_project, ".loc/runs");
            File.WriteAllText(Path.Combine(folder, $"ai-{Guid.NewGuid():N}.json"), "{");
            if (!OperatingSystem.IsWindows())
            {
                var linkId = Guid.NewGuid().ToString("N");
                var external = Path.Combine(_root, "external.json");
                File.WriteAllText(external, File.ReadAllText(Path.Combine(folder, $"ai-{clean}.json")).Replace(clean, linkId));
                File.CreateSymbolicLink(Path.Combine(folder, $"ai-{linkId}.json"), external);
            }
            using var app = LaunchStudio();
            using var outsider = new HttpClient { BaseAddress = app.Client.BaseAddress };
            foreach (var path in new[] { ChecksPath, ChecksPath + "/" + clean })
            {
                using var denied = await outsider.GetAsync(path);
                Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            }
            var run = (await app.Get(ChecksPath))["runs"]!.AsArray().Single()!;
            Assert.That(run["id"]!.ToString(), Is.EqualTo(clean));
            Assert.That(run["checkedCount"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(run["issueCount"]!.GetValue<int>(), Is.Zero);
            Assert.That((await app.Get(ChecksPath + "/" + clean))["items"]!.AsArray(), Is.Empty);
            using var invalid = await app.Client.GetAsync(ChecksPath + "/" + other.Activity!.Id);
            Assert.That(invalid.StatusCode, Is.EqualTo(HttpStatusCode.UnprocessableEntity));
        }
    }
}
