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
        public async Task Suggestions_Retranslation_PreservesMachineDraftAndProtectsHumanCandidate()
        {
            PrepareAi();
            var store = new ProjectStore(_project);
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "First", "ai:writer");
            using var app = LaunchStudio();
            var plan = new { operation = "translate", locale = "en", dryRun = true, ids = new[] { TestCatalog.Id } };
            var result = await app.Post("/api/ai/plan?provider=custom-api", plan);
            Assert.That(result["results"]![0]!["slot"]!.ToString(), Is.EqualTo("candidate"));
            store.SaveDraft(store.Capture("menu.play", "en"), "Imported", "translator", "candidate");
            result = await app.Post("/api/ai/plan?provider=custom-api", plan);
            Assert.That(result["results"]![0]!["status"]!.ToString(), Is.EqualTo("protected"));
            Assert.That(result["confirmation"], Is.Null);
        }

        [Test]
        public async Task Suggestions_InitialDraftAndFurtherJobs_KeepReplacementsSeparate()
        {
            PrepareAi();
            var options = Drafts() with { PreserveCurrent = true, Only = "all", UseCache = false };
            var provider = new ScriptedProvider(_ => ValidTranslation);
            var result = await new AiPipeline(_project, provider).RunAsync(options);
            Assert.That(result.Results.Single().Slot, Is.EqualTo("current"));
            var before = Current(ReadFile(MenuFile));
            Assert.That(before["text"]!.ToString(), Is.EqualTo("Start"));
            Assert.That(before["state"]!.ToString(), Is.EqualTo("draft"));
            var replacement = new ScriptedProvider(_ => """{"items":[{"n":1,"text":"Begin"}]}""");
            result = await new AiPipeline(_project, replacement).RunAsync(options);
            Assert.That(result.Results.Single().Slot, Is.EqualTo("candidate"));
            Assert.That(JsonNode.DeepEquals(Current(ReadFile(MenuFile)), before), Is.True);
            Assert.That(Entry(ReadFile(MenuFile))["candidate"]!["text"]!.ToString(), Is.EqualTo("Begin"));

            var sequence = new[] { Revise, """{"items":[{"n":1,"text":"Play now"}]}""", ValidReview };
            var step = 0;
            var review = new ScriptedProvider(_ => sequence[step++]);
            result = await new AiPipeline(_project, review).RunAsync(new AiOptions("review", "en") { PreserveCurrent = true });
            Assert.That(result.Success, Is.True);
            var entry = Entry(ReadFile(MenuFile));
            Assert.That(entry["current"]!["text"]!.ToString(), Is.EqualTo("Start"));
            Assert.That(entry["current"]!["issues"]![0]!["message"]!.ToString(), Is.EqualTo("Use a verb"));
            Assert.That(entry["candidate"]!["text"]!.ToString(), Is.EqualTo("Play now"));
            Assert.That(entry["candidate"]!["state"]!.ToString(), Is.EqualTo("checked"));
        }

        [Test]
        public void Suggestions_ListMarker_OnlyIdentifiesAnIntactMachineProposal()
        {
            OnlyMenu();
            var store = new ProjectStore(_project);
            bool HasSuggestion()
            {
                var page = new ReviewWorkspace(_project).Page("en");
                return page["rows"]![0]!["hasAiSuggestion"]?.GetValue<bool>() == true;
            }

            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "Start", "ai:writer");
            Assert.That(HasSuggestion(), Is.True);
            Change(MenuFile, file => Entry(file)["candidate"]!["text"] = "Changed");
            Assert.That(HasSuggestion(), Is.False);
            store.SaveDraft(store.Capture("menu.play", "en"), "Imported", "author", "candidate");
            Assert.That(HasSuggestion(), Is.False);
        }

        [Test]
        public async Task Suggestions_MachineReview_ReportsOnlyAnonymousProvenance()
        {
            OnlyMenu();
            var store = new ProjectStore(_project);
            Change(MenuFile, root => Current(root)["issues"] = JsonNode.Parse("""
                [{"code":"layout","severity":"info","message":"Human note","by":"human:private"}]
                """));
            store.ApplyReview(store.Capture("menu.play", "en"), "ai:private-checker",
                new[] { new ReviewIssue("style", "warning", "Unclear", "Use a verb") });
            using var app = LaunchStudio();
            var detail = await app.Get(PlayDetail);
            var current = detail["current"]!;
            Assert.That(current["aiReviewed"]?.GetValue<bool>(), Is.True);
            Assert.That(current["issues"]![0]!["ai"]?.GetValue<bool>(), Is.Not.True);
            Assert.That(current["issues"]![1]!["ai"]?.GetValue<bool>(), Is.True);
            Assert.That(current["issues"]![1]!["suggestion"]!.ToString(), Is.EqualTo("Use a verb"));
            Assert.That(detail.ToJsonString(), Does.Not.Contain("private"));
            var approve = new { action = "approve", edit = detail["edit"]!.ToString() };
            var approved = (await app.Post("/api/write", approve))["message"]!;
            Assert.That(approved["current"]!["aiReviewed"]?.GetValue<bool>(), Is.Not.True);
        }

        [TestCase("save", "pending", "Start", "accepted")]
        [TestCase("complete-translation", "translated", "Start now", "corrected")]
        [TestCase("complete-and-approve", "approved", "Start", "approved")]
        [TestCase("complete-and-approve", "approved", "Begin", "corrected")]
        public async Task Suggestions_Adoption_RecordsTheDecisionAndCommentTogether(string action, string state,
            string text, string decision)
        {
            EnableReview();
            OnlyMenu();
            var store = new ProjectStore(_project);
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "Start", "ai:writer@t1");
            using var app = LaunchStudio();
            var edit = (await app.Get(PlayDetail))["edit"]!.ToString();
            var request = new { edit, action, useCandidate = true, text, comment = "For the title" };
            var message = (await app.Post("/api/write", request))["message"]!;
            Assert.That(message["state"]!.ToString(), Is.EqualTo(state));
            Assert.That(message["candidate"], Is.Null);
            Assert.That(message["comment"]!.ToString(), Is.EqualTo("For the title"));
            var entry = Entry(ReadFile(MenuFile));
            Assert.That(entry["candidate"], Is.Null);
            Assert.That(entry["current"]!["text"]!.ToString(), Is.EqualTo(text));
            Assert.That(entry["current"]!["origin"]!.ToString(), Is.EqualTo("human:local"));
            var log = File.ReadLines(Path.Combine(_project, "memory/en.jsonl")).Single();
            var item = JsonNode.Parse(log)!;
            Assert.That(item["kind"]!.ToString(), Is.EqualTo(decision));
            Assert.That(item["slot"]!.ToString(), Is.EqualTo("candidate"));
            Assert.That(item["aiText"]!.ToString(), Is.EqualTo("Start"));
            Assert.That(item["text"]!.ToString(), Is.EqualTo(text));
            Assert.That(log, Does.Not.Contain("For the title"));
            await app.Post("/api/write", new { edit = message["edit"]!.ToString(), action = "save", comment = "Done" });
            Run(state == "approved" ? 0 : 1, profile: "release");
        }

        [Test]
        public async Task Suggestions_ConcurrentReplacement_PreventsStaleAdoption()
        {
            var store = new ProjectStore(_project);
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "First", "ai:writer");
            using var app = LaunchStudio();
            var edit = (await app.Get(PlayDetail))["edit"]!.ToString();
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "Second", "ai:writer");
            var request = new { edit, action = "complete-and-approve", useCandidate = true, text = "Mine", comment = "Note" };
            var result = await app.Post("/api/write", request, HttpStatusCode.Conflict);
            Assert.That(result["latest"]!["candidate"]!["text"]!.ToString(), Is.EqualTo("Second"));
            var entry = Entry(ReadFile(MenuFile));
            Assert.That(entry["current"]!["text"]!.ToString(), Is.EqualTo("Play"));
            Assert.That(entry["comment"], Is.Null);
        }

        [Test]
        public void Suggestions_InvalidTextBlockerAndDryRun_DoNotConsumeTheCandidate()
        {
            OnlyMenu();
            var store = new ProjectStore(_project);
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "Start", "ai:writer");
            store.ApplyReview(store.Capture("menu.play", "en"), Reviewer,
                new[] { new ReviewIssue("tone", "error", "Check this") });
            var before = Hash(Path.Combine(_project, MenuFile));
            Diagnostic(Invoke(1, "translation", "complete", "menu.play", "--by", "editor", "--locale", "en",
                "--use-candidate", "--approve", "--comment", "Do not save"), "E-ISSUE");
            Diagnostic(Invoke(1, "translation", "edit", "menu.play", "--by", "editor", "--locale", "en", "--use-candidate",
                "--text", "Bad {"), "E-SYNTAX");
            Invoke(0, "translation", "edit", "menu.play", "--by", "editor", "--locale", "en", "--use-candidate", "--dry-run");
            Assert.That(Hash(Path.Combine(_project, MenuFile)), Is.EqualTo(before));
            Assert.That(File.Exists(Path.Combine(_project, "memory/en.jsonl")), Is.False);
            Invoke(0, "translation", "edit", "menu.play", "--by", "editor", "--locale", "en", "--use-candidate", "--comment", "Check");
            var current = Current(ReadFile(MenuFile));
            Assert.That(current["text"]!.ToString(), Is.EqualTo("Start"));
            Assert.That(current["issues"]![0]!["code"]!.ToString(), Is.EqualTo("tone"));
            Assert.That(Entry(ReadFile(MenuFile))["comment"]!.ToString(), Is.EqualTo("Check"));
        }

        [Test]
        public void Suggestions_BrokenOrStaleProposal_CannotReplaceCurrentText()
        {
            var store = new ProjectStore(_project);
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "Start", "ai:writer");
            SetSource(store, "menu.play", "開始する");
            Diagnostic(Invoke(1, "translation", "edit", "menu.play", "--by", "editor", "--locale", "en", "--use-candidate"), "E-STALE");
            SetSource(store, "menu.play", "開始");
            Change(MenuFile, file => Entry(file)["candidate"]!["text"] = "Broken");
            Diagnostic(Invoke(1, "translation", "edit", "menu.play", "--by", "editor", "--locale", "en", "--use-candidate"), "E-SEAL");
            Assert.That(Current(ReadFile(MenuFile))["text"]!.ToString(), Is.EqualTo("Play"));
        }
    }
}
