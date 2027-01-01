using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Locc.Tooling;
using NUnit.Framework;

namespace Locc.Tests
{
    public partial class ProjectTests
    {
        private static readonly XNamespace s_sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

        [Test]
        public void ExportSelection_UnorderedUuids_ContainsOnlySelectedRowsInKeyOrder()
        {
            var selected = new[] { Guid.Parse(MultiId), Guid.Parse(Buy) };
            var bytes = WorkbookExchange.ExportSelection(_project, "en", selected);
            using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            using var sheet = archive.GetEntry("xl/worksheets/sheet1.xml")!.Open();
            var rows = XDocument.Load(sheet).Descendants(s_sheet + "row").Skip(1).ToArray();
            Assert.That(rows.Select(row => SheetCell(row, 'A').Value), Is.EqualTo(new[] { "shop.buy_confirm", "test.multi_select" }));
            Assert.That(rows.Select(row => SheetCell(row, 'J').Value), Is.EqualTo(new[] { Buy, MultiId }));
            Assert.That(WorkbookExchange.ExportSelection(_project, "en", selected.Reverse().ToArray()), Is.EqualTo(bytes));
        }

        [Test]
        public void ExportSelection_InvalidScope_NeverFallsBackToProjectExport()
        {
            var id = Guid.Parse(Buy);
            Assert.That(() => WorkbookExchange.ExportSelection(_project, "en", Array.Empty<Guid>()), Throws.TypeOf<ProjectError>());
            Assert.That(() => WorkbookExchange.ExportSelection(_project, "en", new[] { id, id }),
                Throws.TypeOf<ProjectError>().With.Property("Code").EqualTo("E-ID-DUP"));
            Assert.That(() => WorkbookExchange.ExportSelection(_project, "en", new[] { id, Guid.NewGuid() }),
                Throws.TypeOf<ProjectError>().With.Property("Code").EqualTo("E-REF-MISSING"));
            Assert.That(() => WorkbookExchange.ExportSelection(_project, "ja", new[] { id }),
                Throws.TypeOf<ProjectError>().With.Property("Code").EqualTo("E-SOURCE-LOCALE"));
            Assert.That(() => WorkbookExchange.ExportSelection(_project, "en", new Guid[20001]),
                Throws.TypeOf<ProjectError>().With.Property("Code").EqualTo("E-LIMIT"));
        }

        [TestCase(System.Xml.NewLineHandling.Entitize)]
        [TestCase(System.Xml.NewLineHandling.None)]
        public void ImportWorkbook_PlainTextAndDryRun_PreservesApprovedCurrentAndWritesOnlyDraftCandidate(
            System.Xml.NewLineHandling newLines)
        {
            OnlyMenu();
            var store = new ProjectStore(_project);
            store.Approve(store.Capture("menu.play", "en"), "editor");
            var approved = Current(ReadFile(MenuFile));
            const string Text = "=1+1 <ß> 🥬 e\u0301 \n  & \t\r\n ";
            var book = EditSheet(WorkbookExchange.Export(_project, "en"), sheet =>
            {
                var row = SheetRow(sheet, "menu.play");
                Assert.That(SheetCell(row, 'C').Value, Is.EqualTo("Play"));
                SetCell(row, 'C', Text);
            }, newLines);
            var preview = WorkbookExchange.Import(_project, "en", book, "Ada", dryRun: true);
            Assert.That(preview.Changed, Is.EqualTo(1));
            Assert.That(Entry(ReadFile(MenuFile))["candidate"], Is.Null);
            var report = WorkbookExchange.Import(_project, "en", book, "Ada");
            Assert.That(report.Diagnostics, Is.Empty);
            Assert.That(report.Changed, Is.EqualTo(1));
            var file = ReadFile(MenuFile);
            Assert.That(JsonNode.DeepEquals(Current(file), approved), Is.True);
            var candidate = Entry(file)["candidate"]!;
            Assert.That(candidate["text"]!.ToString(), Is.EqualTo(Text));
            Assert.That(candidate["origin"]!.ToString(), Is.EqualTo("human:Ada"));
            Assert.That(candidate["state"]!.ToString(), Is.EqualTo("draft"));
            var retry = WorkbookExchange.Import(_project, "en", book, "Ada");
            Assert.That(retry.Success, Is.True);
            Assert.That(retry.Unchanged, Is.EqualTo(1));
        }

        [Test]
        public void ImportWorkbook_MultipleAiCorrections_MergesHistoryAndResumesAfterOneShard()
        {
            var store = new ProjectStore(_project);
            Change(MenuFile, file => Entry(file).Remove("current"));
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "Go", "ai:translator");
            store.ApplyMachineDraft(store.Capture("test.literal", "en"), "Money", "ai:translator");
            var before = File.ReadAllBytes(Path.Combine(_project, MenuFile));
            var history = Path.Combine(_project, "memory/en.jsonl");
            var book = EditSheet(WorkbookExchange.Export(_project, "en"), sheet =>
            {
                SetCell(SheetRow(sheet, "menu.play"), 'C', "Start");
                SetCell(SheetRow(sheet, "test.literal"), 'C', "Coins");
            });
            Assert.That(WorkbookExchange.Import(_project, "en", book, "Ada", dryRun: true).Changed, Is.EqualTo(2));
            Assert.That(File.Exists(history), Is.False);
            Assert.That(File.ReadAllBytes(Path.Combine(_project, MenuFile)), Is.EqualTo(before));
            Assert.That(WorkbookExchange.Import(_project, "en", book, "Ada").Changed, Is.EqualTo(2));
            var events = File.ReadAllLines(history).Select(line => JsonNode.Parse(line)!).ToArray();
            Assert.That(events.Select(item => item["kind"]!.ToString()), Is.EqualTo(new[] { "corrected", "corrected" }));
            Assert.That(events.Select(item => item["slot"]!.ToString()), Is.EqualTo(new[] { "current", "candidate" }));
            Assert.That(events.Select(item => item["aiText"]!.ToString()), Is.EqualTo(new[] { "Go", "Money" }));
            Assert.That(events.Select(item => item["text"]!.ToString()), Is.EqualTo(new[] { "Start", "Coins" }));
            var recorded = File.ReadAllBytes(history);
            File.WriteAllBytes(Path.Combine(_project, MenuFile), before);
            var resumed = WorkbookExchange.Import(_project, "en", book, "Ada");
            Assert.That(resumed.Diagnostics, Is.Empty);
            Assert.That(resumed.Changed, Is.EqualTo(1));
            Assert.That(resumed.Unchanged, Is.EqualTo(4));
            Assert.That(File.ReadAllBytes(history), Is.EqualTo(recorded));
            Assert.That(store.Capture("menu.play", "en").Current, Is.EqualTo("Start"));
            Assert.That(store.Capture("test.literal", "en").Candidate, Is.EqualTo("Coins"));
        }

        [Test]
        public void ImportWorkbook_InvalidMissingRow_DoesNotCreateAnEmptyEntryInSharedShard()
        {
            File.Delete(Path.Combine(_project, EnglishShop));
            var book = EditSheet(WorkbookExchange.Export(_project, "en"), sheet =>
            {
                SetCell(SheetRow(sheet, "shop.buy_confirm"), 'C', "{#game:icon name=confirm/} Order {$count}");
                SetCell(SheetRow(sheet, "shop.purchase_success"), 'C', "Bad {");
            });
            var result = WorkbookExchange.Import(_project, "en", book, "Ada");
            Assert.That(result.Changed, Is.EqualTo(1));
            Assert.That(result.Diagnostics.Single().Code, Is.EqualTo("E-SYNTAX"));
            Assert.That(ReadFile(EnglishShop)["entries"]!.AsObject().Select(pair => pair.Key), Is.EqualTo(new[] { Buy }));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ImportWorkbook_CombinedShardExceedsLimit_RejectsBatchBeforeWriting(bool dryRun)
        {
            OnlyMenu();
            Change("messages/menu.json", file =>
            {
                for (var i = 0; i < 130; i++)
                {
                    file["messages"]![$"item{i}"] = new JsonObject { ["id"] = Guid.NewGuid().ToString(), ["text"] = "開始" };
                }
            });
            var text = new string('x', 32500);
            var book = EditSheet(WorkbookExchange.Export(_project, "en"), sheet =>
            {
                foreach (var row in sheet.Descendants(s_sheet + "row").Skip(1))
                {
                    SetCell(row, 'C', text);
                }
            });
            var report = WorkbookExchange.Import(_project, "en", book, "Ada", dryRun);
            Assert.That(report.Changed, Is.Zero);
            Assert.That(report.Diagnostics.Single().Code, Is.EqualTo("E-LIMIT"));
            Assert.That(ReadFile(MenuFile)["entries"]!.AsObject().Count, Is.EqualTo(1));
        }

        [Test]
        public void ExportWorkbook_UneditedMultilineAndBlankCells_LeavesEverySlotUntouched()
        {
            var store = new ProjectStore(_project);
            const string Original = "=分解 e\u0301 \n \t  \r\n";
            store.SaveDraft(store.Capture("menu.play", "en"), Original, "editor");
            var book = WorkbookExchange.Export(_project, "en");
            var untouched = WorkbookExchange.Import(_project, "en", book, "Ada");
            Assert.That(untouched.Diagnostics, Is.Empty);
            Assert.That(untouched.Unchanged, Is.EqualTo(5));
            var cleared = EditSheet(book, sheet =>
            {
                Assert.That(sheet.Descendants(s_sheet + "f"), Is.Empty);
                Assert.That(SheetCell(SheetRow(sheet, "shop.buy_confirm"), 'E').Value, Does.Contain("$count"));
                var cell = SheetCell(SheetRow(sheet, "menu.play"), 'C');
                Assert.That(cell.Value, Is.EqualTo(Original));
                cell.Remove();
            });
            Assert.That(WorkbookExchange.Import(_project, "en", cleared, "Ada").Unchanged, Is.EqualTo(5));
            Assert.That(store.Capture("menu.play", "en").Candidate, Is.Null);
        }

        [Test]
        public void ImportWorkbook_MissingTranslationAndMovedUuid_ResumesFromCompletedRows()
        {
            File.Delete(Path.Combine(_project, MenuFile));
            var book = EditSheet(WorkbookExchange.Export(_project, "en"), sheet =>
            {
                var row = SheetRow(sheet, "menu.play");
                SetCell(row, 'C', "Start");
                row.Remove();
                row.SetAttributeValue("r", 10);
                foreach (var cell in row.Elements(s_sheet + "c"))
                {
                    cell.SetAttributeValue("r", cell.Attribute("r")!.Value[0] + "10");
                }
                sheet.Descendants(s_sheet + "sheetData").Single().Add(row);
                SetCell(SheetRow(sheet, "test.literal"), 'C', "Coins");
            });
            var store = new ProjectStore(_project);
            store.Move("menu.play", "startup.begin");
            var partial = EditSheet(book, sheet => SheetRow(sheet, "test.literal").Remove());
            Assert.That(WorkbookExchange.Import(_project, "en", partial, "Ada").Changed, Is.EqualTo(1));
            var report = WorkbookExchange.Import(_project, "en", book, "Ada");
            Assert.That(report.Diagnostics, Is.Empty);
            Assert.That(report.Changed, Is.EqualTo(1));
            Assert.That(report.Unchanged, Is.EqualTo(4));
            var first = store.Capture("startup.begin", "en");
            Assert.That(first.Current, Is.EqualTo("Start"));
            Assert.That(first.Candidate, Is.Null);
            Assert.That(store.Capture("test.literal", "en").Candidate, Is.EqualTo("Coins"));
        }

        [Test]
        public void ImportWorkbook_DuplicateAndUnknownUuid_RejectsBothDuplicatesAndAppliesIndependentRow()
        {
            var book = EditSheet(WorkbookExchange.Export(_project, "en"), sheet =>
            {
                SetCell(SheetRow(sheet, "menu.play"), 'C', "Start");
                SetCell(SheetRow(sheet, "test.literal"), 'J', TestCatalog.Id.ToUpperInvariant());
                SetCell(SheetRow(sheet, "test.multi_select"), 'J', Guid.NewGuid().ToString());
                SetCell(SheetRow(sheet, "shop.buy_confirm"), 'C', "{#game:icon name=confirm/} Order {$count}");
            });
            var report = WorkbookExchange.Import(_project, "en", book, "Ada");
            Assert.That(report.Success, Is.False);
            Assert.That(report.Changed, Is.EqualTo(1));
            Assert.That(report.Diagnostics.Select(d => d.Code), Is.EquivalentTo(new[] { "E-ID-DUP", "E-ID-DUP", "E-REF-MISSING" }));
            Assert.That(Entry(ReadFile(MenuFile))["candidate"], Is.Null);
        }

        [TestCase("revision")]
        [TestCase("context")]
        [TestCase("current")]
        [TestCase("candidate")]
        [TestCase("metadata")]
        [TestCase("approval")]
        public void ImportWorkbook_StaleOriginals_ReportsConflictWithoutWriting(string change)
        {
            OnlyMenu();
            var store = new ProjectStore(_project);
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "Review", "ai:model");
            var book = EditSheet(WorkbookExchange.Export(_project, "en"), sheet =>
            {
                var row = SheetRow(sheet, "menu.play");
                SetCell(row, 'C', "Start");
                if (change == "metadata")
                {
                    SetCell(row, 'K', "0000000000000000");
                }
            });
            if (change == "revision")
            {
                Change("messages/menu.json", file => file["messages"]!["play"]!["semanticVersion"] = 1);
            }
            if (change == "context")
            {
                Change("messages/menu.json", file => file["messages"]!["play"]!["limits"] = new JsonObject { ["maxLines"] = 1 });
            }
            if (change == "approval")
            {
                store.Approve(store.Capture("menu.play", "en"), "reviewer");
            }
            if (change is "current" or "candidate")
            {
                Change(MenuFile, file => Entry(file)[change]!["issues"] = new JsonArray());
            }
            var before = File.ReadAllBytes(Path.Combine(_project, MenuFile));
            var report = WorkbookExchange.Import(_project, "en", book, "Ada");
            Assert.That(report.Diagnostics.Single().Code, Is.EqualTo("E-CONFLICT"));
            Assert.That(report.Changed, Is.Zero);
            Assert.That(File.ReadAllBytes(Path.Combine(_project, MenuFile)), Is.EqualTo(before));
        }

        [Test]
        public void ImportWorkbook_ProtectedCandidate_RequiresHumanDecision()
        {
            OnlyMenu();
            var store = new ProjectStore(_project);
            store.SaveDraft(store.Capture("menu.play", "en"), "My proposal", "editor", "candidate");
            var book = EditSheet(WorkbookExchange.Export(_project, "en"), sheet =>
                SetCell(SheetRow(sheet, "menu.play"), 'C', "Another proposal"));
            var report = WorkbookExchange.Import(_project, "en", book, "Ada");
            Assert.That(report.Diagnostics.Single().Code, Is.EqualTo("E-PROTECTED"));
            Assert.That(store.Capture("menu.play", "en").Candidate, Is.EqualTo("My proposal"));
        }

        [TestCase("bad {", "E-SYNTAX")]
        [TestCase("{$bad}", "E-ARG-UNKNOWN")]
        [TestCase("{1 :number}", "E-UNSUPPORTED-FEATURE")]
        public void ImportWorkbook_InvalidMf2_UsesStoreValidation(string text, string code)
        {
            var book = EditSheet(WorkbookExchange.Export(_project, "en"), sheet =>
                SetCell(SheetRow(sheet, "menu.play"), 'C', text));
            var report = WorkbookExchange.Import(_project, "en", book, "Ada");
            Assert.That(report.Diagnostics.Single().Code, Is.EqualTo(code));
            Assert.That(Entry(ReadFile(MenuFile))["candidate"], Is.Null);
        }

        [Test]
        public void ImportWorkbook_RichSharedStrings_DecodesEscapesOnceAndIgnoresPhoneticHints()
        {
            var report = WorkbookExchange.Import(_project, "en", SharedStringsBook("internal"), "Ada");
            Assert.That(report.Diagnostics, Is.Empty);
            Assert.That(Entry(ReadFile(MenuFile))["candidate"]!["text"]!.ToString(),
                Is.EqualTo(" = 遊ぶ\r\n_x000D_"));
        }

        [TestCase("missing")]
        [TestCase("external")]
        [TestCase("duplicate")]
        [TestCase("wrongPath")]
        [TestCase("wrongType")]
        public void ImportWorkbook_InvalidSharedStringsRelationship_RejectsUnboundData(string relationship)
        {
            var report = WorkbookExchange.Import(_project, "en", SharedStringsBook(relationship), "Ada");
            Assert.That(report.Diagnostics.Single().Code, Is.EqualTo("E-XLSX"));
            Assert.That(Entry(ReadFile(MenuFile))["candidate"], Is.Null);
        }

        private byte[] SharedStringsBook(string relationship)
        {
            var book = EditSheet(WorkbookExchange.Export(_project, "en"), sheet =>
            {
                var cell = SheetCell(SheetRow(sheet, "menu.play"), 'C');
                cell.SetAttributeValue("t", "s");
                cell.ReplaceNodes(new XElement(s_sheet + "v", "0"));
            });
            using var stream = new MemoryStream();
            stream.Write(book);
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Update, true))
            {
                XNamespace types = "http://schemas.openxmlformats.org/package/2006/content-types";
                const string ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sharedStrings+xml";
                using (var part = archive.GetEntry("[Content_Types].xml")!.Open())
                {
                    var doc = XElement.Load(part);
                    doc.Add(new XElement(types + "Override", new XAttribute("PartName", "/xl/sharedStrings.xml"),
                        new XAttribute("ContentType", relationship == "wrongType" ? "application/xml" : ContentType)));
                    part.SetLength(0);
                    doc.Save(part);
                }
                if (relationship != "missing")
                {
                    XNamespace links = "http://schemas.openxmlformats.org/package/2006/relationships";
                    const string Type = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/sharedStrings";
                    using var part = archive.GetEntry("xl/_rels/workbook.xml.rels")!.Open();
                    var doc = XElement.Load(part);
                    var link = new XElement(links + "Relationship", new XAttribute("Id", "rId4"), new XAttribute("Type", Type),
                        new XAttribute("Target", relationship == "wrongPath" ? "other.xml" : "sharedStrings.xml"));
                    if (relationship == "external")
                    {
                        link.SetAttributeValue("TargetMode", "External");
                    }
                    doc.Add(link);
                    if (relationship == "duplicate")
                    {
                        var duplicate = new XElement(link);
                        duplicate.SetAttributeValue("Id", "rId5");
                        doc.Add(duplicate);
                    }
                    part.SetLength(0);
                    doc.Save(part);
                }
                using var strings = archive.CreateEntry("xl/sharedStrings.xml").Open();
                var shared = new XElement(s_sheet + "sst", new XElement(s_sheet + "si",
                    new XElement(s_sheet + "r", new XElement(s_sheet + "t", " = ")),
                    new XElement(s_sheet + "r", new XElement(s_sheet + "t", "遊ぶ_x000D_\n_x005F_x000D_")),
                    new XElement(s_sheet + "rPh", new XElement(s_sheet + "t", "あそぶ"))));
                using var writer = System.Xml.XmlWriter.Create(strings, new System.Xml.XmlWriterSettings
                {
                    NewLineHandling = System.Xml.NewLineHandling.None
                });
                shared.Save(writer);
            }
            return stream.ToArray();
        }

        [Test]
        public void ImportWorkbook_InlineLiteralEscapes_RoundTripsAndDecodesOnlyOnce()
        {
            OnlyMenu();
            var store = new ProjectStore(_project);
            store.SaveDraft(store.Capture("menu.play", "en"), "Literal _x000D_ _x005F_ _x0041_", "author");
            var original = WorkbookExchange.Export(_project, "en");
            var book = EditSheet(original, sheet =>
            {
                var row = SheetRow(sheet, "menu.play");
                Assert.That(SheetCell(row, 'C').Value, Is.EqualTo("Literal _x005F_x000D_ _x005F_x005F_ _x005F_x0041_"));
                SetCell(row, 'C', "Line one_x000d_\nLine two _x005F_x000D_");
            });
            Assert.That(WorkbookExchange.Import(_project, "en", original, "Ada").Unchanged, Is.EqualTo(1));
            var report = WorkbookExchange.Import(_project, "en", book, "Ada");
            Assert.That(report.Diagnostics, Is.Empty);
            Assert.That(store.Capture("menu.play", "en").Candidate, Is.EqualTo("Line one\r\nLine two _x000D_"));
        }

        [TestCase("protectedCurrent")]
        [TestCase("protectedCandidate")]
        [TestCase("unchanged")]
        public void ImportWorkbook_ExternalEditResemblesRetry_ReportsConflict(string scenario)
        {
            OnlyMenu();
            var store = new ProjectStore(_project);
            if (scenario == "protectedCandidate")
            {
                store.SaveDraft(store.Capture("menu.play", "en"), "Keep", "reviewer", "candidate");
            }
            var text = scenario == "unchanged" ? "Play" : "Start";
            var book = EditSheet(WorkbookExchange.Export(_project, "en"), sheet =>
                SetCell(SheetRow(sheet, "menu.play"), 'C', text));
            var slot = scenario == "protectedCurrent" ? "current" : "candidate";
            store.SaveDraft(store.Capture("menu.play", "en"), text, "Ada", slot);
            var report = WorkbookExchange.Import(_project, "en", book, "Ada");
            Assert.That(report.Diagnostics.Single().Code, Is.EqualTo("E-CONFLICT"));
            Assert.That(report.Unchanged, Is.Zero);
        }

        [TestCase("formula")]
        [TestCase("numeric")]
        [TestCase("ambiguous")]
        [TestCase("broken")]
        [TestCase("large")]
        public void ImportWorkbook_UnsupportedOrMalformedInput_RejectsWithoutWriting(string scenario)
        {
            OnlyMenu();
            var book = EditSheet(WorkbookExchange.Export(_project, "en"), sheet =>
            {
                var cell = SheetCell(SheetRow(sheet, "menu.play"), 'C');
                cell.SetAttributeValue("t", "n");
                cell.ReplaceNodes(new XElement(s_sheet + "v", "42"));
                if (scenario == "formula")
                {
                    cell.SetAttributeValue("t", "str");
                    cell.AddFirst(new XElement(s_sheet + "f", "A1"));
                }
                if (scenario == "ambiguous")
                {
                    cell.SetAttributeValue("t", "str");
                    cell.AddAfterSelf(new XElement(cell));
                }
            });
            if (scenario == "broken")
            {
                book = book[..100];
            }
            if (scenario == "large")
            {
                book = new byte[WorkbookExchange.MaxWorkbookBytes + 1];
            }
            var report = WorkbookExchange.Import(_project, "en", book, "Ada");
            Assert.That(report.Diagnostics.Single().Code, Is.EqualTo(scenario == "large" ? "E-LIMIT" : "E-XLSX"));
            Assert.That(Entry(ReadFile(MenuFile))["candidate"], Is.Null);
        }

        [Test]
        public void ImportWorkbook_MachineCurrent_SavesProtectedDraftForHumanReview()
        {
            OnlyMenu();
            var store = new ProjectStore(_project);
            Change(MenuFile, file => Entry(file).Remove("current"));
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "Try", "ai:model");
            var book = EditSheet(WorkbookExchange.Export(_project, "en"), sheet =>
                SetCell(SheetRow(sheet, "menu.play"), 'C', "Begin"));
            var result = WorkbookExchange.Import(_project, "en", book, "Ada");
            Assert.That(result.Changed, Is.EqualTo(1));
            Assert.That(Current(ReadFile(MenuFile))["state"]!.ToString(), Is.EqualTo("draft"));
            store.ApplyMachineDraft(store.Capture("menu.play", "en"), "Other", "ai:model");
            var edit = store.Capture("menu.play", "en");
            Assert.That(edit.Current, Is.EqualTo("Begin"));
            Assert.That(edit.Candidate, Is.EqualTo("Other"));
            Assert.That(WorkbookExchange.Import(_project, "en", book, "Ada").Diagnostics.Single().Code, Is.EqualTo("E-CONFLICT"));
        }

        [TestCase("reference")]
        [TestCase("snapshot")]
        [TestCase("authority")]
        [TestCase("richText")]
        public void ImportWorkbook_MalformedData_ReportsRowAndAppliesIndependentTranslation(string problem)
        {
            var book = EditSheet(WorkbookExchange.Export(_project, "en"), sheet =>
            {
                var row = SheetRow(sheet, "menu.play");
                SetCell(row, 'C', "Start");
                SetCell(SheetRow(sheet, "test.literal"), 'C', "Coins");
                if (problem == "snapshot")
                {
                    SetCell(row, 'L', "{");
                }
                if (problem == "authority")
                {
                    var snapshot = JsonNode.Parse(SheetCell(row, 'L').Value)!;
                    snapshot["current"]!["state"] = "approved";
                    SetCell(row, 'L', snapshot.ToJsonString());
                }
                if (problem == "reference")
                {
                    SetCell(row, 'I', "de");
                }
                if (problem == "richText")
                {
                    SheetCell(row, 'C').Element(s_sheet + "is")!.Add(new XElement(s_sheet + "unknown", "one"));
                }
            });
            var report = WorkbookExchange.Import(_project, "en", book, "Ada");
            Assert.That(report.Diagnostics.Single().Id, Is.EqualTo(TestCatalog.Id));
            Assert.That(report.Changed, Is.EqualTo(1));
            Assert.That(Entry(ReadFile(MenuFile))["candidate"], Is.Null);
            Assert.That(Current(ReadFile(MenuFile))["state"]!.ToString(), Is.EqualTo("draft"));
        }

        [TestCase("external")]
        [TestCase("doctype")]
        [TestCase("oversize")]
        public void ImportWorkbook_InvalidPackage_RejectsBeforeSavingAnyRow(string problem)
        {
            var book = EditSheet(WorkbookExchange.Export(_project, "en"), sheet =>
                SetCell(SheetRow(sheet, "menu.play"), 'C', "Begin"));
            using var stream = new MemoryStream();
            stream.Write(book);
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Update, true))
            {
                if (problem == "oversize")
                {
                    using var large = archive.CreateEntry("large.xml").Open();
                    var chunk = new byte[1024 * 1024];
                    for (var i = 0; i < 64; i++)
                    {
                        large.Write(chunk);
                    }
                }
                else
                {
                    using var part = archive.GetEntry("xl/_rels/workbook.xml.rels")!.Open();
                    var doc = XDocument.Load(part);
                    part.SetLength(0);
                    if (problem == "external")
                    {
                        var link = doc.Root!.Elements().First();
                        link.SetAttributeValue("TargetMode", "External");
                        link.SetAttributeValue("Target", "file:///workbook.xml");
                    }
                    else
                    {
                        doc.AddFirst(new XDocumentType("Relationships", null, null, null));
                    }
                    doc.Save(part);
                }
            }
            var report = WorkbookExchange.Import(_project, "en", stream.ToArray(), "Ada");
            Assert.That(report.Diagnostics.Single().Code, Is.EqualTo(problem == "oversize" ? "E-LIMIT" : "E-XLSX"));
            Assert.That(Entry(ReadFile(MenuFile))["candidate"], Is.Null);
        }

        private static void SetCell(XElement row, char column, string value)
        {
            SheetCell(row, column).Descendants(s_sheet + "t").Single().Value = value;
        }

        private static XElement SheetCell(XElement row, char column)
        {
            return row.Elements(s_sheet + "c").Single(cell => cell.Attribute("r")!.Value[0] == column);
        }

        private static XElement SheetRow(XDocument sheet, string key)
        {
            return sheet.Descendants(s_sheet + "row").Single(row => SheetCell(row, 'A').Value == key);
        }

        private static byte[] EditSheet(byte[] bytes, Action<XDocument> edit,
            System.Xml.NewLineHandling newLines = System.Xml.NewLineHandling.Entitize)
        {
            using var stream = new MemoryStream();
            stream.Write(bytes);
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Update, true))
            {
                using var part = archive.GetEntry("xl/worksheets/sheet1.xml")!.Open();
                var sheet = XDocument.Load(part, LoadOptions.PreserveWhitespace);
                edit(sheet);
                part.SetLength(0);
                using var writer = System.Xml.XmlWriter.Create(part, new System.Xml.XmlWriterSettings
                {
                    NewLineHandling = newLines
                });
                sheet.Save(writer);
            }
            return stream.ToArray();
        }
    }
}
