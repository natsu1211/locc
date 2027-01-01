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
        [Test]
        public async Task Studio_LocalReview_AcceptsNoIdentityAndContinuesWithTheSavedEdit()
        {
            EnableReview();
            OnlyMenu();
            using var app = LaunchStudio();
            var original = await app.Get(PlayDetail);
            Assert.That(original["current"]!["origin"], Is.Null);
            var edit = original["edit"]!.ToString();
            using var forged = new HttpRequestMessage(HttpMethod.Post, "/api/write")
            {
                Content = JsonContent.Create(new { edit, action = "approve", by = "someone" })
            };
            forged.Headers.Add("Origin", app.Origin);
            using var rejected = await app.Client.SendAsync(forged);
            Assert.That(rejected.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));

            async Task<JsonNode> Write(string action, string? text = null)
            {
                var result = await app.Post("/api/write", new { edit, action, text });
                var message = result["message"]!;
                Assert.That(message["id"]!.ToString(), Is.EqualTo(TestCatalog.Id));
                Assert.That(message["edit"]!.ToString(), Is.Not.EqualTo(edit));
                edit = message["edit"]!.ToString();
                return message;
            }

            var saved = await Write("save", "Go");
            Assert.That(saved["current"]!["text"]!.ToString(), Is.EqualTo("Go"));
            var approved = await Write("approve");
            Assert.That(approved["state"]!.ToString(), Is.EqualTo("approved"));
            Assert.That(approved["current"]!["by"], Is.Null);
            Assert.That(Current(ReadFile(MenuFile))["by"]!.ToString(), Is.EqualTo("local"));
            Run(0, profile: "release");
            var draft = await Write("reopen");
            Assert.That(draft["state"]!.ToString(), Is.EqualTo("pending"));
            Assert.That(draft["current"]!["text"]!.ToString(), Is.EqualTo("Go"));
            Run(1, profile: "release");
            var missing = await Write("clear-translation");
            Assert.That(missing["state"]!.ToString(), Is.EqualTo("pending"));
            Assert.That(missing["current"], Is.Null);
            Assert.That((await Write("save", "Again"))["current"]!["text"]!.ToString(), Is.EqualTo("Again"));
        }

        [Test]
        public async Task Studio_LocalReset_RejectsAChangedCandidateAndNeverTouchesTheSource()
        {
            using var app = LaunchStudio();
            var detail = await app.Get(PlayDetail);
            var source = Hash(Path.Combine(_project, JapaneseMenu));
            Invoke(0, "translation", "edit", "menu.play", "--locale", "en", "--text", "Outside", "--slot", "candidate", "--by", "author");
            var conflict = await app.Post("/api/write",
                new { action = "clear-translation", edit = detail["edit"]!.ToString() }, HttpStatusCode.Conflict);
            var latest = conflict["latest"]!;
            Assert.That(latest["candidate"]!["text"]!.ToString(), Is.EqualTo("Outside"));
            Assert.That(latest["candidate"]!["origin"], Is.Null);
            var result = await app.Post("/api/write", new { action = "clear-translation", edit = latest["edit"]!.ToString() });
            Assert.That(result["message"]!["candidate"], Is.Null);
            Assert.That(Hash(Path.Combine(_project, JapaneseMenu)), Is.EqualTo(source));
            Assert.That((await app.Get("/api/message/" + TestCatalog.Id + "?locale=ja"))["edit"], Is.Null);
        }

        [Test]
        public async Task Studio_LocalProgress_CountsMachineChecksAsTranslatedAndKeepsAttentionFlags()
        {
            EnableReview();
            SetState("checked");
            using var app = LaunchStudio();
            var detail = await app.Get(PlayDetail);
            Assert.That(detail["state"]!.ToString(), Is.EqualTo("translated"));
            var drafts = await app.Get("/api/page?locale=en&status=pending");
            Assert.That(drafts["counts"]!["checked"], Is.Null);
            Assert.That(drafts["counts"]!["translated"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(drafts["total"]!.GetValue<int>(), Is.EqualTo(4));
            await app.Post("/api/write", new { action = "approve", edit = detail["edit"]!.ToString() });
            var approved = await app.Get("/api/page?locale=en&status=approved&group=menu&focus=" + TestCatalog.Id);
            Assert.That(approved["total"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(approved["rows"]![0]!["state"]!.ToString(), Is.EqualTo("approved"));
            Invoke(0, "message", "set", "menu.play", "--text", "違う");
            var progress = new ReviewWorkspace(_project).Page("en", status: "pending", focus: TestCatalog.Id);
            var stale = progress["rows"]!.AsArray().Single(row => row!["id"]!.ToString() == TestCatalog.Id)!;
            Assert.That(stale["flags"]!.AsArray().Select(f => f!.ToString()), Contains.Item("stale"));
            Assert.That(stale["state"]!.ToString(), Is.EqualTo("pending"));
        }

        [Test]
        public void Workspace_IdenticalInputs_KeepTheSameRevisionAcrossReloads()
        {
            var revision = new ReviewWorkspace(_project).Page("en")["inputVersion"]?.ToString();
            Assert.That(revision, Is.Not.Null.And.Not.Empty);
            var unchanged = new ReviewWorkspace(_project).Detail(TestCatalog.Id, "en");
            Assert.That(unchanged["inputVersion"]!.ToString(), Is.EqualTo(revision));
            Invoke(0, "translation", "edit", "menu.play", "--locale", "en", "--text", "New text", "--by", "local");
            var changed = new ReviewWorkspace(_project).Page("en");
            Assert.That(changed["inputVersion"]!.ToString(), Is.Not.EqualTo(revision));
        }

        [Test]
        public void Workspace_ContinueDraft_RefusesAnInterveningChange()
        {
            var store = new ProjectStore(_project);
            var first = store.SaveDraft(store.Capture("menu.play", "en"), "Local", "local");
            var workspace = new ReviewWorkspace(_project);
            Assert.That(workspace.Capture(TestCatalog.Id, "en", first).Current, Is.EqualTo("Local"));
            store.Move("menu.play", "menu.start");
            var updated = new ReviewWorkspace(_project);
            Assert.That(() => updated.Capture(TestCatalog.Id, "en", first),
                Throws.TypeOf<ProjectError>().With.Property("Code").EqualTo("E-CONFLICT"));
        }

        [Test]
        public void Workspace_FilteredFocus_FindsTheSelectedIdWithinTheNewState()
        {
            var workspace = new ReviewWorkspace(_project);
            var found = workspace.Page("en", group: "shop", status: "pending", limit: 1, focus: Purchase);
            Assert.That(found["offset"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(found["rows"]![0]!["id"]!.ToString(), Is.EqualTo(Purchase));
        }
    }
}
