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
        public void Set_RenameAndEdit_KeepsTheUuidOrderAndTranslationFile()
        {
            Invoke(0, "message", "add", "menu.settings", "--text", "設定");
            var translation = File.ReadAllBytes(Path.Combine(_project, MenuFile));
            var opened = OpenSource("menu.play");
            var result = Invoke(0, "message", "set", "menu.play", "--expected", opened, "--new-key", "menu.start",
                "--text", "残り{$n}回", "--args", """{"n":{"type":"int"}}""", "--desc", "Home");
            var messages = ReadFile(JapaneseMenu)["messages"]!.AsObject();
            Assert.That(messages.Select(row => row.Key), Is.EqualTo(new[] { "start", "settings" }));
            Assert.That(messages["start"]!["id"]!.ToString(), Is.EqualTo(TestCatalog.Id));
            Assert.That(messages["start"]!["text"]!.ToString(), Is.EqualTo("残り{$n}回"));
            Assert.That(result["operation"]!["changes"]![0]!["key"]!.ToString(), Is.EqualTo("menu.start"));
            Assert.That(JsonNode.DeepEquals(result["operation"]!["source"], GetSource(TestCatalog.Id)), Is.True);
            Assert.That(File.ReadAllBytes(Path.Combine(_project, MenuFile)), Is.EqualTo(translation));
            Diagnostic(Invoke(1, "message", "set", "menu.play", "--expected", opened, "--text", "Stale"), "E-CONFLICT");
            Invoke(0, "message", "add", "menu.play", "--text", "Replacement");
            Diagnostic(Invoke(1, "message", "set", "menu.play", "--expected", opened, "--desc", "Stale"), "E-CONFLICT");
            Assert.That(GetSource("menu.play")["message"]!["text"]!.ToString(), Is.EqualTo("Replacement"));
            Assert.That(GetSource(TestCatalog.Id)["key"]!.ToString(), Is.EqualTo("menu.start"));
        }

        [Test]
        public void Set_MoveWithChanges_PreservesEffectiveSettingsAndUsesTheNewSnapshot()
        {
            Change("loc.json", doc => doc["locales"]!.AsArray().Add("de"));
            Change(JapaneseMenu, file =>
            {
                file["sourceLocale"] = "de";
                file["defaults"] = new JsonObject { ["tier"] = "commerce" };
            });
            var source = GetSource("menu.play");
            var changes = new JsonObject { ["key"] = "shop.play", ["text"] = "Anfangen", ["desc"] = "Shop" };
            var input = SourceRequest(source, changes);
            var preview = InvokeWithInput(0, input, "message", "set", "menu.play", "--input", "-", "--dry-run");
            var files = preview["operation"]!["files"]!.AsArray().Select(path => path!.ToString());
            Assert.That(files, Is.EqualTo(new[] { "messages/shop.json", JapaneseMenu }));
            Assert.That(JsonNode.DeepEquals(source, GetSource(TestCatalog.Id)), Is.True);

            var result = InvokeWithInput(0, input, "message", "set", "menu.play", "--input", "-");
            var saved = result["operation"]!["source"]!.AsObject();
            Assert.That(JsonNode.DeepEquals(saved, GetSource(TestCatalog.Id)), Is.True);
            Assert.That(saved["file"]!.ToString(), Is.EqualTo("messages/shop.json"));
            Assert.That(saved["sourceLocale"]!.ToString(), Is.EqualTo("de"));
            Assert.That(saved["tier"]!.ToString(), Is.EqualTo("commerce"));
            Assert.That(saved["message"]!["text"]!.ToString(), Is.EqualTo("Anfangen"));
            Assert.That(File.Exists(Path.Combine(_project, JapaneseMenu)), Is.False);
            Assert.That(Entry(ReadFile(MenuFile))["key"]!.ToString(), Is.EqualTo("menu.play"));
            var next = SourceRequest(saved, new JsonObject { ["desc"] = "Again" });
            InvokeWithInput(0, next, "message", "set", "shop.play", "--input", "-");
            Assert.That(GetSource(TestCatalog.Id)["message"]!["desc"]!.ToString(), Is.EqualTo("Again"));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Set_InterruptedAfterCopy_OnlyCompletesAnIdenticalCombinedChange(bool conflict)
        {
            var opened = OpenSource("menu.play");
            var old = ReadFile(JapaneseMenu)["messages"]!["play"]!.DeepClone();
            var copy = old.DeepClone();
            copy["text"] = "Start";
            copy["desc"] = conflict ? "Other" : "Home";
            WriteJson(JapaneseTitle, new JsonObject
            {
                ["schemaVersion"] = 1,
                ["namespace"] = "title",
                ["messages"] = new JsonObject { ["start"] = copy }
            });
            var target = File.ReadAllBytes(Path.Combine(_project, JapaneseTitle));
            var result = Invoke(conflict ? 1 : 0, "message", "set", "menu.play", "--new-key", "title.start",
                "--expected", opened, "--text", "Start", "--desc", "Home");
            if (conflict)
            {
                Diagnostic(result, "E-CONFLICT");
                Assert.That(JsonNode.DeepEquals(old, ReadFile(JapaneseMenu)["messages"]!["play"]), Is.True);
            }
            else
            {
                Assert.That(File.Exists(Path.Combine(_project, JapaneseMenu)), Is.False);
                Assert.That(GetSource(TestCatalog.Id)["key"]!.ToString(), Is.EqualTo("title.start"));
                Assert.That(result["operation"]!["files"]!.AsArray(), Has.Count.EqualTo(1));
            }
            Assert.That(File.ReadAllBytes(Path.Combine(_project, JapaneseTitle)), Is.EqualTo(target));
        }

        [TestCase("shop.buy_confirm", "Valid", "E-CONFLICT")]
        [TestCase("menu", "Valid", "E-SCHEMA")]
        [TestCase("shop.buy-confirm", "Valid", "E-CODEGEN")]
        [TestCase("title.start", "Bad {", "E-SYNTAX")]
        public void Set_RejectedRename_LeavesBothFilesUntouched(string newKey, string text, string code)
        {
            var opened = OpenSource("menu.play");
            var original = File.ReadAllBytes(Path.Combine(_project, JapaneseMenu));
            var other = File.ReadAllBytes(Path.Combine(_project, "messages/shop.json"));
            var result = Invoke(1, "message", "set", "menu.play", "--new-key", newKey, "--expected", opened, "--text", text);
            var error = Diagnostic(result, code);
            if (code == "E-SYNTAX" || code == "E-CODEGEN")
            {
                Assert.That(error["key"]!.ToString(), Is.EqualTo(newKey));
                Assert.That(error["id"]!.ToString(), Is.EqualTo(TestCatalog.Id));
                Assert.That(error["file"]!.ToString(), Is.EqualTo(code == "E-SYNTAX" ? JapaneseTitle : "messages/shop.json"));
            }
            Assert.That(File.ReadAllBytes(Path.Combine(_project, JapaneseMenu)), Is.EqualTo(original));
            Assert.That(File.ReadAllBytes(Path.Combine(_project, "messages/shop.json")), Is.EqualTo(other));
            Assert.That(File.Exists(Path.Combine(_project, JapaneseTitle)), Is.False);
        }

        [Test]
        public void Set_OptionLikeKey_RemainsAddressableAfterRename()
        {
            const string Key = "--archive.start";
            var opened = OpenSource("menu.play");
            var renamed = Invoke(0, "message", "set", "menu.play", "--expected", opened, "--new-key=" + Key);
            Assert.That(renamed["operation"]!["source"]!["key"]!.ToString(), Is.EqualTo(Key));
            var read = Invoke(0, "message", "get", "--", Key);
            Assert.That(read["operation"]!["source"]!["message"]!["id"]!.ToString(), Is.EqualTo(TestCatalog.Id));
            var saved = InvokeWithInput(0, read.ToJsonString(), "message", "set", "--expected", "-", "--desc", "New menu", "--", Key);
            Assert.That(saved["operation"]!["source"]!["message"]!["desc"]!.ToString(), Is.EqualTo("New menu"));
            Invoke(0, "message", "move", "--", Key, "menu.play");
            Assert.That(GetSource(TestCatalog.Id)["key"]!.ToString(), Is.EqualTo("menu.play"));
        }
    }
}
