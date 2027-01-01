using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        [Test]
        public void Edit_MalformedTranslatedPattern_LocatesMessageAndSlot()
        {
            var response = Invoke(1, "translation", "edit", "menu.play", "--locale", "en", "--by", "author", "--text", "Line\n{");
            var diagnostic = Diagnostic(response, "E-SYNTAX");
            Assert.That(diagnostic["file"]!.ToString(), Is.EqualTo(MenuFile));
            Assert.That(diagnostic["id"]!.ToString(), Is.EqualTo(TestCatalog.Id));
            Assert.That(diagnostic["key"]!.ToString(), Is.EqualTo("menu.play"));
            Assert.That(diagnostic["slot"]!.ToString(), Is.EqualTo("current"));
            Assert.That(diagnostic["line"]!.GetValue<int>(), Is.EqualTo(2));
        }

        private JsonObject ReadFile(string relative)
        {
            return JsonNode.Parse(File.ReadAllBytes(Path.Combine(_project, relative)))!.AsObject();
        }

        [Test]
        public void Commands_InitAddEditAndApprove_ProduceAReleaseCatalogOffline()
        {
            _project = Path.Combine(_root, "new store");
            Invoke(0, "project", "init", "--source", "ja", "--targets", "en", "--dry-run");
            Assert.That(Directory.Exists(_project), Is.False);
            Invoke(0, "project", "init", "--source", "ja", "--targets", "en");
            Diagnostic(Invoke(1, "project", "init", "--source", "ja", "--targets", "en"), "E-CONFLICT");
            Invoke(0, "message", "add", "shop.count", "--text", "残り{$n}個", "--args", """{"n":{"type":"int"}}""");
            var message = ReadFile("messages/shop.json")["messages"]!["count"]!;
            var id = Guid.Parse(message["id"]!.GetValue<string>());
            Assert.That(id, Is.Not.EqualTo(Guid.Empty));
            Diagnostic(Invoke(1, "message", "add", "shop.count", "--text", "Duplicate"), "E-KEY-DUP");
            Diagnostic(Invoke(1, "translation", "edit", "shop.count", "--locale", "en", "--text", "Missing", "--by", "human"),
                "E-ARG-USAGE");
            Assert.That(File.Exists(Path.Combine(_project, "translations/en/shop.json")), Is.False);
            Invoke(0, "translation", "edit", "shop.count", "--locale", "en", "--text", "{$n} left", "--by", "author");
            Diagnostic(Run(1, profile: "release"), "E-TIER-STATE");
            Invoke(0, "translation", "approve", "shop.count", "--locale", "en", "--by", "reviewer");
            Run(0, "build", "release", _output);
            var catalog = OutputJson("catalogs/en/common.json");
            Assert.That(catalog["messages"]![id.ToString()]!["key"]!.GetValue<string>(), Is.EqualTo("shop.count"));
        }

        [Test]
        public void Approve_DryRunIsReadOnly_ThenBindsTheHumanAndAllFields()
        {
            OnlyMenu();
            var original = File.ReadAllBytes(Path.Combine(_project, MenuFile));
            var preview = Invoke(0, "translation", "approve", "menu.play", "--locale", "en", "--by", "reviewer", "--dry-run");
            Assert.That(preview["operation"]!["dryRun"]!.GetValue<bool>(), Is.True);
            Assert.That(File.ReadAllBytes(Path.Combine(_project, MenuFile)), Is.EqualTo(original));
            Assert.That(Directory.Exists(Path.Combine(_project, ".loc")), Is.False);
            Diagnostic(Invoke(1, "translation", "approve", "menu.play", "--locale", "en", "--by", "ai:robot"), "E-AUTHOR");
            Invoke(0, "translation", "approve", "menu.play", "--locale", "en", "--by", "human:reviewer");
            var approved = Current(ReadFile(MenuFile));
            Assert.That(approved["state"]!.GetValue<string>(), Is.EqualTo("approved"));
            Assert.That(approved["by"]!.GetValue<string>(), Is.EqualTo("human:reviewer"));
            Run(0, profile: "release");
            Invoke(0, "translation", "edit", "menu.play", "--locale", "en", "--text", "Start", "--by", "editor");
            var edited = Current(ReadFile(MenuFile));
            Assert.That(edited["state"]!.GetValue<string>(), Is.EqualTo("draft"));
            Assert.That(edited["origin"]!.GetValue<string>(), Is.EqualTo("human:editor"));
            Assert.That(edited["seal"], Is.Null);
            Diagnostic(Run(1, profile: "release"), "E-TIER-STATE");
        }

        [Test]
        public void Approve_StaleOrBlocked_DoesNotOverrideReviewProblems()
        {
            OnlyMenu();
            Change(MenuFile, root => Current(root)["issues"] = new JsonArray(new JsonObject
            {
                ["severity"] = "error",
                ["message"] = "reword",
                ["code"] = "accuracy"
            }));
            Diagnostic(Invoke(1, "translation", "approve", "menu.play", "--locale", "en", "--by", "reviewer"), "E-ISSUE");
            Change(MenuFile, root => Current(root).Remove("issues"));
            Change("messages/menu.json", root => root["messages"]!["play"]!["text"] = "遊ぶ");
            Diagnostic(Invoke(1, "translation", "approve", "menu.play", "--locale", "en", "--by", "reviewer"), "E-STALE");
            Assert.That(Current(ReadFile(MenuFile))["state"]!.GetValue<string>(), Is.EqualTo("draft"));
        }

        [TestCase("approved")]
        [TestCase("checked")]
        public void AckContext_CurrentProof_IsReboundOnlyForChecked(string state)
        {
            OnlyMenu();
            SetState(state);
            SetTier("checked", true);
            Change("messages/menu.json", doc => doc["messages"]!["play"]!["desc"] = "A button");
            var before = Current(ReadFile(MenuFile));
            Diagnostic(Run(1, profile: "release"), "W-CTX");
            Invoke(0, "translation", "confirm-context", "menu.play", "--locale", "en", "--by", "editor");
            var after = Current(ReadFile(MenuFile));
            Assert.That(after["ctx"]!.ToString(), Is.Not.EqualTo(before["ctx"]!.ToString()));
            Assert.That(after["seal"]!.ToString() == before["seal"]!.ToString(), Is.EqualTo(state == "approved"));
            Run(0, profile: "release");
        }

        [Test]
        public void AckContext_EditedAiText_NeverRestoresAnInvalidSeal()
        {
            OnlyMenu();
            SetState("checked");
            Change(MenuFile, root => Current(root)["text"] = "External edit");
            Diagnostic(Invoke(1, "translation", "confirm-context", "menu.play", "--locale", "en", "--by", "editor"), "E-SEAL");
            Invoke(0, "project", "format");
            Assert.That(Current(ReadFile(MenuFile))["seal"]!.GetValue<string>(), Is.EqualTo(ProofChecked));
            Assert.That(EnglishStatus(Run(0, "status"))["current"]!["protected"]!.GetValue<bool>(), Is.True);
        }

        [TestCase("accept")]
        [TestCase("reject")]
        public void Candidate_ExplicitDecision_LeavesProtectedCurrent(string command)
        {
            OnlyMenu();
            SetState("approved");
            Change(MenuFile, file =>
            {
                var candidate = Current(file).DeepClone().AsObject();
                candidate["text"] = "Alternative";
                candidate["state"] = "draft";
                candidate["origin"] = "human:editor";
                candidate.Remove("seal");
                candidate.Remove("by");
                Entry(file)["candidate"] = candidate;
            });
            Invoke(0, "translation", command, "menu.play", "--locale", "en", "--by", "reviewer");
            var entry = Entry(ReadFile(MenuFile));
            Assert.That(entry["candidate"], Is.Null);
            Assert.That(entry["current"]!["text"]!.ToString(), Is.EqualTo(command == "accept" ? "Alternative" : "Play"));
            Assert.That(entry["current"]!["state"]!.ToString(), Is.EqualTo(command == "accept" ? "draft" : "approved"));
            Assert.That(EnglishStatus(Run(0, "status"))["current"]!["protected"]!.GetValue<bool>(), Is.True);
        }

        [Test]
        public void Keep_EquivalentSource_ChangesOnlyCurrentSourceAndProof()
        {
            OnlyMenu();
            SetState("approved");
            Change(MenuFile, file => Entry(file)["candidate"] = Current(file).DeepClone());
            Invoke(0, "message", "set", "menu.play", "--text", "開始！");
            var oldSlot = Current(ReadFile(MenuFile));
            var args = new[] { "translation", "keep", "menu.play", "--reason", "punctuation", "--by", "author" };
            var preview = Invoke(0, args.Append("--dry-run").ToArray());
            var diff = preview["operation"]!["changes"]![0]!;
            Assert.That(diff["before"]!.ToString(), Is.EqualTo("開始"));
            Assert.That(diff["after"]!.ToString(), Is.EqualTo("開始！"));
            Assert.That(JsonNode.DeepEquals(oldSlot, Current(ReadFile(MenuFile))), Is.True);
            Invoke(0, args);
            var file = ReadFile(MenuFile);
            var slot = Current(file);
            Assert.That(slot["source"]!.ToString(), Is.EqualTo("開始！"));
            Assert.That(slot["text"]!.ToString(), Is.EqualTo("Play"));
            Assert.That(slot["by"]!.ToString(), Is.EqualTo("human:reviewer"));
            Assert.That(slot["seal"]!.ToString(), Is.Not.EqualTo(ProofApproved));
            Assert.That(JsonNode.DeepEquals(Entry(file)["candidate"], oldSlot), Is.True);
            Run(0, profile: "release");
        }

        [TestCase("semanticVersion")]
        [TestCase("sourceLocale")]
        [TestCase("invalidSeal")]
        public void Keep_IncompatibleHistory_FailsWithoutWriting(string field)
        {
            OnlyMenu();
            SetState("approved");
            Change("loc.json", doc => doc["locales"]!.AsArray().Add("de"));
            Change("messages/menu.json", doc =>
            {
                var message = doc["messages"]!["play"]!;
                message["text"] = "遊ぶ";
                if (field == "semanticVersion")
                {
                    message["semanticVersion"] = 1;
                }
                if (field == "sourceLocale")
                {
                    message["sourceLocale"] = "de";
                }
            });
            if (field == "invalidSeal")
            {
                Change(MenuFile, root => Current(root)["text"] = "Edited");
            }
            var previous = File.ReadAllBytes(Path.Combine(_project, MenuFile));
            var response = Invoke(1, "translation", "keep", "menu.play", "--locale", "en", "--by", "author", "--reason", "typo");
            Diagnostic(response, field == "invalidSeal" ? "E-SEAL" : "E-REV-MISMATCH");
            Assert.That(File.ReadAllBytes(Path.Combine(_project, MenuFile)), Is.EqualTo(previous));
        }
    }
}
