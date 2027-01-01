using System;
using System.IO;
using System.Text.Json.Nodes;
using Locc.Tooling;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        private static StoreResult SetSource(ProjectStore store, string key, string text)
        {
            return store.UpdateSource(key, store.GetSource(key), new JsonObject { ["text"] = text });
        }

        private JsonObject GetSource(string selector)
        {
            return Invoke(0, "message", "get", selector)["operation"]!["source"]!.AsObject();
        }

        [Test]
        public void GetSource_KeyOrUuid_ReturnsCompleteDefinitionWithoutTranslationsOrWrites()
        {
            Change(JapaneseMenu, file =>
            {
                file["defaults"] = new JsonObject { ["tier"] = "commerce" };
                file["messages"]!["play"]!["desc"] = "Main button";
                file["messages"]!["play"]!["limits"] = new JsonObject { ["maxChars"] = 30 };
            });
            var before = File.ReadAllBytes(Path.Combine(_project, JapaneseMenu));
            var source = GetSource("menu.play");

            Assert.That(JsonNode.DeepEquals(source, GetSource(TestCatalog.Id.ToUpperInvariant())), Is.True);
            Assert.That(source["key"]!.ToString(), Is.EqualTo("menu.play"));
            Assert.That(source["file"]!.ToString(), Is.EqualTo(JapaneseMenu));
            Assert.That(source["sourceLocale"]!.ToString(), Is.EqualTo("ja"));
            Assert.That(source["tier"]!.ToString(), Is.EqualTo("commerce"));
            Assert.That(source["generated"]!.GetValue<bool>(), Is.False);
            Assert.That(JsonNode.DeepEquals(source["message"], ReadFile(JapaneseMenu)["messages"]!["play"]), Is.True);
            Assert.That(source.ToJsonString(), Does.Not.Contain("human:sample"));
            Assert.That(File.ReadAllBytes(Path.Combine(_project, JapaneseMenu)), Is.EqualTo(before));
            Assert.That(Directory.Exists(Path.Combine(_project, ".loc")), Is.False);
        }

        [Test]
        public void GetSource_GeneratedFile_ExposesReadOnlyOriginAndArguments()
        {
            Change("messages/shop.json", file => file["generated"] = true);
            var source = GetSource("shop.buy_confirm");
            Assert.That(source["generated"]!.GetValue<bool>(), Is.True);
            Assert.That(source["message"]!["args"]!["count"]!["type"]!.ToString(), Is.EqualTo("int"));
        }

        [Test]
        public void GetSource_UnknownIdentity_ReturnsDiagnosticWithoutChoosingAnotherMessage()
        {
            Diagnostic(Invoke(1, "message", "get", "menu.missing"), "E-REF-MISSING");
            Diagnostic(Invoke(1, "message", "get", Guid.NewGuid().ToString("D")), "E-REF-MISSING");
            Diagnostic(Invoke(2, "message", "get", "menu.play", "--dry-run"), "E-USAGE");
        }

        private string OpenSource(string key)
        {
            var file = Path.Combine(_root, "opened source.json");
            File.WriteAllText(file, Invoke(0, "message", "get", key).ToJsonString());
            return file;
        }

        [Test]
        public void Set_CombinedDefinitionUpdate_PreservesIdentityMetadataAndTranslations()
        {
            Change(JapaneseMenu, file => file["messages"]!["play"]!["screen"] = "main");
            var before = File.ReadAllBytes(Path.Combine(_project, MenuFile));
            var opened = OpenSource("menu.play");
            const string Args = """{"n":{"type":"int","desc":"Lives","examples":[1,2]}}""";
            var report = Invoke(0, "message", "set", "menu.play", "--expected", opened, "--text", "残り{$n :integer}回",
                "--args", Args, "--desc", "Start a run", "--semantic-version", "2");
            var after = ReadFile(JapaneseMenu)["messages"]!["play"]!;
            Assert.That(after["id"]!.ToString(), Is.EqualTo(TestCatalog.Id));
            Assert.That(after["text"]!.ToString(), Is.EqualTo("残り{$n :integer}回"));
            Assert.That(after["desc"]!.ToString(), Is.EqualTo("Start a run"));
            Assert.That(after["semanticVersion"]!.GetValue<int>(), Is.EqualTo(2));
            Assert.That(after["screen"]!.ToString(), Is.EqualTo("main"));
            Assert.That(JsonNode.DeepEquals(after["args"], JsonNode.Parse(Args)), Is.True);
            Assert.That(JsonNode.DeepEquals(report["operation"]!["source"], GetSource(TestCatalog.Id)), Is.True);
            Assert.That(File.ReadAllBytes(Path.Combine(_project, MenuFile)), Is.EqualTo(before));

            File.WriteAllText(opened, report.ToJsonString());
            Invoke(0, "message", "set", "menu.play", "--expected", opened, "--text=", "--desc", "", "--args", "{}");
            var cleared = ReadFile(JapaneseMenu)["messages"]!["play"]!;
            Assert.That(cleared["text"]!.ToString(), Is.Empty);
            Assert.That(cleared["desc"], Is.Null);
            Assert.That(cleared["args"], Is.Null);
            Assert.That(cleared["semanticVersion"]!.GetValue<int>(), Is.EqualTo(2));
        }

        [Test]
        public void Set_DryRun_ValidatesWithoutTakingLockOrChangingTheSource()
        {
            var before = File.ReadAllBytes(Path.Combine(_project, JapaneseMenu));
            var opened = OpenSource("menu.play");
            var result = Invoke(0, "message", "set", "menu.play", "--expected", opened, "--desc", "Home", "--dry-run");
            Assert.That(result["operation"]!["dryRun"]!.GetValue<bool>(), Is.True);
            Assert.That(result["operation"]!["files"]![0]!.ToString(), Is.EqualTo(JapaneseMenu));
            Assert.That(result["operation"]!["source"]!["message"]!["desc"]!.ToString(), Is.EqualTo("Home"));
            Assert.That(File.ReadAllBytes(Path.Combine(_project, JapaneseMenu)), Is.EqualTo(before));
            Assert.That(Directory.Exists(Path.Combine(_project, ".loc")), Is.False);
        }

        [TestCase("text")]
        [TestCase("desc")]
        [TestCase("args")]
        [TestCase("id")]
        [TestCase("defaults")]
        public void Set_ChangedDefinition_ReportsConflictAndPreservesExternalChanges(string field)
        {
            var opened = OpenSource("menu.play");
            Change(JapaneseMenu, file =>
            {
                var message = file["messages"]!["play"]!;
                switch (field)
                {
                    case "defaults":
                        file[field] = new JsonObject { ["tier"] = "commerce" };
                        break;
                    case "args":
                        message[field] = JsonNode.Parse("""{"count":{"type":"int","usage":"optional"}}""");
                        break;
                    case "id":
                        message[field] = Guid.NewGuid().ToString("D");
                        break;
                    default:
                        message[field] = "External";
                        break;
                }
            });
            var before = File.ReadAllBytes(Path.Combine(_project, JapaneseMenu));
            Diagnostic(Invoke(1, "message", "set", "menu.play", "--expected", opened, "--desc", "Mine"), "E-CONFLICT");
            Assert.That(File.ReadAllBytes(Path.Combine(_project, JapaneseMenu)), Is.EqualTo(before));
        }

        [Test]
        public void Set_UnrelatedSourceAndTranslatorEdits_MergesWithoutTouchingEither()
        {
            var opened = OpenSource("shop.buy_confirm");
            Invoke(0, "message", "set", "shop.purchase_success", "--text", "{#game:color value=rare}{$itemName}{/game:color}！");
            Invoke(0, "translation", "edit", "menu.play", "--locale", "en", "--text", "Launch", "--by", "reviewer");
            var other = ReadFile("messages/shop.json")["messages"]!["purchase_success"];
            var translations = File.ReadAllBytes(Path.Combine(_project, MenuFile));
            Invoke(0, "message", "set", "shop.buy_confirm", "--expected", opened, "--desc", "Checkout");
            var messages = ReadFile("messages/shop.json")["messages"]!;
            Assert.That(JsonNode.DeepEquals(other, messages["purchase_success"]), Is.True);
            Assert.That(messages["buy_confirm"]!["args"]!["count"]!["type"]!.ToString(), Is.EqualTo("int"));
            Assert.That(File.ReadAllBytes(Path.Combine(_project, MenuFile)), Is.EqualTo(translations));
        }

        [TestCase("line\n{", "{}", "E-SYNTAX")]
        [TestCase("line\n{$undeclared}", "{}", "E-ARG-UNKNOWN")]
        [TestCase("line", "{\"n\":{\"type\":\"int\"}}", "E-ARG-USAGE")]
        [TestCase("{$n}", "{\"n\":{\"type\":\"enum\",\"values\":[]}}", "E-SCHEMA")]
        public void Set_InvalidFinalPatternOrArguments_ReportsLocationAndWritesNothing(string text, string args, string code)
        {
            var opened = OpenSource("menu.play");
            var before = File.ReadAllBytes(Path.Combine(_project, JapaneseMenu));
            var report = Invoke(1, "message", "set", "menu.play", "--expected", opened, "--text", text, "--args", args, "--desc", "New");
            var error = Diagnostic(report, code);
            Assert.That(error["key"]!.ToString(), Is.EqualTo("menu.play"));
            Assert.That(error["file"]!.ToString(), Is.EqualTo(JapaneseMenu));
            Assert.That(error["id"]!.ToString(), Is.EqualTo(TestCatalog.Id));
            Assert.That(error["line"]!.GetValue<int>(), Is.EqualTo(text.Contains('\n') ? 2 : 1));
            Assert.That(File.ReadAllBytes(Path.Combine(_project, JapaneseMenu)), Is.EqualTo(before));
            Assert.That(Directory.Exists(Path.Combine(_project, ".loc")), Is.False);
        }

        [Test]
        public void Set_GeneratedDefinition_RequiresUpstreamEdit()
        {
            Change(JapaneseMenu, file => file["generated"] = true);
            var opened = OpenSource("menu.play");
            Diagnostic(Invoke(1, "message", "set", "menu.play", "--expected", opened, "--text", "New"), "E-PROTECTED");
        }

        private static string SourceRequest(JsonObject expected, JsonObject changes)
        {
            var request = new JsonObject { ["expected"] = expected.DeepClone(), ["changes"] = changes };
            return request.ToJsonString();
        }

        [Test]
        public void Set_InputPipe_CreatesThenUpdatesTheEntireContractAndRejectsReplay()
        {
            var create = new JsonObject
            {
                ["text"] = "Hello {$name}",
                ["args"] = JsonNode.Parse("""{"name":{"type":"string"}}"""),
                ["desc"] = "Greeting",
                ["tier"] = "commerce"
            };
            var added = InvokeWithInput(0, create.ToJsonString(), "message", "add", "menu.hello", "--input", "-");
            var expected = added["operation"]!["source"]!.AsObject();
            var changes = new JsonObject
            {
                ["text"] = "--draft\n你好，{$player}",
                ["args"] = JsonNode.Parse("""{"player":{"type":"string","examples":["A","B"]}}"""),
                ["desc"] = "Line 1\n补足と説明"
            };
            var input = SourceRequest(expected, changes);
            var saved = InvokeWithInput(0, input, "message", "set", "menu.hello", "--input", "-");
            var source = saved["operation"]!["source"]!;
            Assert.That(source["tier"]!.ToString(), Is.EqualTo("commerce"));
            Assert.That(source["message"]!["id"]!.ToString(), Is.EqualTo(expected["message"]!["id"]!.ToString()));
            Assert.That(source["message"]!["text"]!.ToString(), Is.EqualTo(changes["text"]!.ToString()));
            Assert.That(JsonNode.DeepEquals(source["message"]!["args"], changes["args"]), Is.True);
            Assert.That(JsonNode.DeepEquals(source, GetSource("menu.hello")), Is.True);
            Diagnostic(InvokeWithInput(1, input, "message", "set", "menu.hello", "--input", "-"), "E-CONFLICT");
            Diagnostic(InvokeWithInput(1, create.ToJsonString(), "message", "add", "menu.hello", "--input", "-"), "E-KEY-DUP");
        }

        [Test]
        public void Set_ExpectedPipe_HandlesFlagLikeTextAndDescriptions()
        {
            var opened = Invoke(0, "message", "get", "menu.play").ToJsonString();
            var report = InvokeWithInput(0, opened, "message", "set", "menu.play", "--expected", "-", "--text=--sample", "--desc=--guide");
            var message = report["operation"]!["source"]!["message"]!;
            Assert.That(message["text"]!.ToString(), Is.EqualTo("--sample"));
            Assert.That(message["desc"]!.ToString(), Is.EqualTo("--guide"));
        }

        [Test]
        public void Set_NoChangeOrMixedOptions_RefusesTheRequest()
        {
            var before = File.ReadAllBytes(Path.Combine(_project, JapaneseMenu));
            Diagnostic(Invoke(2, "message", "set", "menu.play"), "E-USAGE");
            Diagnostic(Invoke(2, "message", "set", "menu.play", "--expected", OpenSource("menu.play")), "E-USAGE");
            Diagnostic(InvokeWithInput(2, "{}", "message", "set", "menu.play", "--input", "-"), "E-USAGE");
            Diagnostic(InvokeWithInput(2, "{}", "message", "set", "menu.play", "--input", "-", "--text", "new"), "E-USAGE");
            Diagnostic(InvokeWithInput(2, "{}", "message", "add", "menu.new", "--input", "-", "--desc", "new"), "E-USAGE");
            Assert.That(File.ReadAllBytes(Path.Combine(_project, JapaneseMenu)), Is.EqualTo(before));
            Assert.That(Directory.Exists(Path.Combine(_project, ".loc")), Is.False);
        }

        [TestCase("id")]
        [TestCase("tier")]
        [TestCase("current")]
        [TestCase("candidate")]
        [TestCase("sourceLocale")]
        [TestCase("file")]
        public void Set_DisallowedField_CannotChangeIdentityPolicyOrTranslation(string field)
        {
            var before = File.ReadAllBytes(Path.Combine(_project, JapaneseMenu));
            var input = SourceRequest(GetSource("menu.play"), new JsonObject { [field] = "forbidden", ["text"] = "changed" });
            Diagnostic(InvokeWithInput(1, input, "message", "set", "menu.play", "--input", "-"), "E-SCHEMA");
            Assert.That(File.ReadAllBytes(Path.Combine(_project, JapaneseMenu)), Is.EqualTo(before));
        }

        [Test]
        public void Set_MalformedOrDuplicateJson_FailsBeforeWriting()
        {
            var before = File.ReadAllBytes(Path.Combine(_project, JapaneseMenu));
            var request = SourceRequest(GetSource("menu.play"), new JsonObject { ["text"] = "test" });
            var duplicate = request.Replace("\"text\":\"test\"", "\"text\":\"first\",\"text\":\"last\"");
            Assert.That(duplicate, Is.Not.EqualTo(request));
            Diagnostic(InvokeWithInput(1, duplicate, "message", "set", "menu.play", "--input", "-"), "E-SCHEMA");
            Diagnostic(InvokeWithInput(1, "{", "message", "set", "menu.play", "--input", "-"), "E-SCHEMA");
            Diagnostic(InvokeWithInput(2, """{"text":"New","id":"forged"}""", "message", "add", "menu.new", "--input", "-"), "E-USAGE");
            Assert.That(File.ReadAllBytes(Path.Combine(_project, JapaneseMenu)), Is.EqualTo(before));
        }

        [TestCase("add", "menu.new")]
        [TestCase("set", "menu.play")]
        public void SourceInput_InvalidJson_ReportsTheDecodedLineAndUtf8ByteColumn(string action, string key)
        {
            const string Line = "  \"日本\": ";
            var invalid = "{\n\n" + Line + "]\n}";
            var result = InvokeWithInput(1, invalid, "message", action, key, "--input", "-");
            var error = Diagnostic(result, "E-SCHEMA");
            Assert.That(error["line"]!.GetValue<int>(), Is.EqualTo(3));
            Assert.That(error["column"]!.GetValue<int>(), Is.EqualTo(13));
            Assert.That(Directory.Exists(Path.Combine(_project, ".loc")), Is.False);
        }

        [Test]
        public void Set_BlankEnumSymbol_RejectsTheDefinitionWithoutWriting()
        {
            var opened = OpenSource("menu.play");
            var before = File.ReadAllBytes(Path.Combine(_project, JapaneseMenu));
            var result = Invoke(1, "message", "set", "menu.play", "--expected", opened, "--text", "{$kind}",
                "--args", """{"kind":{"type":"enum","values":["red","　 "]}}""");
            Diagnostic(result, "E-SCHEMA");
            Assert.That(File.ReadAllBytes(Path.Combine(_project, JapaneseMenu)), Is.EqualTo(before));
            Assert.That(Directory.Exists(Path.Combine(_project, ".loc")), Is.False);
        }
    }
}
