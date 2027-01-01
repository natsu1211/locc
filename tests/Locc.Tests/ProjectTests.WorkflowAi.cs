using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Locc.Tooling;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        [Test]
        public async Task Workflow_SingleStageAi_TranslatesOnceAndPreservesTheSourceCheck()
        {
            PrepareAi(reviewEnabled: false);
            var result = await WithProvider(new[] { ValidTranslation }, "ai", "translate", "--locale", "en", "--max-calls", "1");
            Assert.That(result["run"]!["calls"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(result["run"]!["results"]![0]!["status"]!.ToString(), Is.EqualTo("draft"));
            var message = new ReviewWorkspace(_project).Detail(TestCatalog.Id, "en");
            Assert.That(message["state"]!.ToString(), Is.EqualTo("pending"));
            Assert.That(message["current"]!["text"]!.ToString(), Is.EqualTo("Start"));
            Diagnostic(Run(1, profile: "release"), "E-TIER-STATE");
            var report = await WithProvider(new[] { SourceWarnings }, "ai", "check-source");
            var sourceId = report["run"]!["activity"]!["id"]!.ToString();
            Invoke(0, "project", "review", "on");
            var history = AiFiles.SourceChecks(_project);
            Assert.That(history.Single()!["id"]!.ToString(), Is.EqualTo(sourceId));
            Assert.That(history.Single()!["issueCount"]!.GetValue<int>(), Is.EqualTo(2));
            Assert.That(Current(ReadFile(MenuFile))["state"]!.ToString(), Is.EqualTo("draft"));
        }

        [Test]
        public async Task Workflow_SingleStageAi_RefusesReviewBeforeDispatch()
        {
            PrepareAi(reviewEnabled: false);
            Diagnostic(Invoke(1, "ai", "review", "--locale", "en", "--dry-run"), "E-WORKFLOW");
            Diagnostic(Invoke(1, "ai", "translate", "--locale", "en", "--stage", "review", "--dry-run"), "E-WORKFLOW");
            var provider = new ScriptedProvider(_ => ValidReview);
            var service = new AiPipeline(_project, provider);
            Assert.That(async () => await service.RunAsync(new AiOptions("review", "en")),
                Throws.TypeOf<ProjectError>().With.Property("Code").EqualTo("E-WORKFLOW"));
            Assert.That(provider.Requests, Is.Empty);
            using var app = LaunchStudio();
            var refused = await app.Post("/api/ai/plan?provider=custom-api", new { operation = "review", locale = "en", dryRun = true },
                HttpStatusCode.UnprocessableEntity);
            Assert.That(refused["diagnostic"]!["code"]!.ToString(), Is.EqualTo("E-WORKFLOW"));
            await app.Post("/api/ai/plan?provider=custom-api", new { operation = "translate", locale = "en", draftOnly = false, dryRun = true },
                HttpStatusCode.UnprocessableEntity);
            var lint = await app.Post("/api/ai/plan?provider=custom-api", new { operation = "lint-source", dryRun = true });
            Assert.That(lint["results"]![0]!["key"]!.ToString(), Is.EqualTo("menu.play"));
            Assert.That(Directory.Exists(Path.Combine(_project, ".loc")), Is.False);
        }

        [TestCase("codex")]
        [TestCase("claude-code")]
        public async Task Workflow_DisabledReview_TakesPrecedenceOverMissingHeadlessSettings(string provider)
        {
            PrepareAi(reviewEnabled: false);
            Assert.That(File.Exists(ProviderFile), Is.False);
            var review = await RunTool(1, "ai", "review", "--locale", "en", "--provider", provider);
            Diagnostic(review, "E-WORKFLOW");
            var combined = await RunTool(1, "ai", "translate", "--locale", "en", "--stage", "review", "--provider", provider);
            Diagnostic(combined, "E-WORKFLOW");
            Assert.That(Directory.Exists(Path.Combine(_project, ".loc")), Is.False);
        }

        [Test]
        public async Task Workflow_ChangeAfterReviewPreview_StopsTheConfirmedJobBeforeDispatch()
        {
            PrepareAi();
            Invoke(0, "translation", "edit", "menu.play", "--locale", "en", "--by", "author", "--text", "Begin");
            using var app = LaunchStudio();
            var plan = await app.Post("/api/ai/plan?provider=custom-api", new { operation = "review", locale = "en", dryRun = true });
            var message = await app.Get(PlayDetail);
            await app.Post("/api/workflow", new { reviewEnabled = false, expectedVersion = message["inputVersion"]!.ToString() });
            await app.Post("/api/ai/start", new { confirmation = plan["confirmation"]!.ToString() });
            var result = await WaitForJob(app);
            Assert.That(result["diagnostic"]!["code"]!.ToString(), Is.EqualTo("E-INPUT-CHANGED"));
            var activity = (await app.Get("/api/ai/activity"))["activity"]!;
            Assert.That(activity["calls"]!.GetValue<int>(), Is.Zero);
            Assert.That(Current(ReadFile(MenuFile))["state"]!.ToString(), Is.EqualTo("draft"));
        }
    }
}
