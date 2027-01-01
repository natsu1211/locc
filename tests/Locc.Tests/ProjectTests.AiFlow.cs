using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Locc.Tooling;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        private const string Revise = """
            {"items":[{"n":1,"verdict":"revise","issues":[
              {"code":"accuracy","severity":"error","message":"Use a verb","suggestion":"Start"}
            ]}]}
            """;

        [TestCase(false)]
        [TestCase(true)]
        public async Task AiFlow_RevisionAndRecheck_StopAfterOneSemanticRepair(bool stillWrong)
        {
            PrepareAi();
            SetTier("checked");
            var round = 0;
            var provider = new ScriptedProvider(request =>
            {
                switch (round++)
                {
                    case 0:
                        return """{"items":[{"n":1,"text":"Beginning"}]}""";
                    case 1:
                        Assert.That(request.Input, Does.Contain("Beginning"));
                        return Revise;
                    case 2:
                        Assert.That(request.Input, Does.Contain("Use a verb").And.Contain("Beginning"));
                        return ValidTranslation;
                    default:
                        Assert.That(request.Input, Does.Contain("Start"));
                        return stillWrong ? Revise : ValidReview;
                }
            });
            var result = await new AiPipeline(_project, provider).RunAsync(new AiOptions("translate", "en"));
            Assert.That(result.Success, Is.True);
            Assert.That(provider.Requests.Select(r => r.Role), Is.EqualTo(new[] { "translator", "reviewer", "translator", "reviewer" }));
            var current = Current(ReadFile(MenuFile));
            Assert.That(current["text"]!.ToString(), Is.EqualTo("Start"));
            Assert.That(current["state"]!.ToString(), Is.EqualTo(stillWrong ? "draft" : "checked"));
            Assert.That(result.Results.Single().Status, Is.EqualTo(stillWrong ? "issues" : "checked"));
            Run(stillWrong ? 1 : 0, profile: "release");
        }

        [Test]
        public async Task AiFlow_ApprovedHumanSource_ReviewWritesOnlyProposalAndFindings()
        {
            PrepareAi();
            var store = new ProjectStore(_project);
            store.SaveDraft(store.Capture("menu.play", "en"), "Keep me", "translator");
            store.Approve(store.Capture("menu.play", "en"), "editor");
            var before = Current(ReadFile(MenuFile));
            var round = 0;
            var provider = new ScriptedProvider(_ => round++ switch { 0 => Revise, 1 => ValidTranslation, _ => ValidReview });
            var result = await new AiPipeline(_project, provider).RunAsync(new AiOptions("review", "en"));
            var entry = Entry(ReadFile(MenuFile));
            var after = entry["current"]!;
            Assert.That(after["text"]!.ToString(), Is.EqualTo("Keep me"));
            Assert.That(after["seal"]!.ToString(), Is.EqualTo(before["seal"]!.ToString()));
            Assert.That(after["issues"]!.AsArray(), Has.Count.EqualTo(1));
            Assert.That(entry["candidate"]!["state"]!.ToString(), Is.EqualTo("checked"));
            Assert.That(result.Results.Single().Slot, Is.EqualTo("candidate"));
            Diagnostic(Run(1, profile: "release"), "E-ISSUE");
        }

        [Test]
        public async Task AiFlow_HumanIntervenesAfterDraft_DoesNotReviewOrOverwriteTheNewText()
        {
            PrepareAi();
            var store = new ProjectStore(_project);
            var provider = new ScriptedProvider(request => request.Role == "translator" ? ValidTranslation : ValidReview);
            var changed = false;
            var result = await new AiPipeline(_project, provider).RunAsync(new AiOptions("translate", "en"), progress =>
            {
                if (!changed && progress.Results.Any(row => row.Status == "draft"))
                {
                    changed = true;
                    store.SaveDraft(store.Capture("menu.play", "en"), "Human replacement", "person");
                }
            });
            Assert.That(result.Diagnostics.Select(d => d.Code), Does.Contain("E-CONFLICT"));
            Assert.That(Current(ReadFile(MenuFile))["state"]!.ToString(), Is.EqualTo("draft"));
            Assert.That(Current(ReadFile(MenuFile))["text"]!.ToString(), Is.EqualTo("Human replacement"));
            Assert.That(string.Join("", provider.Requests.Select(request => request.Input)), Does.Not.Contain("Human replacement"));
        }

        [Test]
        public async Task AiFlow_ChangedContextReview_RequiresHumanAckInSensitiveTier()
        {
            PrepareAi();
            var store = new ProjectStore(_project);
            store.SaveDraft(store.Capture("menu.play", "en"), "Start", "translator");
            store.Approve(store.Capture("menu.play", "en"), "editor");
            SetTier("approved", true);
            var provider = new ScriptedProvider(_ => ValidReview);
            var options = new AiOptions("review", "en") { Only = "context" };
            var service = new AiPipeline(_project, provider);
            Assert.That((await service.RunAsync(options)).Calls, Is.Zero);
            Change(JapaneseMenu, file => file["messages"]!["play"]!["desc"] = "New use");
            var report = await service.RunAsync(options);
            Assert.That(report.Results.Single().Status, Is.EqualTo("human-context"));
            Assert.That(EnglishStatus(Run(1, "status", "release"))["current"]!["needsReview"]!.GetValue<bool>(), Is.True);
        }

        [Test]
        public async Task AiFlow_Lint_ReportsQuestionWithoutAuthoringChanges()
        {
            PrepareAi();
            var before = Hash(Path.Combine(_project, JapaneseMenu));
            var provider = new ScriptedProvider(request =>
            {
                Assert.That(request.Model, Is.EqualTo("reading"));
                Assert.That(request.Input, Does.Not.Contain("translation"));
                return """{"items":[{"n":1,"issues":[{"code":"question","severity":"warning","message":"Play or start?"}]}]}""";
            });
            var result = await new AiPipeline(_project, provider).RunAsync(new AiOptions("lint-source"));
            Assert.That(result.Results.Single().Issues.Single().Message, Is.EqualTo("Play or start?"));
            Assert.That(result.Success, Is.True);
            Assert.That(Hash(Path.Combine(_project, JapaneseMenu)), Is.EqualTo(before));
            Assert.That(Entry(ReadFile(MenuFile))["current"], Is.Null);
        }

        [TestCase("Start", true)]
        [TestCase("Play", false)]
        public async Task AiFlow_Evaluate_BlindComparisonDoesNotWriteTranslations(string expected, bool match)
        {
            PrepareAi();
            WriteJson("eval/en.json", new JsonObject
            {
                ["schemaVersion"] = 1,
                ["cases"] = new JsonArray(new JsonObject { ["id"] = TestCatalog.Id, ["expected"] = expected })
            });
            var provider = new ScriptedProvider(request =>
            {
                Assert.That(request.Input, Does.Not.Contain("expected").And.Not.Contain(expected));
                return ValidTranslation;
            });
            var result = await new AiPipeline(_project, provider).RunAsync(new AiOptions("eval", "en"));
            Assert.That(result.Success, Is.EqualTo(match));
            Assert.That(result.Calls, Is.EqualTo(1));
            Assert.That(result.Results.Single().Status, Is.EqualTo(match ? "matched" : "different"));
            Assert.That(Entry(ReadFile(MenuFile))["current"], Is.Null);
        }

        [Test]
        public async Task AiFlow_BudgetIncludesReviewer_PreservesDraftForResumption()
        {
            PrepareAi();
            var provider = new ScriptedProvider(_ => ValidTranslation);
            var result = await new AiPipeline(_project, provider).RunAsync(new AiOptions("translate", "en") { MaxCalls = 1 });
            Assert.That(result.Calls, Is.EqualTo(1));
            Assert.That(result.Diagnostics.Select(d => d.Code), Does.Contain("E-AI-BUDGET"));
            Assert.That(Current(ReadFile(MenuFile))["state"]!.ToString(), Is.EqualTo("draft"));
        }
    }
}
