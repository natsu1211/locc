using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Locc.Tooling;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        [Test]
        public void JsonExport_OneFile_PreservesOriginalBytesAndNeverReplacesOutput()
        {
            var output = Path.Combine(_root, "menu copy.json");
            var source = Path.Combine(_project, MenuFile);
            Change(MenuFile, data =>
            {
                Entry(data)["comment"] = "要确认\n第二行";
                Entry(data)["candidate"] = Current(data).DeepClone();
                Entry(data)["candidate"]!["text"] = "Start";
            });
            File.WriteAllText(source, " \r\n" + File.ReadAllText(source) + "\r\n", new UTF8Encoding(true));
            var expected = File.ReadAllBytes(source);
            Invoke(0, "export", "--format", "json", "--file", MenuFile, "--out", output, "--dry-run");
            Assert.That(File.Exists(output), Is.False);
            Invoke(0, "export", "--format", "json", "--file", MenuFile, "--out", output);
            Assert.That(File.ReadAllBytes(output), Is.EqualTo(expected));
            Assert.That(File.ReadAllBytes(source), Is.EqualTo(expected));
            Diagnostic(Invoke(3, "export", "--format", "json", "--file", "loc.json", "--out", output), "E-OUTPUT");
            Assert.That(File.ReadAllBytes(output), Is.EqualTo(expected));
        }

        [Test]
        public void JsonExport_AllFiles_ReopensWithOnlyAuthoringJsonAndOriginalPaths()
        {
            OnlyMenu();
            var archive = Path.Combine(_root, "project.zip");
            Directory.CreateDirectory(Path.Combine(_project, "messages/sub"));
            File.Move(Path.Combine(_project, "messages/menu.json"), Path.Combine(_project, "messages/sub/菜单.json"));
            Directory.CreateDirectory(Path.Combine(_project, "context"));
            File.WriteAllText(Path.Combine(_project, "context/characters.json"), """{"schemaVersion":1,"characters":{}}""");
            File.WriteAllText(Path.Combine(_project, "glossary.json"), """{"schemaVersion":1,"terms":[]}""");
            Change("loc.json", config => config["locales"]!.AsArray().Add("de"));
            Directory.CreateDirectory(Path.Combine(_project, "translations/de"));
            File.WriteAllText(Path.Combine(_project, "translations/de/menu.json"),
                """{"schemaVersion":1,"locale":"de","namespace":"menu","entries":{}}""");
            foreach (var file in new[] { "providers.json", "context/notes.json", ".loc/run.json", "generated/index.json",
                "messages/draft.txt", "memory/en.jsonl" })
            {
                var path = Path.Combine(_project, file);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "private");
            }
            Invoke(0, "export", "--format", "json", "--out", archive);
            var second = Path.Combine(_root, "another.zip");
            Invoke(0, "export", "--format", "json", "--out", second);
            Assert.That(Hash(second), Is.EqualTo(Hash(archive)));
            using var zip = ZipFile.OpenRead(archive);
            var files = new[] { "loc.json", "messages/sub/菜单.json", MenuFile, "translations/de/menu.json",
                "context/characters.json", "glossary.json" };
            Assert.That(zip.Entries.Select(entry => entry.FullName), Is.EquivalentTo(files));
            zip.ExtractToDirectory(_output);
            foreach (var file in files)
            {
                Assert.That(Hash(Path.Combine(_output, file)), Is.EqualTo(Hash(Path.Combine(_project, file))), file);
            }
            Assert.That(ProjectCompiler.Compile(_output, "dev").Success, Is.True);
        }

        [Test]
        public void JsonExport_EmptyProject_PreservesRequiredMessageDirectory()
        {
            Directory.Delete(Path.Combine(_project, "translations"), true);
            Directory.Delete(Path.Combine(_project, "messages"), true);
            Directory.CreateDirectory(Path.Combine(_project, "messages"));
            var archive = Path.Combine(_root, "empty.zip");
            Invoke(0, "export", "--format", "json", "--out", archive);
            ZipFile.ExtractToDirectory(archive, _output);
            Assert.That(new ReviewWorkspace(_output).Page()["total"]!.GetValue<int>(), Is.Zero);
        }

        [TestCase("messages/copy.json")]
        [TestCase("translations/en/copy.json")]
        [TestCase("glossary.json")]
        public void JsonExport_NewFileInsideAuthoringInputs_RefusesToChangeTheProject(string relative)
        {
            var output = Path.Combine(_project, relative);
            Diagnostic(Invoke(3, "export", "--format", "json", "--file", MenuFile, "--out", output), "E-OUTPUT");
            Assert.That(File.Exists(output), Is.False);
        }

        [Test]
        public void JsonExport_InvalidSelection_NeverWidensToTheEntireProject()
        {
            var output = Path.Combine(_root, "result.zip");
            Diagnostic(Invoke(1, "export", "--format", "json", "--file", "../loc.json", "--out", output), "E-REF-MISSING");
            Diagnostic(Invoke(2, "export", "--format", "json", "--locale", "en", "--out", output), "E-USAGE");
            Diagnostic(Invoke(2, "export", "--format", "json", "--namespace", "menu", "--out", output), "E-USAGE");
            Diagnostic(Invoke(2, "export", "--format", "json", "--out", output + ".json"), "E-USAGE");
            Assert.That(File.Exists(output), Is.False);
            Assert.That(File.Exists(output + ".json"), Is.False);
        }

        [Test]
        [Platform(Exclude = "Win")]
        public void JsonExport_UnsafeArchiveName_DoesNotWriteAnAmbiguousEntry()
        {
            File.Move(Path.Combine(_project, "messages/menu.json"), Path.Combine(_project, @"messages/..\..\outside.json"));
            var output = Path.Combine(_root, "files.zip");
            Diagnostic(Invoke(1, "export", "--format", "json", "--out", output), "E-PATH");
            Assert.That(File.Exists(output), Is.False);
        }

        [Test]
        public void ExchangeCli_ExportedWorkbook_PreservesOriginalSlotsAndRemainsReadable()
        {
            var file = Path.Combine(_root, "translation sheet.xlsx");
            var original = Hash(Path.Combine(_project, MenuFile));
            Invoke(0, "export", "--locale", "en", "--format", "xlsx", "--out", file, "--dry-run");
            Assert.That(File.Exists(file), Is.False);
            Invoke(0, "export", "--locale", "en", "--format", "xlsx", "--out", file);
            using (var zip = ZipFile.OpenRead(file))
            {
                Assert.That(zip.GetEntry("xl/workbook.xml"), Is.Not.Null);
                using var instructions = zip.GetEntry("xl/worksheets/sheet2.xml")!.Open();
                var guide = XDocument.Load(instructions).Root!.Value;
                Assert.That(guide, Does.Contain("Translations").And.Contain("column C").And.Contain("Studio"));
                Assert.That(guide, Does.Not.Contain("import JSON only"));
            }
            var bytes = Hash(file);
            Diagnostic(Invoke(3, "export", "--locale", "en", "--format", "xlsx", "--out", file), "E-OUTPUT");
            Assert.That(Hash(file), Is.EqualTo(bytes));
            var result = Invoke(0, "import", "--format", "xlsx", "--input", file)["exchange"]!;
            Assert.That(result["locale"]!.ToString(), Is.EqualTo("en"));
            Assert.That(result["changed"]!.GetValue<int>(), Is.Zero);
            Assert.That(result["unchanged"]!.GetValue<int>(), Is.EqualTo(5));
            Assert.That(Hash(Path.Combine(_project, MenuFile)), Is.EqualTo(original));
        }

        [Test]
        public void ExchangeCli_ScopedWorkbook_ExportsOnlyMatchingMessages()
        {
            var output = Path.Combine(_root, "shop.xlsx");
            Invoke(0, "export", "--format", "xlsx", "--out", output, "--locale", "en", "--namespace", "shop");
            var result = Invoke(0, "import", "--format", "xlsx", "--input", output, "--locale", "en", "--by", "Ada");
            Assert.That(result["exchange"]!["unchanged"]!.GetValue<int>(), Is.EqualTo(2));
            Diagnostic(Invoke(1, "export", "--format", "xlsx", "--out", output + ".other", "--locale", "en",
                "--namespace", "unknown"), "E-REF-MISSING");
        }

        [Test]
        public void ExchangeCli_EmptyWorkbook_HasNoTranslationsToApply()
        {
            var output = Path.Combine(_root, "empty.xlsx");
            Invoke(0, "export", "--format", "xlsx", "--locale", "ja", "--out", output);
            var report = Invoke(0, "import", "--format", "xlsx", "--input", output)["exchange"]!;
            Assert.That(report["changed"]!.GetValue<int>(), Is.Zero);
            Assert.That(report["unchanged"]!.GetValue<int>(), Is.Zero);
            Assert.That(report["locale"], Is.Null);
        }

        [Test]
        public void ExchangeCli_WorkbookImport_PreviewsChangesAndProtectsExistingWork()
        {
            var file = Path.Combine(_root, "renamed.xlsx");
            var menu = Path.Combine(_project, MenuFile);
            var missing = Path.Combine(_project, "translations/en/test.json");
            File.Delete(missing);
            Invoke(0, "export", "--locale", "en", "--format", "xlsx", "--out", file);
            File.WriteAllBytes(file, EditSheet(File.ReadAllBytes(file), sheet =>
            {
                SetCell(SheetRow(sheet, "menu.play"), 'C', "Start");
                SetCell(SheetRow(sheet, "test.literal"), 'C', "Coins");
            }));
            var before = Hash(menu);
            var preview = Invoke(0, "import", "--format", "xlsx", "--input", file, "--dry-run")["exchange"]!;
            Assert.That(preview["locale"]!.ToString(), Is.EqualTo("en"));
            Assert.That(preview["changed"]!.GetValue<int>(), Is.EqualTo(2));
            Assert.That(preview["unchanged"]!.GetValue<int>(), Is.EqualTo(3));
            Assert.That(preview["candidates"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(preview["keys"]![0]!.ToString(), Is.EqualTo("menu.play"));
            Assert.That(Hash(menu), Is.EqualTo(before));
            Assert.That(File.Exists(missing), Is.False);
            var saved = Invoke(0, "import", "--format", "xlsx", "--input", file, "--by", "Ada", "--locale", "en");
            Assert.That(saved["exchange"]!["changed"]!.GetValue<int>(), Is.EqualTo(2));
            var entry = Entry(ReadFile(MenuFile));
            Assert.That(entry["current"]!["text"]!.ToString(), Is.EqualTo("Play"));
            Assert.That(entry["candidate"]!["text"]!.ToString(), Is.EqualTo("Start"));
            Assert.That(entry["candidate"]!["origin"]!.ToString(), Is.EqualTo("human:Ada"));
            var translation = ReadFile("translations/en/test.json")["entries"]!.AsObject().Single().Value!["current"]!;
            Assert.That(translation["text"]!.ToString(), Is.EqualTo("Coins"));
            Assert.That(translation["state"]!.ToString(), Is.EqualTo("draft"));
            var retry = Invoke(0, "import", "--format", "xlsx", "--input", file, "--by", "Ada");
            Assert.That(retry["exchange"]!["changed"]!.GetValue<int>(), Is.Zero);
        }

        [Test]
        public void ExchangeCli_WorkbookWithOneConflict_ReportsRowAndWritesIndependentTranslation()
        {
            var book = EditSheet(WorkbookExchange.Export(_project, "en"), sheet =>
            {
                SetCell(SheetRow(sheet, "menu.play"), 'C', "Begin");
                SetCell(SheetRow(sheet, "test.literal"), 'C', "Coins");
            });
            var file = Path.Combine(_root, "edited.xlsx");
            File.WriteAllBytes(file, book);
            Change(MenuFile, data => Current(data)["text"] = "Local change");
            var result = Invoke(1, "import", "--format", "xlsx", "--input", file);
            Assert.That(Diagnostic(result, "E-CONFLICT")["message"]!.ToString(), Does.Contain("Row 2"));
            Assert.That(result["exchange"]!["changed"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(Current(ReadFile(MenuFile))["text"]!.ToString(), Is.EqualTo("Local change"));
            Assert.That(Entry(ReadFile(MenuFile))["candidate"], Is.Null);
            Assert.That(File.ReadAllText(Path.Combine(_project, "translations/en/test.json")), Does.Contain("Coins"));
        }

        [TestCase("header", "E-XLSX")]
        [TestCase("mixed", "E-XLSX")]
        [TestCase("broken", "E-XLSX")]
        [TestCase("large", "E-LIMIT")]
        public void ExchangeCli_UnsupportedWorkbook_RejectsBeforeAnyWrite(string scenario, string code)
        {
            var output = Path.Combine(_root, "wrong.xlsx");
            var bytes = EditSheet(WorkbookExchange.Export(_project, "en"), sheet =>
            {
                SetCell(SheetRow(sheet, "menu.play"), 'C', "Changed");
                if (scenario == "header")
                {
                    SetCell(SheetRow(sheet, "Key"), 'L', "custom");
                }
                if (scenario == "mixed")
                {
                    SetCell(SheetRow(sheet, "test.literal"), 'I', "de");
                }
            });
            File.WriteAllBytes(output, scenario switch
            {
                "broken" => bytes[..32],
                "large" => new byte[WorkbookExchange.MaxWorkbookBytes + 1],
                _ => bytes
            });
            var before = Hash(Path.Combine(_project, MenuFile));
            Diagnostic(Invoke(1, "import", "--format", "xlsx", "--input", output), code);
            Assert.That(Hash(Path.Combine(_project, MenuFile)), Is.EqualTo(before));
        }

        [Test]
        public void ExchangeCli_WrongWorkbookLocale_RejectsTheTranslation()
        {
            OnlyMenu();
            var file = Path.Combine(_root, "retargeted.xlsx");
            var edited = EditSheet(WorkbookExchange.Export(_project, "en"), sheet =>
                SetCell(SheetRow(sheet, "menu.play"), 'C', "Start"));
            File.WriteAllBytes(file, edited);
            Diagnostic(Invoke(1, "import", "--format", "xlsx", "--input", file, "--locale", "ja"), "E-CONFLICT");
            Assert.That(Entry(ReadFile(MenuFile))["candidate"], Is.Null);
            Diagnostic(Invoke(2, "import", "--format", "json", "--input", file, "--locale", "en"), "E-USAGE");
        }

        [TestCase("xls")]
        [TestCase("csv")]
        public void ExchangeCli_UnsupportedImport_RejectsTheFormatBeforeReadingInput(string format)
        {
            var file = Path.Combine(_root, "translation.xlsx");
            File.WriteAllBytes(file, WorkbookExchange.Export(_project, "en"));
            Diagnostic(Invoke(2, "import", "--format", format, "--locale", "en", "--input", file, "--by", "person"),
                "E-USAGE");
            Diagnostic(Invoke(2, "import", "--format", format, "--input", file), "E-USAGE");
        }
    }
}
