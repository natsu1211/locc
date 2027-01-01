using System.IO;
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
        public async Task Studio_SlotCommands_UseOriginalReviewAndRejectUnexpectedFields()
        {
            OnlyMenu();
            SetState("approved");
            var store = new ProjectStore(_project);
            store.ApplyReview(store.Capture("menu.play", "en"), Reviewer,
                new[] { new ReviewIssue("question", "error", "Which screen?") });
            Change(JapaneseMenu, file => file["messages"]!["play"]!["desc"] = "Entry screen");
            using var app = LaunchStudio();
            async Task<string> Open()
            {
                return (await app.Get(PlayDetail))["edit"]!.ToString();
            }

            var old = await Open();
            await app.Post("/api/write", new { edit = await Open(), action = "ack" });
            await app.Post("/api/write", new { edit = old, action = "resolve", issue = 0 }, HttpStatusCode.Conflict);
            await app.Post("/api/write", new { edit = await Open(), action = "resolve", issue = 0 });
            Assert.That(Current(ReadFile(MenuFile))["issues"]![0]!["resolvedBy"]!.ToString(), Is.EqualTo("human:local"));
            foreach (var action in new[] { "reject", "accept" })
            {
                await app.Post("/api/write", new { edit = await Open(), action = "save", slot = "candidate", text = "Go" });
                await app.Post("/api/write", new { edit = await Open(), action });
                Assert.That(Entry(ReadFile(MenuFile))["candidate"], Is.Null);
                Assert.That(Current(ReadFile(MenuFile))["text"]!.ToString(), Is.EqualTo(action == "reject" ? "Play" : "Go"));
            }
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/write")
            {
                Content = JsonContent.Create(new { edit = await Open(), action = "approve", project = _root })
            };
            request.Headers.Add("Origin", app.Origin);
            using var response = await app.Client.SendAsync(request);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(Current(ReadFile(MenuFile))["state"]!.ToString(), Is.EqualTo("draft"));
        }

        private static async Task<JsonObject> UploadImport(StudioProbe app, byte[] data, string? confirmation = null,
            HttpStatusCode expected = HttpStatusCode.OK, string options = "")
        {
            var query = "/api/import?" + (confirmation == null ? "dryRun=true" : "dryRun=false&confirmation=" + confirmation);
            using var message = new HttpRequestMessage(HttpMethod.Post, query + options) { Content = new ByteArrayContent(data) };
            message.Headers.Add("Origin", app.Origin);
            using var response = await app.Client.SendAsync(message);
            var body = await response.Content.ReadAsStringAsync();
            Assert.That(response.StatusCode, Is.EqualTo(expected), body);
            return JsonNode.Parse(body)!.AsObject();
        }

        [Test]
        public async Task Studio_WorkbookImport_BindsBytesFormatLocaleAndVersionBeforeWritingCandidate()
        {
            OnlyMenu();
            SetState("approved");
            using var app = LaunchStudio();
            var original = await app.Client.GetByteArrayAsync("/api/export?locale=en");
            var updated = EditSheet(original, sheet => SetCell(SheetRow(sheet, "menu.play"), 'C', "New text"));
            const string Format = "&format=xlsx";
            var same = await UploadImport(app, original, options: Format);
            Assert.That(same["unchanged"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(same["confirmation"], Is.Null);
            async Task<string> Preview()
            {
                var result = await UploadImport(app, updated, options: Format);
                Assert.That(result["locale"]!.ToString(), Is.EqualTo("en"));
                Assert.That(result["candidates"]!.GetValue<int>(), Is.EqualTo(1));
                Assert.That(result["changed"]!.GetValue<int>(), Is.EqualTo(1));
                Assert.That(result["keys"]![0]!.ToString(), Is.EqualTo("menu.play"));
                return result["confirmation"]!.ToString();
            }

            await UploadImport(app, original, await Preview(), HttpStatusCode.Conflict, Format);
            await UploadImport(app, updated, await Preview(), HttpStatusCode.Conflict, "&format=json");
            await UploadImport(app, updated, await Preview(), HttpStatusCode.Conflict, Format + "&locale=ja");
            var stale = await Preview();
            Change(MenuFile, file => Entry(file)["comment"] = "Keep me");
            await UploadImport(app, updated, stale, HttpStatusCode.Conflict, Format);
            Assert.That(Entry(ReadFile(MenuFile))["candidate"], Is.Null);
            var fresh = await Preview();
            var result = await UploadImport(app, updated, fresh, options: Format);
            Assert.That(result["changed"]!.GetValue<int>(), Is.EqualTo(1));
            var saved = Entry(ReadFile(MenuFile));
            Assert.That(saved["comment"]!.ToString(), Is.EqualTo("Keep me"));
            Assert.That(saved["current"]!["state"]!.ToString(), Is.EqualTo("approved"));
            Assert.That(saved["candidate"]!["origin"]!.ToString(), Is.EqualTo("human:local"));
            Assert.That((await app.Get(PlayDetail))["candidate"]!["text"]!.ToString(), Is.EqualTo("New text"));
            await UploadImport(app, updated, fresh, HttpStatusCode.Conflict, Format);
        }

        [Test]
        public async Task Studio_WorkbookImport_MixedReport_OnlyConfirmsValidRows()
        {
            using var app = LaunchStudio();
            var original = await app.Client.GetByteArrayAsync("/api/export?locale=en");
            var updated = EditSheet(original, sheet =>
            {
                SetCell(SheetRow(sheet, "menu.play"), 'C', "Go");
                SetCell(SheetRow(sheet, "test.literal"), 'L', "invalid");
            });
            var plan = await UploadImport(app, updated, options: "&format=xlsx");
            Assert.That(plan["changed"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(plan["diagnostics"]![0]!["code"]!.ToString(), Is.EqualTo("E-XLSX"));
            Assert.That(Entry(ReadFile(MenuFile))["candidate"], Is.Null);
            var unchanged = Hash(Path.Combine(_project, "translations/en/test.json"));
            var saved = await UploadImport(app, updated, plan["confirmation"]!.ToString(), options: "&format=xlsx");
            Assert.That(saved["success"]!.GetValue<bool>(), Is.False);
            Assert.That(saved["changed"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(Entry(ReadFile(MenuFile))["candidate"]!["text"]!.ToString(), Is.EqualTo("Go"));
            Assert.That(Hash(Path.Combine(_project, "translations/en/test.json")), Is.EqualTo(unchanged));
        }

        [Test]
        public async Task Studio_WorkbookImport_RejectsOtherFormatsAndNonLoccHeaders()
        {
            using var app = LaunchStudio();
            var original = await app.Client.GetByteArrayAsync("/api/export?locale=en");
            var foreign = EditSheet(original, sheet => SetCell(SheetRow(sheet, "Key"), 'L', "other"));
            var invalid = await UploadImport(app, foreign, expected: HttpStatusCode.UnprocessableEntity, options: "&format=xlsx");
            Assert.That(invalid["diagnostic"]!["code"]!.ToString(), Is.EqualTo("E-XLSX"));
            Assert.That(invalid["confirmation"], Is.Null);
            await UploadImport(app, original, expected: HttpStatusCode.BadRequest, options: "&format=csv");
            var scoped = await UploadImport(app, original, options: "&locale=en");
            Assert.That(scoped["unchanged"]!.GetValue<int>(), Is.EqualTo(5));
        }

        [Test]
        public async Task Studio_JsonImport_BindsFileBytesAndProjectVersionOnce()
        {
            OnlyMenu();
            using var app = LaunchStudio();
            var input = """{"schemaVersion":1,"namespace":"menu","messages":{"continue":{"text":"続ける"}}}"""u8.ToArray();
            async Task<string> Preview()
            {
                var plan = await UploadImport(app, input);
                Assert.That(plan["namespace"]!.ToString(), Is.EqualTo("menu"));
                Assert.That(plan["changed"]!.GetValue<int>(), Is.EqualTo(1));
                Assert.That(plan["confirmation"], Is.Not.Null);
                return plan["confirmation"]!.ToString();
            }

            await UploadImport(app, input, "wrong", HttpStatusCode.Conflict);
            await UploadImport(app, [.. input, 32], await Preview(), HttpStatusCode.Conflict);
            var old = await Preview();
            Change(JapaneseMenu, file => file["messages"]!["play"]!["desc"] = "Updated");
            await UploadImport(app, input, old, HttpStatusCode.Conflict);
            Assert.That(ReadFile(JapaneseMenu)["messages"]!["continue"], Is.Null);
            var confirmed = await Preview();
            var result = await UploadImport(app, input, confirmed);
            Assert.That(result["changed"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That((await app.Get("/api/page"))["total"]!.GetValue<int>(), Is.EqualTo(2));
            Assert.That(ReadFile(JapaneseMenu)["messages"]!["play"]!["desc"]!.ToString(), Is.EqualTo("Updated"));
            await UploadImport(app, input, confirmed, HttpStatusCode.Conflict);
            var duplicate = await UploadImport(app, input);
            Assert.That(duplicate["changed"]!.GetValue<int>(), Is.Zero);
            Assert.That(duplicate["confirmation"], Is.Null);
        }

        [Test]
        public async Task Studio_AiSelection_ResolvesRenamedIdsWithoutSelectingReusedKeys()
        {
            PrepareAi();
            using var server = new ApiProbe();
            using var app = LaunchStudio(server);
            Invoke(0, "message", "move", "menu.play", "menu.start");
            Invoke(0, "message", "add", "menu.play", "--text", "他の項目");
            var ids = new[] { TestCatalog.Id };
            const string Plan = "/api/ai/plan?provider=custom-api";
            var plan = await app.Post(Plan, new { operation = "translate", locale = "en", draftOnly = true, dryRun = true, ids });
            var results = plan["results"]!.AsArray();
            Assert.That(results, Has.Count.EqualTo(1));
            Assert.That(results[0]!["key"]!.ToString(), Is.EqualTo("menu.start"));
            await app.Post(Plan, new { operation = "translate", locale = "en", dryRun = true, ids, keys = new[] { "menu.play" } },
                HttpStatusCode.UnprocessableEntity);
            var missing = await app.Post(Plan, new
            {
                operation = "translate",
                locale = "en",
                dryRun = true,
                ids = new[] { TestCatalog.Id, "00000000-0000-4000-8000-000000000001" }
            }, HttpStatusCode.UnprocessableEntity);
            Assert.That(missing["diagnostic"]!["code"]!.ToString(), Is.EqualTo("E-REF-MISSING"));
            await app.Post("/api/ai/start", new { confirmation = plan["confirmation"]!.ToString() });
            ApiProbe.Reply(await server.Next(), ApiReply("custom-api", ValidTranslation));
            var state = await WaitForJob(app);
            Assert.That(state["report"]!["results"]![0]!["key"]!.ToString(), Is.EqualTo("menu.start"));
        }

        [Test]
        public async Task Studio_AiConfirmation_RejectsChangedProjectBeforeDispatchOrCache()
        {
            PrepareAi();
            using var app = LaunchStudio();
            var plan = await app.Post("/api/ai/plan?provider=custom-api", new { operation = "translate", locale = "en", dryRun = true });
            Assert.That(plan["confirmation"], Is.Not.Null);
            var confirmation = plan["confirmation"]!.ToString();
            Invoke(0, "message", "set", "menu.play", "--text", "初めから");
            await app.Post("/api/ai/start", new { confirmation });
            var state = await WaitForJob(app);
            Assert.That(state["diagnostic"]!["code"]!.ToString(), Is.EqualTo("E-INPUT-CHANGED"));
            Assert.That(state["report"], Is.Null);
            Assert.That(Entry(ReadFile(MenuFile))["current"], Is.Null);
            Assert.That(Directory.Exists(Path.Combine(_project, ".loc", "cache")), Is.False);
            await app.Post("/api/ai/start", new { confirmation }, HttpStatusCode.Conflict);
        }

        private static async Task<JsonObject> WaitForJob(StudioProbe app)
        {
            JsonObject state;
            do
            {
                state = await app.Get("/api/ai");
            } while (state["running"]!.GetValue<bool>());
            return state;
        }
    }
}
