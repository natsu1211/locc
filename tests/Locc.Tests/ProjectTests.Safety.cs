using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Locc.Tooling;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        [TestCase("issues")]
        [TestCase("waive")]
        public void Release_InvalidIssueOrWaiverShape_RejectsEvenWithValidTextSeal(string field)
        {
            OnlyMenu();
            SetState("approved");
            Change(MenuFile, file => Current(file)[field] = field == "issues"
                ? JsonNode.Parse("""[{"code":"note","message":"note","severity":"info","by":42}]""")
                : JsonNode.Parse("""[{"code":"W-SPACE","reason":"reviewed","content":"invalid"}]"""));
            Diagnostic(Run(1, profile: "release"), "E-SCHEMA");
        }

        [Test]
        public void SetSource_BadSyntax_LocatesTheDecodedSource()
        {
            var report = Invoke(1, "message", "set", "menu.play", "--text", "line\n{", "--dry-run");
            var diagnostic = Diagnostic(report, "E-SYNTAX");
            Assert.That(diagnostic["line"]!.GetValue<int>(), Is.EqualTo(2));
            Assert.That(diagnostic["file"]!.ToString(), Is.EqualTo(JapaneseMenu));
            Assert.That(diagnostic["key"]!.ToString(), Is.EqualTo("menu.play"));
            Assert.That(diagnostic["id"]!.ToString(), Is.EqualTo(TestCatalog.Id));
            Assert.That(diagnostic["locale"]!.ToString(), Is.EqualTo("ja"));
        }

        [Test]
        public void Edit_StrictTerm_ChecksRenderedLiteralAndSignInsteadOfOperandSpelling()
        {
            OnlyMenu();
            Invoke(0, "message", "set", "menu.play", "--text", "R-1");
            WriteJson("glossary.json", JsonNode.Parse("""
                {"schemaVersion":1,"terms":[{"source":"R-1","locale":"en","policy":"do-not-translate","strict":true}]}
                """)!);
            var result = Invoke(1, "translation", "edit", "menu.play", "--text", "R{-1 :integer signDisplay=never}", "--locale", "en", "--by", "tester");
            Diagnostic(result, "E-TERM-STRICT");
            Invoke(0, "translation", "edit", "menu.play", "--text", "R{-1 :integer}", "--locale", "en", "--by", "tester");
        }

        [Test]
        public void Check_LayoutBudget_IncludesLiteralGroupingAndPadding()
        {
            OnlyMenu();
            Change(JapaneseMenu, doc => doc["messages"]!["play"]!["limits"] = new JsonObject { ["maxChars"] = 5 });
            Change(MenuFile, doc => Current(doc)["text"] = "{1 :integer minimumIntegerDigits=5}");
            Diagnostic(Run(0), "W-LENGTH");
        }

        [Test]
        public void Move_TransientCopyExceedsFileCount_RefusesBeforeWriting()
        {
            OnlyMenu();
            var original = File.ReadAllBytes(Path.Combine(_project, JapaneseMenu));
            const string Empty = """{"schemaVersion":1,"namespace":"unused","locale":"en","entries":{}}""";
            for (var i = 0; i < 4093; i++)
            {
                File.WriteAllText(Path.Combine(_project, "translations/en", "empty-" + i + ".json"), Empty);
            }
            Diagnostic(Invoke(1, "message", "move", "menu.play", "title.start", "--dry-run"), "E-LIMIT");
            Assert.That(File.Exists(Path.Combine(_project, JapaneseTitle)), Is.False);
            Assert.That(File.ReadAllBytes(Path.Combine(_project, JapaneseMenu)), Is.EqualTo(original));
        }

        [TestCase("set-source")]
        [TestCase("add")]
        [TestCase("edit")]
        [TestCase("machine")]
        public void Write_InvalidUtf16_NeverSilentlyReplacesTextOrSealsIt(string operation)
        {
            var store = new ProjectStore(_project);
            var broken = "invalid\ud800value";
            var original = File.ReadAllBytes(Path.Combine(_project, JapaneseMenu));
            var entry = File.ReadAllBytes(Path.Combine(_project, MenuFile));
            var target = store.Capture("menu.play", "en");
            var error = Assert.Throws<ProjectError>(() =>
            {
                _ = operation switch
                {
                    "set-source" => SetSource(store, "menu.play", broken),
                    "add" => store.Add("menu.new", broken),
                    "edit" => store.SaveDraft(target, broken, "human"),
                    _ => store.ApplyMachineDraft(target, broken, "ai:translator")
                };
            });
            Assert.That(error!.Code, Is.EqualTo("E-SYNTAX"));
            Assert.That(File.ReadAllBytes(Path.Combine(_project, JapaneseMenu)), Is.EqualTo(original));
            Assert.That(File.ReadAllBytes(Path.Combine(_project, MenuFile)), Is.EqualTo(entry));
        }

        [Test]
        public void Build_PreReleaseOutput_IsNotOverwritten()
        {
            Run(0, "build", output: _output);
            var catalogs = Path.Combine(_output, "catalogs");
            foreach (var entry in Directory.GetFileSystemEntries(_output).Where(entry => entry != catalogs))
            {
                if (Directory.Exists(entry))
                {
                    Directory.Delete(entry, true);
                    continue;
                }
                File.Delete(entry);
            }
            var manifest = new JsonObject
            {
                ["generator"] = "locc/dev/1",
                ["sha256"] = new JsonObject { ["en"] = Hash(Catalog("en")), ["ja"] = Hash(Catalog("ja")) }
            };
            File.WriteAllText(Path.Combine(_output, "build-manifest.json"),
                manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" }) + "\n");
            var before = Directory.GetFiles(_output, "*", SearchOption.AllDirectories).ToDictionary(file => file, Hash);
            Diagnostic(Run(3, "build", output: _output), "E-OUTPUT");
            Assert.That(Directory.GetFiles(_output, "*", SearchOption.AllDirectories).ToDictionary(file => file, Hash), Is.EqualTo(before));
        }

        [Test]
        public void Build_UnicodeAliasOfProjectRoot_CannotOverwriteEmptyTranslationTree()
        {
            if (!OperatingSystem.IsMacOS())
            {
                Assert.Ignore("The fixture requires the normalization-insensitive macOS filesystem.");
            }
            _project = Path.Combine(_root, "caf\u00e9");
            Invoke(0, "project", "init", "--source", "ja");
            Invoke(0, "message", "add", "menu.play", "--text", "Play");
            var output = Path.Combine(_root, "cafe\u0301/translations");
            Diagnostic(Run(3, "build", "dev", output), "E-OUTPUT");
            Assert.That(Directory.GetFileSystemEntries(Path.Combine(_project, "translations")), Is.Empty);
            Run(0);
        }

        [Test]
        public void SetSource_MissingTextBeforeDryRun_DoesNotWriteAnything()
        {
            var before = File.ReadAllBytes(Path.Combine(_project, JapaneseMenu));
            Diagnostic(Invoke(2, "message", "set", "menu.play", "--text", "--dry-run"), "E-USAGE");
            Assert.That(File.ReadAllBytes(Path.Combine(_project, JapaneseMenu)), Is.EqualTo(before));
            Assert.That(Directory.Exists(Path.Combine(_project, ".loc")), Is.False);
        }

        [TestCase("--dry-run")]
        [TestCase("--project")]
        [TestCase("--literal=42")]
        [TestCase("")]
        public void SetSource_ExplicitInlineText_AllowsFlagLikeContent(string text)
        {
            Invoke(0, "message", "set", "menu.play", "--text=" + text);
            Assert.That(ReadFile(JapaneseMenu)["messages"]!["play"]!["text"]!.GetValue<string>(), Is.EqualTo(text));
        }

        [TestCase("id")]
        [TestCase("sourceLocale")]
        [TestCase("messages")]
        public void Move_IncompleteRawFiles_ReportJsonInsteadOfCrashing(string field)
        {
            if (field == "id")
            {
                Change(JapaneseMenu, file => file["messages"]!["play"]!.AsObject().Remove("id"));
            }
            else if (field == "sourceLocale")
            {
                Change("loc.json", file => file.Remove("sourceLocale"));
            }
            else
            {
                Change("messages/shop.json", file => file.Remove("messages"));
            }
            var before = File.ReadAllBytes(Path.Combine(_project, JapaneseMenu));
            Diagnostic(Invoke(1, "message", "move", "menu.play", "shop.start", "--dry-run"), "E-SCHEMA");
            Assert.That(File.ReadAllBytes(Path.Combine(_project, JapaneseMenu)), Is.EqualTo(before));
        }

        [TestCase("inputs")]
        [TestCase("cldr")]
        [TestCase("extraField")]
        public void Publish_TamperedManifest_RefusesToReplacePreviousOutput(string field)
        {
            Run(0, "build", output: _output);
            var path = Path.Combine(_output, "build-manifest.json");
            var manifest = OutputJson("build-manifest.json").AsObject();
            if (field == "inputs")
            {
                manifest.Remove(field);
            }
            else
            {
                manifest[field] = "modified";
            }
            var modified = manifest.ToJsonString();
            File.WriteAllText(path, modified);
            Diagnostic(Run(3, "build", output: _output), "E-OUTPUT");
            Assert.That(File.ReadAllText(path), Is.EqualTo(modified));
        }

        [Test]
        public void Release_ChangedEnumDomain_InvalidatesSelectorBeforeApproval()
        {
            OnlyMenu();
            Change(JapaneseMenu, file =>
            {
                var record = file["messages"]!["play"]!;
                record["text"] = "{$kind}";
                record["args"] = JsonNode.Parse("""{"kind":{"type":"enum","values":["red","blue"]}}""");
            });
            Invoke(0, "translation", "edit", "menu.play", "--locale", "en", "--by", "tester",
                "--text", ".input {$kind :string} .match $kind red {{Red}} * {{Blue}}");
            Invoke(0, "translation", "approve", "menu.play", "--locale", "en", "--by", "tester");
            Run(0, profile: "release");
            Change(JapaneseMenu, file => file["messages"]!["play"]!["args"]!["kind"]!["values"] = new JsonArray("black", "white"));
            var failed = Run(1, profile: "release");
            Diagnostic(failed, "E-ARG-USAGE");
            Assert.That(failed.ToJsonString(), Does.Not.Contain("W-CTX"));
            Diagnostic(Run(0), "W-FALLBACK");
        }
    }
}
