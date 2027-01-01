using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Locc.Tooling
{
    internal static class XlsxReader
    {
        internal const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        internal const int MaxExpandedBytes = 64 * 1024 * 1024;
        internal const int MaxCell = 32767;
        internal const int MaxRows = 20000;

        private const string Links = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

        private static readonly XNamespace s_main = Main;

        internal static List<WorkbookRow> Read(ReadOnlyMemory<byte> bytes)
        {
            Limit(bytes.Length <= WorkbookExchange.MaxWorkbookBytes);
            try
            {
                using var stream = new MemoryStream(bytes.ToArray(), false);
                using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
                var remaining = MaxExpandedBytes;
                var parts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                Limit(zip.Entries.Count <= 256);
                foreach (var part in zip.Entries)
                {
                    Limit(part.Length >= 0 && part.Length <= remaining);
                    remaining -= (int)part.Length;
                    Require(parts.Add(part.FullName), "Duplicate ZIP part.");
                }
                var name = TranslationSheet(zip, out var hasStrings);
                var shared = new List<string>();
                if (hasStrings)
                {
                    var table = Part(zip, "xl/sharedStrings.xml");
                    Require(table.Name == s_main + "sst", "Expected a shared strings table.");
                    foreach (var item in table.Elements(s_main + "si"))
                    {
                        Limit(shared.Count < (MaxRows + 1) * WorkbookRow.Headers.Length);
                        shared.Add(RichText(item));
                    }
                }
                return ReadRows(Part(zip, name), shared);
            }
            catch (Exception error) when (error is InvalidDataException or XmlException or NotSupportedException or EndOfStreamException)
            {
                throw new ProjectError("E-XLSX", "Invalid or unsupported XLSX package.");
            }
        }

        private static string TranslationSheet(ZipArchive zip, out bool hasStrings)
        {
            XNamespace types = "http://schemas.openxmlformats.org/package/2006/content-types";
            var parts = Part(zip, "[Content_Types].xml").Elements(types + "Override").ToArray();
            Require(parts.Any(part =>
                (string?)part.Attribute("PartName") == "/xl/workbook.xml" && (string?)part.Attribute("ContentType") ==
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"), "Expected an XLSX workbook.");
            var sheets = Part(zip, "xl/workbook.xml").Elements(s_main + "sheets").Elements(s_main + "sheet")
                .Where(sheet => (string?)sheet.Attribute("name") == "Translations").ToArray();
            Require(sheets.Length == 1, "Expected one Translations sheet.");
            var id = (string?)sheets[0].Attribute(XName.Get("id", Links));
            XNamespace rels = "http://schemas.openxmlformats.org/package/2006/relationships";
            var relationships = Part(zip, "xl/_rels/workbook.xml.rels").Elements(rels + "Relationship").ToArray();
            hasStrings = HasSharedStrings(zip, relationships, parts);
            var links = relationships.Where(link => (string?)link.Attribute("Id") == id).ToArray();
            Require(id != null && links.Length == 1 && (string?)links[0].Attribute("Type") == Links + "/worksheet" &&
                (string?)links[0].Attribute("TargetMode") is null or "Internal", "Expected an internal worksheet.");
            var target = (string?)links[0].Attribute("Target") ?? "";
            var path = target.StartsWith('/') ? target[1..] : "xl/" + target;
            Require(path.StartsWith("xl/worksheets/", StringComparison.Ordinal) && path.EndsWith(".xml", StringComparison.Ordinal)
                && !path.Contains("..") && !path.Contains('\\'), "Unsupported worksheet location.");
            return path;
        }

        private static bool HasSharedStrings(ZipArchive zip, XElement[] relationships, XElement[] parts)
        {
            var links = relationships.Where(link => (string?)link.Attribute("Type") == Links + "/sharedStrings").ToArray();
            if (links.Length == 0)
            {
                Require(zip.GetEntry("xl/sharedStrings.xml") == null, "Missing shared strings relationship.");
                return false;
            }
            var id = (string?)links[0].Attribute("Id");
            Require(links.Length == 1 && !string.IsNullOrEmpty(id) &&
                relationships.Count(link => (string?)link.Attribute("Id") == id) == 1 &&
                (string?)links[0].Attribute("TargetMode") is null or "Internal" &&
                (string?)links[0].Attribute("Target") is "sharedStrings.xml" or "/xl/sharedStrings.xml",
                "Expected one internal shared strings relationship.");
            var types = parts.Where(part => (string?)part.Attribute("PartName") == "/xl/sharedStrings.xml").ToArray();
            Require(types.Length == 1 && (string?)types[0].Attribute("ContentType") ==
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sharedStrings+xml", "Invalid shared strings part.");
            return true;
        }

        private static XElement Part(ZipArchive zip, string name)
        {
            var part = zip.GetEntry(name) ?? throw new ProjectError("E-XLSX", "Missing workbook part.");
            using var input = part.Open();
            var data = new byte[(int)part.Length];
            input.ReadExactly(data);
            Require(input.ReadByte() == -1, "Inconsistent ZIP part length.");
            using var stream = new MemoryStream(data, false);
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            // Bound tiny nested tags before materializing XML. ZIP byte limits alone do not bound the tree.
            using (var reader = XmlReader.Create(stream, settings))
            {
                var nodes = 0;
                while (reader.Read())
                {
                    nodes += 1 + reader.AttributeCount;
                    Limit(nodes <= 3000000 && reader.Depth <= 32 && reader.AttributeCount <= 128);
                }
            }
            stream.Position = 0;
            // Some spreadsheet writers emit literal CRLF in text nodes. MF2 distinguishes it from LF.
            using var xml = new XmlTextReader(stream)
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                Normalization = false
            };
            return XElement.Load(xml, LoadOptions.PreserveWhitespace);
        }

        private static List<WorkbookRow> ReadRows(XElement sheet, List<string> shared)
        {
            var data = sheet.Elements(s_main + "sheetData").ToArray();
            Require(sheet.Name == s_main + "worksheet" && data.Length == 1, "Expected worksheet data.");
            var rows = new List<WorkbookRow>();
            var seen = new HashSet<int>();
            var remaining = MaxExpandedBytes;
            foreach (var row in data[0].Elements(s_main + "row"))
            {
                Limit(seen.Count <= MaxRows);
                var number = Index(row.Attribute("r")?.Value);
                Require(number is >= 1 and <= 1048576 && seen.Add(number), "Missing or duplicate row number.");
                var cells = new string[WorkbookRow.Headers.Length];
                ProjectError? problem = null;
                foreach (var cell in row.Elements(s_main + "c"))
                {
                    var address = (string?)cell.Attribute("r") ?? "";
                    Require(address.Length >= 2 && Index(address[1..]) == number, "Invalid cell address.");
                    var column = address[0] - 'A';
                    Require(column >= 0 && column < cells.Length && cells[column] == null, "Unexpected or duplicate column.");
                    try
                    {
                        cells[column] = Cell(cell, shared);
                        remaining -= cells[column].Length;
                        Limit(remaining >= 0);
                    }
                    catch (ProjectError error) when (error.Code == "E-XLSX")
                    {
                        problem ??= error;
                        cells[column] = "";
                    }
                }
                for (var i = 0; i < cells.Length; i++)
                {
                    cells[i] ??= "";
                }
                if (number == 1)
                {
                    Require(problem == null && cells.SequenceEqual(WorkbookRow.Headers), "Expected locc v1 headers.");
                }
                else if (problem != null || cells.Any(cell => cell.Length != 0))
                {
                    rows.Add(new WorkbookRow(number, cells) { Problem = problem });
                }
            }
            Require(seen.Contains(1), "Missing header row.");
            return rows;
        }

        private static string Cell(XElement cell, List<string> shared)
        {
            Require(!cell.Elements(s_main + "f").Any(), "Use plain text instead of formulas.");
            var inline = cell.Element(s_main + "is");
            var value = cell.Element(s_main + "v");
            Require(cell.Elements().Count() <= 1 && value?.HasElements != true, "Ambiguous workbook cell.");
            if (inline == null && value == null)
            {
                Require(!cell.HasElements, "Unsupported workbook cell.");
                return "";
            }
            var type = (string?)cell.Attribute("t");
            if (type == "inlineStr" && inline != null)
            {
                return RichText(inline);
            }
            if (type == "s" && value != null)
            {
                var index = Index(value.Value);
                Require(index < shared.Count, "Unknown shared string.");
                return shared[index];
            }
            if (type == "str" && value != null)
            {
                var text = Decode(value.Value);
                Limit(text.Length <= MaxCell);
                return text;
            }
            throw new ProjectError("E-XLSX", "Use text cells. Numeric, date, boolean and error cells are unsupported.");
        }

        private static string RichText(XElement item)
        {
            // Phonetic annotations are separate from the displayed translation.
            var text = new StringBuilder();
            var plain = item.Element(s_main + "t");
            foreach (var run in item.Elements())
            {
                if (run.Name == s_main + "rPh" || run.Name == s_main + "phoneticPr")
                {
                    continue;
                }
                if (run == plain && !run.HasElements)
                {
                    text.Append(Decode(run.Value));
                }
                else if (plain == null && run.Name == s_main + "r" &&
                    run.Element(s_main + "t") is { HasElements: false } part &&
                    run.Elements().All(child => child == part || child.Name == s_main + "rPr"))
                {
                    text.Append(Decode(part.Value));
                }
                else
                {
                    throw new ProjectError("E-XLSX", "Unsupported or ambiguous rich text.");
                }
                Limit(text.Length <= MaxCell);
            }
            return text.ToString();
        }

        private static string Decode(string text)
        {
            // A single pass keeps _x005F_x000D_ literal while decoding _x000D_ as a carriage return.
            Limit(text.Length <= 7 * MaxCell);
            if (!text.Contains("_x", StringComparison.Ordinal))
            {
                return text;
            }
            var decoded = Regex.Replace(text, "_x[0-9a-fA-F]{4}_", match =>
                ((char)int.Parse(match.ValueSpan.Slice(2, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString());
            Require(CatalogRules.ValidText(decoded), "Invalid Unicode escape in a text cell.");
            return decoded;
        }

        private static int Index(string? value)
        {
            Require(int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var index),
                "Invalid worksheet index.");
            return index;
        }

        private static void Limit(bool condition)
        {
            if (!condition)
            {
                throw new ProjectError("E-LIMIT", "Workbook exceeds a size or complexity limit.");
            }
        }

        private static void Require(bool condition, string message)
        {
            if (!condition)
            {
                throw new ProjectError("E-XLSX", message);
            }
        }
    }
}
