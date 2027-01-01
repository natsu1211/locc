using System;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Locc.Tooling;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        private JsonObject ImportFile(string json, int exit = 0, params string[] options)
        {
            var file = Path.Combine(_root, "converted data.json");
            File.WriteAllText(file, json, new UTF8Encoding(true));
            return Invoke(exit, ["import", "--format", "json", "--input", file, .. options]);
        }

        [Test]
        public void JsonImport_EmptyProject_AddsSourceIdsOnceAndRetainsDefinitions()
        {
            _project = Path.Combine(_root, "empty");
            Invoke(0, "project", "init", "--source", "ja", "--targets", "en");
            const string Input = """
                {"schemaVersion":1,"namespace":"menu","messages":{
                    "start":{"id":"0199c02b-9d67-49d5-83a2-c854eea276fb","text":"開始","desc":"Title screen"},
                    "greet":{"text":"こんにちは {$name}","args":{"name":{"type":"string"}}}
                }}
                """;
            var preview = ImportFile(Input, 0, "--dry-run")["exchange"]!;
            Assert.That(preview["changed"]!.GetValue<int>(), Is.EqualTo(2));
            Assert.That(preview["namespace"]!.ToString(), Is.EqualTo("menu"));
            var path = Path.Combine(_project, JapaneseMenu);
            Assert.That(File.Exists(path), Is.False);
            ImportFile(Input);
            var messages = ReadFile(JapaneseMenu)["messages"]!;
            Assert.That(messages["start"]!["id"]!.ToString(), Is.EqualTo("0199c02b-9d67-49d5-83a2-c854eea276fb"));
            Assert.That(messages["start"]!["desc"]!.ToString(), Is.EqualTo("Title screen"));
            Assert.That(Guid.Parse(messages["greet"]!["id"]!.ToString()), Is.Not.EqualTo(Guid.Empty));
            Assert.That(messages["greet"]!["args"]!["name"]!["type"]!.ToString(), Is.EqualTo("string"));
            var before = Hash(path);
            var retry = ImportFile(Input)["exchange"]!;
            Assert.That(retry["changed"]!.GetValue<int>(), Is.Zero);
            Assert.That(retry["unchanged"]!.GetValue<int>(), Is.EqualTo(2));
            Assert.That(Hash(path), Is.EqualTo(before));
            Run(0);
        }

        [Test]
        public void JsonImport_OriginalFiles_RestoresTextCandidateAndCommentWithoutApproval()
        {
            OnlyMenu();
            SetState("approved");
            var store = new ProjectStore(_project);
            store.SaveDraft(store.Capture("menu.play", "en"), "Go", "person", "candidate", comment: "Confirm with UI");
            var original = File.ReadAllText(Path.Combine(_project, JapaneseMenu));
            var translation = File.ReadAllText(Path.Combine(_project, MenuFile));
            File.Delete(Path.Combine(_project, JapaneseMenu));
            File.Delete(Path.Combine(_project, MenuFile));
            ImportFile(original);
            var plan = ImportFile(translation, 0, "--dry-run")["exchange"]!;
            Assert.That(plan["locale"]!.ToString(), Is.EqualTo("en"));
            Assert.That(plan["changed"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(File.Exists(Path.Combine(_project, MenuFile)), Is.False);
            ImportFile(translation, 0, "--by", "Ada");
            var entry = Entry(ReadFile(MenuFile));
            Assert.That(entry["current"]!["text"]!.ToString(), Is.EqualTo("Play"));
            Assert.That(entry["candidate"]!["text"]!.ToString(), Is.EqualTo("Go"));
            Assert.That(entry["comment"]!.ToString(), Is.EqualTo("Confirm with UI"));
            foreach (var slot in new[] { "current", "candidate" })
            {
                Assert.That(entry[slot]!["state"]!.ToString(), Is.EqualTo("draft"));
                Assert.That(entry[slot]!["origin"]!.ToString(), Is.EqualTo("human:Ada"));
                Assert.That(entry[slot]!["seal"], Is.Null);
                Assert.That(entry[slot]!["by"], Is.Null);
            }
            Assert.That(ImportFile(translation)["exchange"]!["unchanged"]!.GetValue<int>(), Is.EqualTo(1));
            Diagnostic(Run(1, profile: "release"), "E-REQUIRED-LOCALE");
        }

        [Test]
        public void JsonImport_ScriptTranslation_ComputesRevisionAndContextFromTheCurrentSource()
        {
            var previous = Current(ReadFile(MenuFile));
            File.Delete(Path.Combine(_project, MenuFile));
            const string Translation = """
                {"schemaVersion":1,"namespace":"menu","locale":"en","entries":{
                    "0b149d61-9bd6-47ac-aef1-d00200678041":{"key":"menu.play","current":{"text":"  Start\n "}}
                }}
                """;
            ImportFile(Translation);
            var saved = Current(ReadFile(MenuFile));
            Assert.That(saved["text"]!.ToString(), Is.EqualTo("  Start\n "));
            Assert.That(saved["source"]!.ToString(), Is.EqualTo("開始"));
            Assert.That(saved["rev"]!.ToString(), Is.EqualTo(previous["rev"]!.ToString()));
            Assert.That(saved["ctx"]!.ToString(), Is.EqualTo(previous["ctx"]!.ToString()));
            Assert.That(saved["origin"]!.ToString(), Is.EqualTo("human:local"));
        }

        [TestCase("""{"next":{"text":"OK"},"play":{"text":"Changed"}}""", "E-CONFLICT")]
        [TestCase("""{"next":{"text":"OK"},"broken":{"text":"{"}}""", "E-SYNTAX")]
        [TestCase("""{"next":{"id":"0b149d61-9bd6-47ac-aef1-d00200678041","text":"OK"}}""", "E-ID-DUP")]
        [TestCase("""{"next":{"text":"OK","unexpected":true}}""", "E-SCHEMA")]
        [TestCase("""{"next":{"text":"OK","text":"other"}}""", "E-SCHEMA")]
        public void JsonImport_InvalidSourceBatch_LeavesEveryMessageAlone(string messages, string code)
        {
            var path = Path.Combine(_project, JapaneseMenu);
            var before = Hash(path);
            Diagnostic(ImportFile("""{"schemaVersion":1,"namespace":"menu","messages":""" + messages + "}", 1), code);
            Assert.That(Hash(path), Is.EqualTo(before));
        }

        [Test]
        public void JsonImport_SplitNamespace_RecognizesExistingKeysOutsideTheFirstShard()
        {
            OnlyMenu();
            var other = Path.Combine(_project, "messages/menu.part.json");
            File.WriteAllText(other, """
                {"schemaVersion":1,"namespace":"menu","messages":{
                    "exit":{"id":"11e8fea1-607e-4c5b-a34f-a4919dbf8fba","text":"終了"}
                }}
                """);
            var before = Hash(other);
            var report = ImportFile("""
                {"schemaVersion":1,"namespace":"menu","messages":{
                    "play":{"text":"開始"},"exit":{"text":"終了"},"next":{"text":"次へ"}
                }}
                """)["exchange"]!;
            Assert.That(report["changed"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(report["unchanged"]!.GetValue<int>(), Is.EqualTo(2));
            Assert.That(Hash(other), Is.EqualTo(before));
            Assert.That(ReadFile(JapaneseMenu)["messages"]!["exit"], Is.Null);
        }

        [Test]
        public async Task Studio_JsonImport_BadUnicode_ReturnsAnInputDiagnostic()
        {
            using var app = LaunchStudio();
            var bytes = """{"schemaVersion":1,"namespace":"menu","messages":{"exit":{"text":"\uD800"}}}"""u8.ToArray();
            var response = await UploadImport(app, bytes, expected: HttpStatusCode.UnprocessableEntity);
            Assert.That(response["diagnostic"]!["code"]!.ToString(), Is.EqualTo("E-SCHEMA"));
            Assert.That(ReadFile(JapaneseMenu)["messages"]!["exit"], Is.Null);
        }

        [Test]
        public void JsonImport_GeneratedNamespace_RejectsExternalEdits()
        {
            Change(JapaneseMenu, shard => shard["generated"] = true);
            var input = """{"schemaVersion":1,"namespace":"menu","messages":{"exit":{"text":"終了"}}}""";
            Diagnostic(ImportFile(input, 1), "E-PROTECTED");
            Assert.That(ReadFile(JapaneseMenu)["messages"]!["exit"], Is.Null);
        }

        [Test]
        public void JsonImport_ChangedTextOrComment_PreservesTheExistingApprovalAndNotes()
        {
            OnlyMenu();
            SetState("approved");
            Change(MenuFile, shard => Entry(shard)["comment"] = "Keep");
            var original = Hash(Path.Combine(_project, MenuFile));
            var incoming = ReadFile(MenuFile);
            Entry(incoming)["comment"] = "Replace";
            Diagnostic(ImportFile(incoming.ToJsonString(), 1), "E-CONFLICT");
            Entry(incoming).Remove("comment");
            Current(incoming)["text"] = "Replace";
            Diagnostic(ImportFile(incoming.ToJsonString(), 1), "E-CONFLICT");
            Assert.That(Hash(Path.Combine(_project, MenuFile)), Is.EqualTo(original));
        }

        [TestCase("source", "other", "E-CONFLICT")]
        [TestCase("rev", "9999999999999999", "E-CONFLICT")]
        [TestCase("ctx", "9999999999999999", "E-CONFLICT")]
        [TestCase("text", "Broken {", "E-SYNTAX")]
        [TestCase("extra", "unknown", "E-SCHEMA")]
        public void JsonImport_StaleOrInvalidTranslation_LeavesMissingSlotEmpty(string field, string value, string code)
        {
            var input = ReadFile(MenuFile);
            Current(input)[field] = value;
            File.Delete(Path.Combine(_project, MenuFile));
            Diagnostic(ImportFile(input.ToJsonString(), 1), code);
            Assert.That(File.Exists(Path.Combine(_project, MenuFile)), Is.False);
        }

        [Test]
        public void JsonImport_MismatchedTargetOrIdentity_RejectsTheFile()
        {
            var input = ReadFile(MenuFile);
            File.Delete(Path.Combine(_project, MenuFile));
            input["locale"] = "ja";
            Diagnostic(ImportFile(input.ToJsonString(), 1), "E-SOURCE-LOCALE");
            input["locale"] = "en";
            Entry(input)["key"] = "menu.another";
            Diagnostic(ImportFile(input.ToJsonString(), 1), "E-CONFLICT");
            var entries = input["entries"]!.AsObject();
            entries["816d9372-d91c-42bd-a3a9-ce74d7306253"] = Entry(input).DeepClone();
            entries.Remove(TestCatalog.Id);
            Diagnostic(ImportFile(input.ToJsonString(), 1), "E-REF-MISSING");
            Assert.That(File.Exists(Path.Combine(_project, MenuFile)), Is.False);
        }

        [Test]
        public void JsonImport_UnexpectedInputs_RejectsUnrecognizedDocumentsAndOversizedData()
        {
            var config = File.ReadAllText(Path.Combine(_project, "loc.json"));
            Diagnostic(ImportFile(config, 1), "E-SCHEMA");
            Diagnostic(ImportFile("""{"schemaVersion":1,"namespace":"../other","messages":{"x":{"text":"X"}}}""", 1), "E-SCHEMA");
            Diagnostic(ImportFile("""{"schemaVersion":1,"namespace":"test","messages":{},"entries":{}}""", 1), "E-SCHEMA");
            Diagnostic(ImportFile(new string(' ', 4 * 1024 * 1024 + 1), 1), "E-LIMIT");
            Assert.That(File.ReadAllText(Path.Combine(_project, "loc.json")), Is.EqualTo(config));
        }
    }
}
