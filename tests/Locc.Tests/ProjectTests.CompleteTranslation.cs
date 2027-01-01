using System.IO;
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
        public void CompleteTranslation_HumanSubmission_DoesNotSatisfyCheckedRelease()
        {
            EnableReview();
            OnlyMenu();
            SetTier("checked");
            var file = Path.Combine(_project, MenuFile);
            var before = Hash(file);
            Invoke(0, "translation", "complete", "menu.play", "--locale", "en", "--by", "editor", "--dry-run");
            Assert.That(Hash(file), Is.EqualTo(before));
            Invoke(0, "translation", "complete", "menu.play", "--locale", "en", "--by", "editor");
            var submitted = new ReviewWorkspace(_project).Detail(TestCatalog.Id, "en");
            Assert.That(submitted["state"]!.ToString(), Is.EqualTo("translated"));
            Assert.That(submitted["current"]!["state"]!.ToString(), Is.EqualTo("draft"));
            Assert.That(submitted["status"]!["current"]!["sealValid"]!.GetValue<bool>(), Is.True);
            Assert.That(submitted["status"]!["current"]!["protected"]!.GetValue<bool>(), Is.True);
            Diagnostic(Run(1, profile: "release"), "E-TIER-STATE");
            Invoke(0, "translation", "reopen", "menu.play", "--locale", "en", "--by", "editor");
            Assert.That(new ReviewWorkspace(_project).Detail(TestCatalog.Id, "en")["state"]!.ToString(), Is.EqualTo("pending"));
            Assert.That(Current(ReadFile(MenuFile))["text"]!.ToString(), Is.EqualTo("Play"));
            Invoke(0, "translation", "complete", "menu.play", "--locale", "en", "--by", "editor", "--text", "Start");
            Invoke(0, "translation", "approve", "menu.play", "--locale", "en", "--by", "reviewer");
            Assert.That(Current(ReadFile(MenuFile))["text"]!.ToString(), Is.EqualTo("Start"));
            Run(0, profile: "release");
        }

        [Test]
        public void CompleteTranslation_ChangedTextOrSource_ReturnsToPending()
        {
            EnableReview();
            Invoke(0, "translation", "complete", "menu.play", "--locale", "en", "--by", "translator");
            Change(MenuFile, root => Current(root)["text"] = "Changed on disk");
            var external = new ReviewWorkspace(_project).Detail(TestCatalog.Id, "en");
            Assert.That(external["state"]!.ToString(), Is.EqualTo("pending"));
            Assert.That(external["status"]!["current"]!["sealValid"]!.GetValue<bool>(), Is.False);
            Invoke(0, "translation", "complete", "menu.play", "--locale", "en", "--by", "translator");
            Invoke(0, "message", "set", "menu.play", "--text", "遊ぶ");
            Assert.That(new ReviewWorkspace(_project).Detail(TestCatalog.Id, "en")["state"]!.ToString(), Is.EqualTo("pending"));
            Diagnostic(Invoke(1, "translation", "complete", "menu.play", "--locale", "en", "--by", "editor", "--approve"), "E-STALE");
        }

        [Test]
        public void CompleteTranslation_DirectApproval_RejectsBlockedInvalidAndMachineInputAtomically()
        {
            OnlyMenu();
            var file = Path.Combine(_project, MenuFile);
            var before = Hash(file);
            Diagnostic(Invoke(1, "translation", "complete", "menu.play", "--locale", "en", "--by", "editor",
                "--approve", "--text", "Bad {"), "E-SYNTAX");
            Diagnostic(Invoke(1, "translation", "complete", "menu.play", "--locale", "en", "--by", "ai:writer",
                "--approve"), "E-AUTHOR");
            Assert.That(Hash(file), Is.EqualTo(before));
            Change(MenuFile, root => Current(root)["issues"] = JsonNode.Parse("""
                [{"severity":"error","message":"Review this phrase","code":"accuracy"}]
                """));
            before = Hash(file);
            Diagnostic(Invoke(1, "translation", "complete", "menu.play", "--locale", "en", "--by", "editor",
                "--approve", "--text", "Changed"), "E-ISSUE");
            Assert.That(Hash(file), Is.EqualTo(before));
            Invoke(0, "translation", "resolve", "menu.play", "--locale", "en", "--by", "editor", "--issue", "0");
            Invoke(0, "translation", "complete", "menu.play", "--locale", "en", "--by", "editor",
                "--approve", "--text", "Changed");
            var current = Current(ReadFile(MenuFile));
            Assert.That(current["state"]!.ToString(), Is.EqualTo("approved"));
            Assert.That(current["text"]!.ToString(), Is.EqualTo("Changed"));
            Assert.That(current["issues"]![0]!["resolved"]!.GetValue<bool>(), Is.True);
            Run(0, profile: "release");
        }

        [Test]
        public void CompleteTranslation_OriginalMachineText_BecomesHumanProtected()
        {
            EnableReview();
            SetState("draft");
            Invoke(0, "translation", "complete", "menu.play", "--locale", "en", "--by", "editor");
            var store = new ProjectStore(_project);
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "Other", "ai:writer");
            var detail = new ReviewWorkspace(_project).Detail(TestCatalog.Id, "en");
            Assert.That(detail["state"]!.ToString(), Is.EqualTo("translated"));
            Assert.That(detail["current"]!["text"]!.ToString(), Is.EqualTo("Play"));
            Assert.That(detail["candidate"]!["text"]!.ToString(), Is.EqualTo("Other"));
        }

        [TestCase("complete-translation", "translated")]
        [TestCase("complete-and-approve", "approved")]
        public async Task Studio_CompleteTranslation_UsesTheCapturedEntryAndNewText(string action, string state)
        {
            EnableReview();
            using var app = LaunchStudio();
            var first = await app.Get(PlayDetail);
            Invoke(0, "translation", "edit", "menu.play", "--slot", "candidate", "--locale", "en", "--text", "Proposal", "--by", "other");
            var stale = new { edit = first["edit"]!.ToString(), action, text = "New text" };
            var conflict = await app.Post("/api/write", stale, HttpStatusCode.Conflict);
            var latest = conflict["latest"]!;
            Assert.That(latest["current"]!["text"]!.ToString(), Is.EqualTo("Play"));
            Assert.That(latest["candidate"]!["text"]!.ToString(), Is.EqualTo("Proposal"));
            var request = new { edit = latest["edit"]!.ToString(), action, text = "New text" };
            var result = (await app.Post("/api/write", request))["message"]!;
            Assert.That(result["state"]!.ToString(), Is.EqualTo(state));
            Assert.That(result["current"]!["text"]!.ToString(), Is.EqualTo("New text"));
            Assert.That(result["current"]!["by"], Is.Null);
            Assert.That(result["candidate"]!["text"]!.ToString(), Is.EqualTo("Proposal"));
            var page = await app.Get("/api/page?locale=en&status=" + state + "&focus=" + TestCatalog.Id);
            Assert.That(page["rows"]![0]!["id"]!.ToString(), Is.EqualTo(TestCatalog.Id));
            Assert.That(page["counts"]![state]!.GetValue<int>(), Is.EqualTo(1));
            var reset = new { edit = result["edit"]!.ToString(), action = "clear-translation" };
            var cleared = (await app.Post("/api/write", reset))["message"]!;
            Assert.That(cleared["state"]!.ToString(), Is.EqualTo("pending"));
        }
    }
}
