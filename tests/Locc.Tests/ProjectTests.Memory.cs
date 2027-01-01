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
        [Test]
        public void Memory_EditVerifiedMachineText_RecordsOneCorrectionEvenAfterReplay()
        {
            OnlyMenu();
            SetState("draft");
            var path = Path.Combine(_project, "memory/en.jsonl");
            var store = new ProjectStore(_project);
            var token = store.Capture("menu.play", "en");
            var original = File.ReadAllBytes(Path.Combine(_project, MenuFile));
            var preview = store.SaveDraft(token, "Start", "editor", dryRun: true, reason: "Use the verb");
            Assert.That(preview.Files, Does.Contain("memory/en.jsonl"));
            Assert.That(File.Exists(path), Is.False);

            store.SaveDraft(token, "Start", "editor", reason: "Use the verb");
            File.WriteAllBytes(Path.Combine(_project, MenuFile), original);
            store.SaveDraft(token, "Start", "editor", reason: "Use the verb");
            var item = JsonNode.Parse(File.ReadLines(path).Single())!;
            Assert.That(item["eventId"]!.ToString(), Has.Length.EqualTo(64));
            Assert.That(item["id"]!.ToString(), Is.EqualTo(TestCatalog.Id));
            Assert.That(item["kind"]!.ToString(), Is.EqualTo("corrected"));
            Assert.That(item["source"]!.ToString(), Is.EqualTo("開始"));
            Assert.That(item["aiText"]!.ToString(), Is.EqualTo("Play"));
            Assert.That(item["text"]!.ToString(), Is.EqualTo("Start"));
            Assert.That(item["reason"]!.ToString(), Is.EqualTo("Use the verb"));
            Assert.That(item["origin"]!.ToString(), Is.EqualTo("ai:translator@p3"));
            Assert.That(item["by"]!.ToString(), Is.EqualTo("human:editor"));
        }

        [Test]
        public void Memory_ManualOrUnverifiedText_IsNotAttributedToAModel()
        {
            OnlyMenu();
            var store = new ProjectStore(_project);
            store.SaveDraft(store.Capture("menu.play", "en"), "Human", "editor");
            SetState("draft");
            Change(MenuFile, file => Current(file)["text"] = "External change");
            store.SaveDraft(store.Capture("menu.play", "en"), "Final", "editor");
            Assert.That(Directory.Exists(Path.Combine(_project, "memory")), Is.False);
        }

        [TestCase("accept", "accepted")]
        [TestCase("reject", "rejected")]
        public void Memory_CandidateDecision_RecordsTheSelectedProposal(string action, string outcome)
        {
            OnlyMenu();
            var store = new ProjectStore(_project);
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "Go", "ai:translator@p2");
            Invoke(0, "translation", action, "menu.play", "--locale", "en", "--by", "tester");
            var path = Path.Combine(_project, "memory/en.jsonl");
            var item = JsonNode.Parse(File.ReadLines(path).Single())!;
            Assert.That(item["kind"]!.ToString(), Is.EqualTo(outcome));
            Assert.That(item["slot"]!.ToString(), Is.EqualTo("candidate"));
            Assert.That(item["aiText"]!.ToString(), Is.EqualTo("Go"));
            Assert.That(item["by"]!.ToString(), Is.EqualTo("human:tester"));
        }

        [Test]
        public void Memory_ApprovalAndUnrelatedEdit_PreserveEachOther()
        {
            OnlyMenu();
            SetState("draft");
            var store = new ProjectStore(_project);
            store.Approve(store.Capture("menu.play", "en"), "editor");
            Invoke(0, "translation", "edit", "menu.play", "--by", "editor", "--text", "Begin", "--locale", "en", "--reason", "Tone");
            var path = Path.Combine(_project, "memory/en.jsonl");
            var rows = File.ReadLines(path).Select(line => JsonNode.Parse(line)!).ToArray();
            Assert.That(rows.Select(row => row["kind"]!.ToString()), Is.EqualTo(new[] { "approved", "corrected" }));
            Assert.That(rows[1]["reason"]!.ToString(), Is.EqualTo("Tone"));
            Assert.That(rows[1]["rev"]!.ToString(), Is.EqualTo(rows[0]["rev"]!.ToString()));
        }
    }
}
