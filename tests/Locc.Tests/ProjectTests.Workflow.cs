using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Locc.Tooling;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        private void EnableReview()
        {
            Change("loc.json", settings => settings["workflow"] = new JsonObject { ["reviewEnabled"] = true });
        }

        [Test]
        public void Workflow_NewEmptyProject_DefaultsOffAndSupportsPreviewAndIdempotentWrites()
        {
            _project = Path.Combine(_root, "empty");
            Invoke(0, "project", "init", "--source", "ja", "--targets", "en");
            var config = Path.Combine(_project, "loc.json");
            var original = Hash(config);
            Assert.That(Invoke(0, "project", "review")["operation"]!["reviewEnabled"]!.GetValue<bool>(), Is.False);
            Assert.That(new ReviewWorkspace(_project).Page()["reviewEnabled"]!.GetValue<bool>(), Is.False);
            var preview = Invoke(0, "project", "review", "on", "--dry-run")["operation"]!;
            Assert.That(preview["dryRun"]!.GetValue<bool>(), Is.True);
            Assert.That(preview["files"]!.AsArray().Single()!.ToString(), Is.EqualTo("loc.json"));
            Assert.That(Hash(config), Is.EqualTo(original));
            Invoke(0, "project", "review", "on");
            Assert.That(ReadFile("loc.json")["workflow"]!["reviewEnabled"]!.GetValue<bool>(), Is.True);
            var again = Invoke(0, "project", "review", "on");
            Assert.That(again["operation"]!["files"]!.AsArray(), Is.Empty);
            Diagnostic(Invoke(2, "project", "review", "never"), "E-USAGE");
            Invoke(0, "project", "review", "off");
            Assert.That(new ReviewWorkspace(_project).Page()["reviewEnabled"]!.GetValue<bool>(), Is.False);
        }

        [TestCase("""{"reviewEnabled":"false"}""")]
        [TestCase("""{"reviewEnabled":null}""")]
        [TestCase("""{"reviewsEnabled":true}""")]
        [TestCase("true")]
        public void Workflow_MalformedSetting_FailsProjectValidation(string workflow)
        {
            Change("loc.json", config => config["workflow"] = JsonNode.Parse(workflow));
            Diagnostic(Run(1), "E-SCHEMA");
        }

        [Test]
        public void Workflow_ExistingProject_HumanCompletionFinalizesButDraftAndReopenStayPending()
        {
            OnlyMenu();
            var store = new ProjectStore(_project);
            var original = new ReviewWorkspace(_project);
            Assert.That(original.Page("en")["reviewEnabled"]?.GetValue<bool>(), Is.False);
            store.SaveDraft(store.Capture("menu.play", "en"), "Start", "writer", comment: "Keep this");
            Diagnostic(Run(1, profile: "release"), "E-TIER-STATE");
            Invoke(0, "translation", "complete", "menu.play", "--locale", "en", "--by", "writer");
            var finished = new ReviewWorkspace(_project);
            var page = finished.Page("en", status: "translated");
            var detail = finished.Detail(TestCatalog.Id, "en");
            Assert.That(detail["state"]!.ToString(), Is.EqualTo("translated"));
            Assert.That(detail["reviewEnabled"]!.GetValue<bool>(), Is.False);
            Assert.That(detail["current"]!["state"]!.ToString(), Is.EqualTo("approved"));
            Assert.That(page["counts"]!["translated"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(page["counts"]!["approved"], Is.Null);
            Assert.That(page["total"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(finished.Detail(TestCatalog.Id, "ja")["state"]!.ToString(), Is.EqualTo("source"));
            Run(0, profile: "release");
            store.Reopen(store.Capture("menu.play", "en"), "writer");
            var reopened = new ReviewWorkspace(_project).Detail(TestCatalog.Id, "en");
            Assert.That(reopened["state"]!.ToString(), Is.EqualTo("pending"));
            Assert.That(reopened["current"]!["text"]!.ToString(), Is.EqualTo("Start"));
            Assert.That(reopened["comment"]!.ToString(), Is.EqualTo("Keep this"));
            Diagnostic(Run(1, profile: "release"), "E-TIER-STATE");
        }

        [TestCase("submitted")]
        [TestCase("checked")]
        [TestCase("approved")]
        public void Workflow_Switch_RetainsProofsAndNeverFinalizesExistingText(string kind)
        {
            OnlyMenu();
            EnableReview();
            if (kind == "submitted")
            {
                Invoke(0, "translation", "complete", "menu.play", "--locale", "en", "--by", "writer");
            }
            else
            {
                SetState(kind);
            }
            string State() => new ReviewWorkspace(_project).Detail(TestCatalog.Id, "en")["state"]!.ToString();
            var file = Path.Combine(_project, MenuFile);
            var before = Hash(file);
            var enabled = kind == "approved" ? "approved" : "translated";
            Assert.That(State(), Is.EqualTo(enabled));
            Invoke(0, "project", "review", "off");
            Assert.That(State(), Is.EqualTo(kind == "approved" ? "translated" : "pending"));
            Assert.That(Hash(file), Is.EqualTo(before));
            Run(kind == "approved" ? 0 : 1, profile: "release");
            Invoke(0, "project", "review", "on");
            Assert.That(State(), Is.EqualTo(enabled));
            Assert.That(Hash(file), Is.EqualTo(before));
        }

        [Test]
        public async Task Workflow_StudioSwitch_RejectsAnOldEditAndAnOutdatedSettingsWrite()
        {
            OnlyMenu();
            using var app = LaunchStudio();
            var page = await app.Get("/api/page?locale=en");
            var edit = (await app.Get(PlayDetail))["edit"]!.ToString();
            var expectedVersion = page["inputVersion"]!.ToString();
            var input = Hash(Path.Combine(_project, MenuFile));
            var enabled = await app.Post("/api/workflow", new { reviewEnabled = true, expectedVersion });
            Assert.That(enabled["reviewEnabled"]!.GetValue<bool>(), Is.True);
            Assert.That((await app.Get("/api/page"))["reviewEnabled"]!.GetValue<bool>(), Is.True);
            await app.Post("/api/workflow", new { reviewEnabled = false, expectedVersion }, HttpStatusCode.Conflict);
            using var incomplete = new HttpRequestMessage(HttpMethod.Post, "/api/workflow")
            {
                Content = JsonContent.Create(new { reviewEnabled = false })
            };
            incomplete.Headers.Add("Origin", app.Origin);
            using var refused = await app.Client.SendAsync(incomplete);
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            await app.Post("/api/write", new { edit, action = "complete-translation" }, HttpStatusCode.Conflict);
            var current = await app.Get(PlayDetail);
            await app.Post("/api/workflow", new { reviewEnabled = false, expectedVersion = current["inputVersion"]!.ToString() });
            await app.Post("/api/write", new { edit = current["edit"]!.ToString(), action = "complete-translation" },
                HttpStatusCode.Conflict);
            Assert.That(Hash(Path.Combine(_project, MenuFile)), Is.EqualTo(input));
            Assert.That(ReadFile("loc.json")["workflow"]!["reviewEnabled"]!.GetValue<bool>(), Is.False);
        }

        [Test]
        public async Task Workflow_StudioAdoptsCandidate_FinalizesOnlyOnHumanCompletion()
        {
            OnlyMenu();
            var store = new ProjectStore(_project);
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "New game", "ai:writer", asCandidate: true);
            using var app = LaunchStudio();
            var detail = await app.Get(PlayDetail);
            var edit = detail["edit"]!.ToString();
            await app.Post("/api/write", new { edit, action = "complete-translation", text = "Bad {", useCandidate = true },
                HttpStatusCode.UnprocessableEntity);
            var completed = await app.Post("/api/write", new
            {
                edit,
                action = "complete-translation",
                useCandidate = true,
                comment = "Accepted"
            });
            var message = completed["message"]!;
            Assert.That(message["state"]!.ToString(), Is.EqualTo("translated"));
            Assert.That(message["current"]!["state"]!.ToString(), Is.EqualTo("approved"));
            Assert.That(message["current"]!["text"]!.ToString(), Is.EqualTo("New game"));
            Assert.That(message["candidate"], Is.Null);
            Assert.That(message["comment"]!.ToString(), Is.EqualTo("Accepted"));
            Run(0, profile: "release");
        }
    }
}
