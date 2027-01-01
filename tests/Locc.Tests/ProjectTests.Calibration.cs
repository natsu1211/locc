using System;
using System.Linq;
using System.Text.Json.Nodes;
using Locc.Tooling;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        private JsonObject Calibration(string model, string prompt)
        {
            var groups = new ReviewWorkspace(_project).Calibration();
            return groups.Single(group => group!["model"]!.ToString() == model && group["prompt"]!.ToString() == prompt)!.AsObject();
        }

        [Test]
        public void Calibration_Decisions_GroupByLanguageTierModelAndPrompt()
        {
            PrepareAi();
            var store = new ProjectStore(_project);
            foreach (var key in new[] { "menu.play", "menu.quit", "menu.back", "menu.next", "menu.info" })
            {
                if (key != "menu.play")
                {
                    store.Add(key, key);
                }
                if (key == "menu.back")
                {
                    store.SaveDraft(store.Capture(key, "en"), "My own", "editor");
                }
                var version = key == "menu.info" ? "p2" : "p1";
                store.ApplyMachineDraft(store.Capture(key, "en"), "Proposal", "ai:writer@" + version);
            }
            store.Approve(store.Capture("menu.play", "en"), "reviewer");
            store.SaveDraft(store.Capture("menu.quit", "en"), "Quit", "editor", reason: "Tone", severity: "warning");
            store.Approve(store.Capture("menu.quit", "en"), "reviewer");
            store.Reject(store.Capture("menu.back", "en"), by: "editor", severity: "error");
            var row = Calibration("writer", "p1");
            Assert.That(row["locale"]!.ToString(), Is.EqualTo("en"));
            Assert.That(row["tier"]!.ToString(), Is.EqualTo("ui"));
            Assert.That(row["approved"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(row["corrected"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(row["rejected"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(row["unreviewed"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(row["severity"]!["error"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(row["severity"]!["warning"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(Calibration("writer", "p2")["unreviewed"]!.GetValue<int>(), Is.EqualTo(1));
        }

        [Test]
        public void Calibration_AcceptedProposal_DoesNotCountAsApprovedUntilHumanApproval()
        {
            OnlyMenu();
            var store = new ProjectStore(_project);
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "Go", "ai:writer@p2");
            store.Accept(store.Capture("menu.play", "en"), "editor");
            var pending = Calibration("writer", "p2");
            Assert.That(pending["approved"]!.GetValue<int>(), Is.Zero);
            Assert.That(pending["accepted"]!.GetValue<int>(), Is.EqualTo(1));
            store.Approve(store.Capture("menu.play", "en"), "reviewer");
            var approved = Calibration("writer", "p2");
            Assert.That(approved["approved"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(approved["accepted"]!.GetValue<int>(), Is.Zero);
        }

        [Test]
        public void Calibration_HumanCorrectionAfterAcceptance_MaintainsAttribution()
        {
            OnlyMenu();
            var store = new ProjectStore(_project);
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "Go", "ai:writer@p2");
            store.Accept(store.Capture("menu.play", "en"), "editor");
            store.SaveDraft(store.Capture("menu.play", "en"), "Start", "editor", severity: "info");
            var corrected = Calibration("writer", "p2");
            Assert.That(corrected["corrected"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(corrected["accepted"]!.GetValue<int>(), Is.Zero);
            Assert.That(corrected["severity"]!["info"]!.GetValue<int>(), Is.EqualTo(1));
        }

        [Test]
        public void Calibration_EquivalentSourceChange_DoesNotInventAnotherApproval()
        {
            PrepareAi();
            var store = new ProjectStore(_project);
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "Start", "ai:writer@p2");
            store.Approve(store.Capture("menu.play", "en"), "editor");
            SetSource(store, "menu.play", "開始！");
            store.Keep("menu.play", "Punctuation", "developer");
            var group = Calibration("writer", "p2");
            Assert.That(group["approved"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(group["unreviewed"]!.GetValue<int>(), Is.Zero);
        }

        [Test]
        public void Calibration_RejectedLaterCandidate_StillAttributesOriginalAcceptance()
        {
            OnlyMenu();
            var store = new ProjectStore(_project);
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "Start", "ai:first@p1");
            store.Accept(store.Capture("menu.play", "en"), "reviewer");
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "Launch", "ai:second@p1");
            store.Reject(store.Capture("menu.play", "en"), by: "reviewer");
            store.Approve(store.Capture("menu.play", "en"), "approver");
            var first = Calibration("first", "p1");
            Assert.That(first["approved"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(first["accepted"]!.GetValue<int>(), Is.Zero);
            Assert.That(Calibration("second", "p1")["rejected"]!.GetValue<int>(), Is.EqualTo(1));
        }

        [Test]
        public void Calibration_ManualOrForgedOrigin_DoesNotInflateModelCounts()
        {
            OnlyMenu();
            Change(MenuFile, root => Current(root)["origin"] = "ai:unverified@p1");
            var groups = new ReviewWorkspace(_project).Calibration();
            Assert.That(groups, Is.Empty);
            Assert.That(Current(ReadFile(MenuFile))["seal"], Is.Null);
        }
    }
}
