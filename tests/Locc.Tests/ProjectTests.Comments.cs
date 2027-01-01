using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Locc.Tooling;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        [Test]
        public void Workspace_PendingQueue_IncludesEmptySavedAndCommentOnlyMessages()
        {
            EnableReview();
            var store = new ProjectStore(_project);
            store.ClearTranslation(store.Capture("menu.play", "en"));
            store.ClearTranslation(store.Capture("test.literal", "en"));
            store.SaveComment(store.Capture("menu.play", "en"), "Review reminder", "editor");
            store.CompleteTranslation(store.Capture("test.multi_select", "en"), "translator");
            store.Approve(store.Capture("shop.purchase_success", "en"), "reviewer");
            var workspace = new ReviewWorkspace(_project);
            var pending = workspace.Page("en", status: "pending");
            Assert.That(pending["counts"]!["pending"]?.GetValue<int>(), Is.EqualTo(3));
            Assert.That(pending["counts"]!["missing"], Is.Null);
            Assert.That(pending["counts"]!["draft"], Is.Null);
            var rows = pending["rows"]!.AsArray();
            Assert.That(rows.Select(row => row!["key"]!.ToString()),
                Is.EqualTo(new[] { "menu.play", "shop.buy_confirm", "test.literal" }));
            Assert.That(rows[0]!["hasComment"]!.GetValue<bool>(), Is.True);
            Assert.That(rows[1]!["hasComment"]!.GetValue<bool>(), Is.False);
            Assert.That(pending.ToJsonString(), Does.Not.Contain("Review reminder"));
            Assert.That(workspace.Detail(TestCatalog.Id, "en")["state"]!.ToString(), Is.EqualTo("pending"));
        }

        [Test]
        public void Comments_BeforeTranslation_DoNotCreateTextOrCountAsTranslated()
        {
            OnlyMenu();
            Invoke(0, "translation", "clear", "menu.play", "--locale", "en");
            var file = Path.Combine(_project, MenuFile);
            var original = Hash(file);
            const string Note = "Keep {literal}.\n<確認> 🎮";
            Invoke(0, "translation", "edit", "menu.play", "--locale", "en", "--by", "translator", "--comment", Note, "--dry-run");
            Assert.That(Hash(file), Is.EqualTo(original));
            Invoke(0, "translation", "edit", "menu.play", "--locale", "en", "--by", "translator", "--comment", Note);
            var detail = new ReviewWorkspace(_project).Detail(TestCatalog.Id, "en");
            Assert.That(detail["current"], Is.Null);
            Assert.That(detail["comment"]!.ToString(), Is.EqualTo(Note));
            Assert.That(EnglishStatus(Run(0, "status"))["current"], Is.Null);
            Run(1, profile: "release");
            Invoke(0, "translation", "edit", "menu.play", "--locale", "en", "--by", "translator", "--comment=");
            Assert.That(ReadFile(MenuFile)["entries"]!.AsObject(), Is.Empty);
        }

        [Test]
        public void Comments_EditingReviewedNotes_PreservesProofAndCatalog()
        {
            OnlyMenu();
            SetState("approved");
            const string Note = "Internal review message";
            Run(0, "build", "release", _output);
            var catalog = Hash(Catalog("en"));
            var before = Current(ReadFile(MenuFile));
            Invoke(0, "translation", "edit", "menu.play", "--locale", "en", "--by", "proofreader", "--comment", Note);
            var after = ReadFile(MenuFile);
            Assert.That(JsonNode.DeepEquals(Current(after), before), Is.True);
            Assert.That(Entry(after)["comment"]!.ToString(), Is.EqualTo(Note));
            Run(0, "build", "release", _output);
            Assert.That(Hash(Catalog("en")), Is.EqualTo(catalog));
            Assert.That(File.ReadAllText(Catalog("en")), Does.Not.Contain(Note));
            Invoke(0, "translation", "edit", "menu.play", "--locale", "en", "--by", "proofreader", "--comment", "");
            Assert.That(Entry(ReadFile(MenuFile)).ContainsKey("comment"), Is.False);
            Assert.That(JsonNode.DeepEquals(Current(ReadFile(MenuFile)), before), Is.True);
        }

        [Test]
        public void Comments_SubmissionReviewAndReturn_UpdateTogetherAndPreserveTheOtherLanguage()
        {
            EnableReview();
            OnlyMenu();
            Change("loc.json", config => config["locales"]!.AsArray().Add("zh-Hans"));
            Invoke(0, "translation", "edit", "menu.play", "--locale", "zh-Hans", "--by", "translator", "--comment", "开始按钮");
            Invoke(0, "translation", "edit", "menu.play", "--locale", "en", "--by", "translator", "--text", "Start", "--comment", "Question");
            var before = ReadFile(MenuFile);
            Assert.That(Entry(before)["comment"]!.ToString(), Is.EqualTo("Question"));
            Assert.That(Current(before)["text"]!.ToString(), Is.EqualTo("Start"));
            Diagnostic(Invoke(1, "translation", "complete", "menu.play", "--locale", "en", "--by", "translator",
                "--text", "Invalid {", "--comment", "Rejected"), "E-SYNTAX");
            Assert.That(JsonNode.DeepEquals(ReadFile(MenuFile), before), Is.True);
            Invoke(0, "translation", "complete", "menu.play", "--locale", "en", "--by", "translator",
                "--text", "Play now", "--comment", "Please check");
            var submitted = Current(ReadFile(MenuFile));
            Assert.That(Entry(ReadFile(MenuFile))["comment"]!.ToString(), Is.EqualTo("Please check"));
            Invoke(0, "translation", "edit", "menu.play", "--locale", "en", "--by", "reviewer", "--comment", "Checking");
            Assert.That(JsonNode.DeepEquals(Current(ReadFile(MenuFile)), submitted), Is.True);
            Invoke(0, "translation", "approve", "menu.play", "--locale", "en", "--by", "reviewer", "--comment", "OK");
            Assert.That(Entry(ReadFile(MenuFile))["comment"]!.ToString(), Is.EqualTo("OK"));
            Assert.That(Current(ReadFile(MenuFile))["state"]!.ToString(), Is.EqualTo("approved"));
            Invoke(0, "translation", "reopen", "menu.play", "--locale", "en", "--by", "reviewer", "--comment", "Use a verb");
            Assert.That(Current(ReadFile(MenuFile))["text"]!.ToString(), Is.EqualTo("Play now"));
            Assert.That(Entry(ReadFile(MenuFile))["comment"]!.ToString(), Is.EqualTo("Use a verb"));
            Invoke(0, "translation", "clear", "menu.play", "--locale", "en");
            Assert.That(Entry(ReadFile(MenuFile))["current"], Is.Null);
            Assert.That(Entry(ReadFile(MenuFile))["comment"]!.ToString(), Is.EqualTo("Use a verb"));
            Invoke(0, "message", "move", "menu.play", "game.start");
            Invoke(0, "project", "format");
            var workspace = new ReviewWorkspace(_project);
            Assert.That(workspace.Detail(TestCatalog.Id, "en")["comment"]!.ToString(), Is.EqualTo("Use a verb"));
            Assert.That(workspace.Detail(TestCatalog.Id, "zh-Hans")["comment"]!.ToString(), Is.EqualTo("开始按钮"));
        }

        [TestCase("complete-translation", "translated")]
        [TestCase("complete-and-approve", "approved")]
        public async Task StudioComments_FirstTranslation_CanBeCompletedWithoutPriorSave(string action, string state)
        {
            EnableReview();
            OnlyMenu();
            Invoke(0, "translation", "clear", "menu.play", "--locale", "en");
            using var app = LaunchStudio();
            var edit = (await app.Get(PlayDetail))["edit"]!.ToString();
            var body = new { action, edit, text = "First", comment = "For the menu" };
            var message = (await app.Post("/api/write", body))["message"]!;
            Assert.That(message["state"]!.ToString(), Is.EqualTo(state));
            Assert.That(message["comment"]!.ToString(), Is.EqualTo("For the menu"));
            Assert.That(message["current"]!["text"]!.ToString(), Is.EqualTo("First"));
            var review = new { edit = message["edit"]!.ToString(), action = "save", comment = "Can we shorten this?" };
            var saved = (await app.Post("/api/write", review))["message"]!;
            Assert.That(saved["state"]!.ToString(), Is.EqualTo(state));
            Assert.That(saved["comment"]!.ToString(), Is.EqualTo("Can we shorten this?"));
            Assert.That(JsonNode.DeepEquals(saved["current"], message["current"]), Is.True);
            Run(state == "approved" ? 0 : 1, profile: "release");
        }

        [Test]
        public async Task StudioComments_ConcurrentNote_RejectsBothLocalChangesAndReturnsLatest()
        {
            using var app = LaunchStudio();
            var edit = (await app.Get(PlayDetail))["edit"]!.ToString();
            var other = (await app.Get(PlayDetail))["edit"]!.ToString();
            await app.Post("/api/write", new { edit = other, action = "save", comment = "Outside" });
            var request = new { edit, action = "complete-and-approve", text = "My text", comment = "My note" };
            var conflict = await app.Post("/api/write", request, HttpStatusCode.Conflict);
            Assert.That(conflict["latest"]!["comment"]!.ToString(), Is.EqualTo("Outside"));
            Assert.That(Current(ReadFile(MenuFile))["text"]!.ToString(), Is.EqualTo("Play"));
            Assert.That(Entry(ReadFile(MenuFile))["comment"]!.ToString(), Is.EqualTo("Outside"));
        }

        [Test]
        public async Task Comments_MachineAndWorkbookChanges_KeepNotesPrivateAndIntact()
        {
            PrepareAi();
            const string Note = "LOCAL_ONLY_542";
            Invoke(0, "translation", "edit", "menu.play", "--locale", "en", "--by", "editor", "--comment", Note);
            var provider = new ScriptedProvider(_ => ValidTranslation);
            var result = await new AiPipeline(_project, provider).RunAsync(Drafts());
            Assert.That(result.Success, Is.True);
            Assert.That(provider.Requests.Single().Input, Does.Not.Contain(Note));
            Invoke(0, "translation", "approve", "menu.play", "--locale", "en", "--by", "reviewer");
            var book = EditSheet(WorkbookExchange.Export(_project, "en"), sheet =>
            {
                Assert.That(sheet.ToString(), Does.Not.Contain(Note));
                SetCell(SheetRow(sheet, "menu.play"), 'C', "Suggestion");
            });
            var imported = WorkbookExchange.Import(_project, "en", book, "translator");
            Assert.That(imported.Changed, Is.EqualTo(1));
            Assert.That(Entry(ReadFile(MenuFile))["comment"]!.ToString(), Is.EqualTo(Note));
            Invoke(0, "translation", "accept", "menu.play", "--locale", "en", "--by", "editor");
            Assert.That(Entry(ReadFile(MenuFile))["comment"]!.ToString(), Is.EqualTo(Note));
            Assert.That(File.ReadAllText(Path.Combine(_project, "memory/en.jsonl")), Does.Not.Contain(Note));
        }
    }
}
