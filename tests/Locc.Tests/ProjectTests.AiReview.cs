using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Locc.Tooling;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        private const string Reviewer = "ai:qa@r1";

        [TestCase(true)]
        [TestCase(false)]
        public void AiReview_PassingDraft_BindsProofWithoutLosingAuthorship(bool machine)
        {
            OnlyMenu();
            if (machine)
            {
                SetState("draft");
            }
            SetTier("checked");
            var store = new ProjectStore(_project);
            var prior = Current(ReadFile(MenuFile));
            store.ApplyReview(store.Capture("menu.play", "en"), Reviewer, Array.Empty<ReviewIssue>());
            var current = Current(ReadFile(MenuFile));
            Assert.That(current["state"]!.ToString(), Is.EqualTo("checked"));
            Assert.That(current["by"]!.ToString(), Is.EqualTo(Reviewer));
            Assert.That(current["origin"]!.ToString(), Is.EqualTo(prior["origin"]!.ToString()));
            var row = EnglishStatus(Run(0, "status", "release"))["current"]!;
            Assert.That(row["sealValid"]!.GetValue<bool>(), Is.True);
            Assert.That(row["protected"]!.GetValue<bool>(), Is.EqualTo(!machine));
        }

        [TestCase("draft")]
        [TestCase("checked")]
        [TestCase("approved")]
        public void AiReview_EditedProof_DoesNotReissueIt(string state)
        {
            OnlyMenu();
            SetState(state);
            Change(MenuFile, root => Current(root)["text"] = "Externally edited");
            var store = new ProjectStore(_project);
            var before = Current(ReadFile(MenuFile));
            var failure = Assert.Throws<ProjectError>(() =>
                store.ApplyReview(store.Capture("menu.play", "en"), Reviewer, Array.Empty<ReviewIssue>()));
            Assert.That(failure!.Code, Is.EqualTo("E-SEAL"));
            Assert.That(JsonNode.DeepEquals(before, Current(ReadFile(MenuFile))), Is.True);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void AiReview_ContextChange_PreservesApprovalAndRespectsHumanGate(bool human)
        {
            OnlyMenu();
            SetState("approved");
            SetTier("approved", human);
            Change(JapaneseMenu, root => root["messages"]!["play"]!["desc"] = "New context");
            var store = new ProjectStore(_project);
            store.ApplyReview(store.Capture("menu.play", "en"), Reviewer, Array.Empty<ReviewIssue>());
            var current = Current(ReadFile(MenuFile));
            Assert.That(current["by"]!.ToString(), Is.EqualTo("human:reviewer"));
            Assert.That(current["seal"]!.ToString(), Is.EqualTo(ProofApproved));
            var row = EnglishStatus(Run(human ? 1 : 0, "status", "release"));
            Assert.That(row["current"]!["needsReview"]!.GetValue<bool>(), Is.EqualTo(human));
        }

        [Test]
        public void AiReview_BlockingIssues_DoesNotEraseHumanQuestions()
        {
            OnlyMenu();
            SetState("draft");
            SetTier("checked");
            Change(MenuFile, root => Current(root)["issues"] = JsonNode.Parse("""
                [{"code":"question","severity":"error","message":"Confirm intent","by":"human:editor"}]
                """));
            var store = new ProjectStore(_project);
            var bad = new ReviewIssue("accuracy", "error", "Wrong action", "Start");
            store.ApplyReview(store.Capture("menu.play", "en"), Reviewer, new[] { bad });
            var current = Current(ReadFile(MenuFile));
            Assert.That(current["issues"]!.AsArray(), Has.Count.EqualTo(2));
            Assert.That(current["issues"]![1]!["suggestion"]!.ToString(), Is.EqualTo("Start"));
            Assert.That(current["state"]!.ToString(), Is.EqualTo("draft"));
            store.ApplyReview(store.Capture("menu.play", "en"), Reviewer, Array.Empty<ReviewIssue>());
            current = Current(ReadFile(MenuFile));
            Assert.That(current["issues"]!.AsArray().Single()!["message"]!.ToString(), Is.EqualTo("Confirm intent"));
            Assert.That(current["state"]!.ToString(), Is.EqualTo("draft"));
            Diagnostic(Run(1, profile: "release"), "E-ISSUE");
        }

        [Test]
        public void AiReview_ChangedCandidate_RejectsDelayedResultAndKeepsCurrent()
        {
            OnlyMenu();
            SetState("approved");
            var store = new ProjectStore(_project);
            var current = Current(ReadFile(MenuFile));
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "New", "ai:translate@p1");
            var token = store.Capture("menu.play", "en");
            store.SaveDraft(token, "Edited", "author", "candidate");
            var blocked = Assert.Throws<ProjectError>(() =>
                store.ApplyReview(token, Reviewer, Array.Empty<ReviewIssue>(), "candidate"));
            Assert.That(blocked!.Code, Is.EqualTo("E-CONFLICT"));
            store.ApplyReview(store.Capture("menu.play", "en"), Reviewer, Array.Empty<ReviewIssue>(), "candidate");
            Assert.That(JsonNode.DeepEquals(current, Current(ReadFile(MenuFile))), Is.True);
            var row = EnglishStatus(Run(0, "status", "release"));
            Assert.That(row["candidate"]!["protected"]!.GetValue<bool>(), Is.True);
            Assert.That(row["selected"]!.ToString(), Is.EqualTo("current"));
        }

        [Test]
        public void AiReview_BlockerOnApprovedText_HumanResolutionRestoresEligibility()
        {
            OnlyMenu();
            SetState("approved");
            var store = new ProjectStore(_project);
            var issue = new ReviewIssue("question", "error", "What does this action mean?");
            store.ApplyReview(store.Capture("menu.play", "en"), Reviewer, new[] { issue });
            Diagnostic(Run(1, profile: "release"), "E-ISSUE");
            Diagnostic(Invoke(1, "translation", "resolve", "menu.play", "--locale", "en", "--issue", "0", "--by", "ai:robot"), "E-AUTHOR");
            Invoke(0, "translation", "resolve", "menu.play", "--locale", "en", "--issue", "0", "--by", "reviewer", "--dry-run");
            Diagnostic(Run(1, profile: "release"), "E-ISSUE");
            Invoke(0, "translation", "resolve", "menu.play", "--locale", "en", "--issue", "0", "--by", "reviewer");
            var current = Current(ReadFile(MenuFile));
            Assert.That(current["seal"]!.ToString(), Is.EqualTo(ProofApproved));
            Assert.That(current["issues"]![0]!["resolvedBy"]!.ToString(), Is.EqualTo("human:reviewer"));
            Run(0, profile: "release");
        }

        [Test]
        public void AiReview_EquivalentStaleAiText_OnlyProposesCandidate()
        {
            OnlyMenu();
            SetState("draft");
            var previous = Current(ReadFile(MenuFile));
            var store = new ProjectStore(_project);
            SetSource(store, "menu.play", "開始！");
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "Play", "ai:translate@p2");
            var entry = Entry(ReadFile(MenuFile));
            Assert.That(JsonNode.DeepEquals(previous, entry["current"]), Is.True);
            Assert.That(entry["candidate"]!["state"]!.ToString(), Is.EqualTo("draft"));
            Assert.That(entry["candidate"]!["source"]!.ToString(), Is.EqualTo("開始！"));
        }
    }
}
