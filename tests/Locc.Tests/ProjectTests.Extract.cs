using System;
using System.IO;
using System.Text.Json.Nodes;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        private static JsonObject TableRow(string businessKey, string name, string text)
        {
            return new JsonObject
            {
                ["businessKey"] = businessKey,
                ["name"] = name,
                ["text"] = text
            };
        }

        private string Table(params JsonObject[] rows)
        {
            var table = new JsonObject
            {
                ["schemaVersion"] = 1,
                ["namespace"] = "items",
                ["rows"] = new JsonArray(rows)
            };
            var path = Path.Combine(_root, "items.json");
            File.WriteAllText(path, table.ToJsonString());
            return path;
        }

        [Test]
        public void Extract_StableBusinessId_UsesRfcUuidV5AcrossKeyChanges()
        {
            const string expected = "d863d18c-0f7d-5d8a-b5ce-43a74a9ba7fc";
            const string file = "messages/items.json";
            var path = Table(TableRow("item:1001:name", "sword", "剣"));
            Invoke(0, "message", "sync", "--input", path, "--dry-run");
            Assert.That(File.Exists(Path.Combine(_project, file)), Is.False);
            Invoke(0, "message", "sync", "--input", path);
            var generated = ReadFile(file);
            Assert.That(generated["generated"]!.GetValue<bool>(), Is.True);
            Assert.That(generated["messages"]!["sword"]!["id"]!.ToString(), Is.EqualTo(expected));
            Diagnostic(Invoke(1, "message", "set", "items.sword", "--text", "changed"), "E-PROTECTED");
            Invoke(0, "translation", "edit", "items.sword", "--text", "Sword", "--locale", "en", "--by", "translator");
            Table(TableRow("item:1001:name", "blade", "刀"));
            Invoke(0, "message", "sync", "--input", path);
            Assert.That(ReadFile(file)["messages"]!["blade"]!["id"]!.ToString(), Is.EqualTo(expected));
            Diagnostic(Run(0), "W-STALE");
            Invoke(0, "project", "format");
            Assert.That(ReadFile("translations/en/items.json")["entries"]![expected]!["key"]!.ToString(), Is.EqualTo("items.blade"));
        }

        [Test]
        public void Extract_DuplicateBusinessKeyOrInvalidPattern_CannotReplaceExistingData()
        {
            var table = Table(TableRow("item:1001:name", "name", "剣"));
            Invoke(0, "message", "sync", "--input", table);
            var file = Path.Combine(_project, "messages/items.json");
            var saved = File.ReadAllBytes(file);
            Table(TableRow("duplicate", "name", "a"), TableRow("duplicate", "other", "b"));
            Diagnostic(Invoke(1, "message", "sync", "--input", table), "E-ID-DUP");
            Table(TableRow("item:1001:name", "name", "{"));
            Diagnostic(Invoke(1, "message", "sync", "--input", table), "E-SYNTAX");
            Assert.That(File.ReadAllBytes(file), Is.EqualTo(saved));
        }

        [Test]
        public void Move_CaseAliasedNamespace_NeverDeletesTheOriginal()
        {
            if (!File.Exists(Path.Combine(_project, "messages/MENU.json")))
            {
                Assert.Ignore("Requires a case-insensitive filesystem.");
            }
            var before = File.ReadAllBytes(Path.Combine(_project, JapaneseMenu));
            Diagnostic(Invoke(1, "message", "move", "menu.play", "MENU.start"), "E-CONFLICT");
            Assert.That(File.ReadAllBytes(Path.Combine(_project, JapaneseMenu)), Is.EqualTo(before));
        }

        [Test]
        public void Move_UnknownSourceMetadata_CannotBeSilentlyDiscarded()
        {
            Change(JapaneseMenu, doc => doc["customMetadata"] = 42);
            Diagnostic(Invoke(1, "message", "move", "menu.play", "title.start"), "E-SCHEMA");
            Assert.That(ReadFile(JapaneseMenu)["customMetadata"]!.GetValue<int>(), Is.EqualTo(42));
        }

        [Test]
        public void Keep_MultiplePriorRevisions_RequiresAnExplicitChoice()
        {
            OnlyMenu();
            SetState("approved");
            Change("loc.json", doc => doc["locales"]!.AsArray().Add("de"));
            var other = ReadFile(MenuFile);
            other["locale"] = "de";
            Current(other)["rev"] = "1234567890abcdef";
            WriteJson("translations/de/menu.json", other);
            Invoke(0, "message", "set", "menu.play", "--text", "開始！");
            Diagnostic(Invoke(1, "translation", "keep", "menu.play", "--reason", "small change", "--by", "reviewer"), "E-REV-MISMATCH");
            Invoke(0, "translation", "keep", "menu.play", "--reason", "small change", "--by", "reviewer", "--from-rev", "ac349efb539530d1");
            Assert.That(Current(ReadFile(MenuFile))["source"]!.ToString(), Is.EqualTo("開始！"));
            Assert.That(JsonNode.DeepEquals(other, ReadFile("translations/de/menu.json")), Is.True);
        }
    }
}
