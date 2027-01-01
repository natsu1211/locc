using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Locc.Tooling;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        [Test]
        public async Task AiBoundary_RevisionAfterHumanContextChange_CannotClearPendingReview()
        {
            PrepareAi();
            SetTier("checked", true);
            var store = new ProjectStore(_project);
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "First", "ai:writer");
            store.ApplyReview(store.Capture("menu.play", "en"), Reviewer, Array.Empty<ReviewIssue>());
            var oldContext = Current(ReadFile(MenuFile))["ctx"]!.ToString();
            Change(JapaneseMenu, file => file["messages"]!["play"]!["desc"] = "Changed");
            Run(1, profile: "release");
            var step = 0;
            var provider = new ScriptedProvider(_ => step++ switch { 0 => Revise, 1 => ValidTranslation, _ => ValidReview });
            var report = await new AiPipeline(_project, provider).RunAsync(new AiOptions("review", "en") { Only = "context" });
            Assert.That(report.Results.Single().Status, Is.EqualTo("human-context"));
            Assert.That(Current(ReadFile(MenuFile))["ctx"]!.ToString(), Is.EqualTo(oldContext));
            Diagnostic(Run(1, profile: "release"), "W-CTX");
        }

        [Test]
        public async Task AiBoundary_MoveIntoPrivateNamespace_StopsBeforeSendingAnotherBatch()
        {
            PrepareAi();
            var store = new ProjectStore(_project);
            store.Add("other.quit", "HIDDEN line");
            var provider = new ScriptedProvider(request =>
            {
                if (Inputs(request)[0]!["key"]!.ToString() == "menu.play")
                {
                    store.Move("other.quit", "secret.quit");
                }
                return ValidTranslation;
            });
            var run = new AiOptions("translate", "en") { DraftOnly = true, BatchSize = 1 };
            var result = await new AiPipeline(_project, provider).RunAsync(run);
            Assert.That(string.Join("", provider.Requests.Select(r => r.Input)), Does.Not.Contain("HIDDEN"));
            Assert.That(result.Diagnostics.Select(d => d.Code), Does.Contain("E-CONFLICT"));
            Assert.That(Directory.Exists(Path.Combine(_project, ".loc/cache")), Is.False);
        }

        [Test]
        public async Task AiBoundary_ConfidentialAfterWrite_DoesNotPopulateCache()
        {
            PrepareAi();
            var provider = new ScriptedProvider(_ => ValidTranslation);
            await new AiPipeline(_project, provider).RunAsync(Drafts(), _ =>
            {
                Change("loc.json", file => file["ai"]!["confidentialNamespaces"] = new System.Text.Json.Nodes.JsonArray("menu"));
            });
            Assert.That(Directory.Exists(Path.Combine(_project, ".loc/cache")), Is.False);
        }

        [Test]
        public async Task AiBoundary_ParallelBatches_DoNotConflictWithTheirOwnWrites()
        {
            PrepareAi();
            var store = new ProjectStore(_project);
            for (var i = 0; i < 31; i++)
            {
                store.Add("menu.next" + i, "Next");
            }
            var provider = new ScriptedProvider(async (_, cancel) =>
            {
                await Task.Delay(20, cancel);
                return new AiResponse(ValidTranslation, 1, 1);
            });
            var run = new AiOptions("translate", "en") { DraftOnly = true, BatchSize = 1, Parallelism = 16 };
            var result = await new AiPipeline(_project, provider).RunAsync(run);
            Assert.That(result.Diagnostics.Select(d => d.Code), Is.Empty);
            Assert.That(result.Results.Count(item => item.Status == "draft"), Is.EqualTo(32));
        }

        [Test]
        public async Task AiBoundary_InvalidUsage_CannotCreditAdditionalCalls()
        {
            PrepareAi();
            var store = new ProjectStore(_project);
            store.Add("other.quit", "Other");
            var provider = new ScriptedProvider((_, _) => Task.FromResult(new AiResponse(ValidTranslation, 1, -9999)));
            var report = await new AiPipeline(_project, provider).RunAsync(new AiOptions("translate", "en")
            {
                DraftOnly = true,
                BatchSize = 1,
                OutputBudget = 1
            });
            Assert.That(provider.Requests.Select(r => r.MaxOutputTokens), Is.EqualTo(new[] { 1 }));
            Assert.That(report.OutputTokens, Is.Zero);
            Assert.That(report.Success, Is.False);
        }
    }
}
