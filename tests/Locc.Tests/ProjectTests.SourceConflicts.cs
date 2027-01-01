using System.IO;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Locc.Tooling;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        [Test]
        public async Task Set_ConcurrentEditsToDifferentMessagesInOneShard_PreservesBoth()
        {
            var first = SourceRequest(GetSource(Buy), new JsonObject { ["desc"] = "Price" });
            var second = SourceRequest(GetSource(Purchase), new JsonObject { ["desc"] = "Reward" });

            await Task.WhenAll(
                Task.Run(() => InvokeWithInput(0, first, "message", "set", "shop.buy_confirm", "--input", "-")),
                Task.Run(() => InvokeWithInput(0, second, "message", "set", "shop.purchase_success", "--input", "-")));

            var messages = ReadFile("messages/shop.json")["messages"]!;
            Assert.That(messages["buy_confirm"]!["desc"]!.ToString(), Is.EqualTo("Price"));
            Assert.That(messages["purchase_success"]!["desc"]!.ToString(), Is.EqualTo("Reward"));
        }

        [Test]
        public void Set_TranslationChangedAfterOpening_PreservesTheDraftAndInvalidatesTheReview()
        {
            var opened = OpenSource("menu.play");
            var store = new ProjectStore(_project);
            Invoke(0, "translation", "edit", "menu.play", "--locale", "en", "--text", "Start", "--by", "translator");
            var review = store.Capture("menu.play", "en");
            var before = File.ReadAllBytes(Path.Combine(_project, MenuFile));
            Invoke(0, "message", "set", "menu.play", "--expected", opened, "--desc", "Home screen");
            var conflict = Assert.Throws<ProjectError>(() => store.Approve(review, "reviewer"));
            Assert.That(conflict!.Code, Is.EqualTo("E-CONFLICT"));
            Assert.That(File.ReadAllBytes(Path.Combine(_project, MenuFile)), Is.EqualTo(before));
        }

        [Test]
        public void Set_SourceAndDescriptionChange_LeavesApprovalProofIntactButBlocksStaleRelease()
        {
            OnlyMenu();
            SetState("approved");
            var before = File.ReadAllBytes(Path.Combine(_project, MenuFile));
            var opened = OpenSource("menu.play");
            var report = Invoke(0, "message", "set", "menu.play", "--expected", opened, "--desc", "Use a verb");
            var current = EnglishStatus(Run(0, "status"))["current"]!;
            Assert.That(current["needsReview"]!.GetValue<bool>(), Is.True);
            Assert.That(current["isStale"]!.GetValue<bool>(), Is.False);
            File.WriteAllText(opened, report.ToJsonString());
            Invoke(0, "message", "set", "menu.play", "--expected", opened, "--text", "開始！", "--semantic-version", "5");
            var stale = EnglishStatus(Run(1, "status", "release"))["current"]!;
            Assert.That(stale["isStale"]!.GetValue<bool>(), Is.True);
            Assert.That(stale["eligible"]!.GetValue<bool>(), Is.False);
            Assert.That(File.ReadAllBytes(Path.Combine(_project, MenuFile)), Is.EqualTo(before));
            Diagnostic(Invoke(1, "message", "set", "menu.play", "--expected", OpenSource("menu.play"), "--semantic-version", "4"),
                "E-SCHEMA");
        }

        [Test]
        public void Set_ContractNoLongerFitsTranslation_FlagsItWithoutChangingText()
        {
            OnlyMenu();
            SetState("approved");
            var before = File.ReadAllBytes(Path.Combine(_project, MenuFile));
            Invoke(0, "message", "set", "menu.play", "--expected", OpenSource("menu.play"),
                "--text", "開始 {$name}", "--args", """{"name":{"type":"string"}}""");
            var report = Run(1, "status", "release");
            var error = Diagnostic(report, "E-ARG-USAGE");
            Assert.That(error["locale"]!.ToString(), Is.EqualTo("en"));
            Assert.That(EnglishStatus(report)["current"]!["valid"]!.GetValue<bool>(), Is.False);
            Assert.That(File.ReadAllBytes(Path.Combine(_project, MenuFile)), Is.EqualTo(before));
        }
    }
}
