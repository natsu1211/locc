using System.IO;
using System.Text.Json.Nodes;
using Locc.Tooling;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        [Test]
        public void TranslationStates_Reopen_PreservesTheTextContextIssuesAndCandidate()
        {
            OnlyMenu();
            SetState("approved");
            var store = new ProjectStore(_project);
            store.ApplyReview(store.Capture("menu.play", "en"), Reviewer,
                new[] { new ReviewIssue("style", "warning", "Check the tone.") });
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "Start", "ai:writer");
            Change(JapaneseMenu, doc => doc["messages"]!["play"]!["desc"] = "Different context");
            var before = ReadFile(MenuFile);
            Invoke(0, "translation", "reopen", "menu.play", "--locale", "en", "--by", "editor", "--dry-run");
            Assert.That(JsonNode.DeepEquals(before, ReadFile(MenuFile)), Is.True);
            Invoke(0, "translation", "reopen", "menu.play", "--locale", "en", "--by", "editor");
            var after = ReadFile(MenuFile);
            var current = Current(after);
            Assert.That(current["state"]!.ToString(), Is.EqualTo("draft"));
            Assert.That(current["origin"]!.ToString(), Is.EqualTo("human:editor"));
            Assert.That(current.ContainsKey("by"), Is.False);
            Assert.That(current.ContainsKey("seal"), Is.False);
            foreach (var field in new[] { "text", "rev", "source", "ctx", "issues" })
            {
                Assert.That(JsonNode.DeepEquals(Current(before)[field], current[field]), Is.True, field);
            }
            Assert.That(JsonNode.DeepEquals(Entry(before)["candidate"], Entry(after)["candidate"]), Is.True);
            Run(1, profile: "release");
        }

        [TestCase("draft")]
        [TestCase("approved")]
        public void TranslationStates_Clear_RemovesOnlyTheSelectedEntryAndBothSlots(string state)
        {
            SetState(state);
            Change("loc.json", config => config["locales"]!.AsArray().Add("zh-Hans"));
            Invoke(0, "translation", "edit", "menu.play", "--locale", "zh-Hans", "--by", "editor", "--text", "开始");
            Invoke(0, "translation", "edit", "menu.play", "--locale", "en", "--by", "editor", "--slot", "candidate", "--text", "Start");
            Invoke(0, "message", "add", "menu.exit", "--text", "終了");
            Invoke(0, "translation", "edit", "menu.exit", "--locale", "en", "--by", "editor", "--text", "Exit");
            var other = Hash(Path.Combine(_project, "translations/zh-Hans/menu.json"));
            var source = Hash(Path.Combine(_project, JapaneseMenu));
            var expected = ReadFile(MenuFile);
            Invoke(0, "translation", "clear", "menu.play", "--locale", "en", "--dry-run");
            Assert.That(JsonNode.DeepEquals(ReadFile(MenuFile), expected), Is.True);
            Invoke(0, "translation", "clear", "menu.play", "--locale", "en");
            expected["entries"]!.AsObject().Remove(TestCatalog.Id);
            Assert.That(JsonNode.DeepEquals(ReadFile(MenuFile), expected), Is.True);
            Assert.That(Hash(Path.Combine(_project, JapaneseMenu)), Is.EqualTo(source));
            Assert.That(Hash(Path.Combine(_project, "translations/zh-Hans/menu.json")), Is.EqualTo(other));
            var detail = new ReviewWorkspace(_project).Detail(TestCatalog.Id, "en");
            Assert.That(detail["current"], Is.Null);
            Assert.That(detail["candidate"], Is.Null);
            Assert.That(detail["state"]!.ToString(), Is.EqualTo("pending"));
            Diagnostic(Invoke(1, "translation", "clear", "menu.play", "--locale", "en"), "E-REF-MISSING");
        }

        [Test]
        public void TranslationStates_OldEditToken_CannotClearAChangedCandidateOrAReusedKey()
        {
            SetState("approved");
            var store = new ProjectStore(_project);
            var before = store.Capture("menu.play", "en");
            store.SaveDraft(before, "Start", "editor", "candidate");
            Assert.That(() => store.ClearTranslation(before), Throws.TypeOf<ProjectError>().With.Property("Code").EqualTo("E-CONFLICT"));
            Assert.That(() => store.Reopen(before, "editor"), Throws.TypeOf<ProjectError>().With.Property("Code").EqualTo("E-CONFLICT"));
            var original = store.Capture("menu.play", "en");
            store.Move("menu.play", "menu.start");
            store.Add("menu.play", "別のボタン");
            store.SaveDraft(store.Capture("menu.play", "en"), "Other", "editor");
            Assert.That(() => store.ClearTranslation(original), Throws.TypeOf<ProjectError>().With.Property("Code").EqualTo("E-CONFLICT"));
            Assert.That(store.Capture("menu.play", "en").Current, Is.EqualTo("Other"));
            Assert.That(store.Capture("menu.start", "en").Candidate, Is.EqualTo("Start"));
        }

        [Test]
        public void TranslationStates_ClearLastTranslation_AcceptsANewDraftAfterReset()
        {
            OnlyMenu();
            Invoke(0, "translation", "clear", "menu.play", "--locale", "en");
            Assert.That(ReadFile(MenuFile)["entries"]!.AsObject(), Is.Empty);
            Run(1, profile: "release");
            Invoke(0, "translation", "edit", "menu.play", "--locale", "en", "--by", "editor", "--text", "New translation");
            Assert.That(Current(ReadFile(MenuFile))["text"]!.ToString(), Is.EqualTo("New translation"));
        }
    }
}
