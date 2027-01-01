using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace Locc.Tooling
{
    internal static class XlsxWriter
    {
        private const string ContentTypes = """
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
              <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
              <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
              <Override PartName="/xl/worksheets/sheet2.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
              <Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>
            </Types>
            """;

        private const string Relationships = """
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
            </Relationships>
            """;

        private const string Workbook = """
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
              <sheets>
                <sheet name="Translations" sheetId="1" r:id="rId1"/>
                <sheet name="Instructions" sheetId="2" r:id="rId2"/>
              </sheets>
            </workbook>
            """;

        private const string WorkbookLinks = """
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
              <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet2.xml"/>
              <Relationship Id="rId3" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>
            </Relationships>
            """;

        private const string Styles = """
            <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <fonts count="2">
                <font><sz val="11"/><name val="Calibri"/></font>
                <font><b/><sz val="11"/><color rgb="FFFFFFFF"/><name val="Calibri"/></font>
              </fonts>
              <fills count="4">
                <fill><patternFill patternType="none"/></fill>
                <fill><patternFill patternType="gray125"/></fill>
                <fill><patternFill patternType="solid"><fgColor rgb="FF164553"/></patternFill></fill>
                <fill><patternFill patternType="solid"><fgColor rgb="FFE1F6EE"/></patternFill></fill>
              </fills>
              <borders count="1"><border/></borders>
              <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
              <cellXfs count="4">
                <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/>
                <xf numFmtId="49" fontId="1" fillId="2" borderId="0" xfId="0" applyFill="1" applyFont="1"/>
                <xf numFmtId="49" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1" applyAlignment="1"><alignment vertical="top" wrapText="1"/></xf>
                <xf numFmtId="49" fontId="0" fillId="3" borderId="0" xfId="0" applyNumberFormat="1" applyFill="1" applyAlignment="1"><alignment vertical="top" wrapText="1"/></xf>
              </cellXfs>
              <cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>
            </styleSheet>
            """;

        private static readonly string[] s_instructions =
        {
            "locc  /  Translating in this workbook",
            "On the Translations sheet, edit only the green Translation column C. Leave blank to skip a row.",
            "Keep the header and reference cells unchanged. Sort whole rows, including hidden columns.",
            "Use plain text, even for numbers or text starting with =. Formulas cannot be imported.",
            "Preserve MF2 variables such as {$count :integer}, required tags and paired tags such as {#game:em}...{/game:em}.",
            "Keep .input and .match syntax, selector keys and the * fallback. Translate the text inside {{...}}.",
            "Spaces and line breaks are significant. Use \\{ and \\} for literal braces in patterns.",
            "Save as XLSX and preview the file in Studio or with locc import --format xlsx --input edited.xlsx --dry-run.",
            "Imports create drafts. A protected current translation receives a candidate for review."
        };

        internal static byte[] Write(IEnumerable<string[]> rows)
        {
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
            {
                Add(zip, "[Content_Types].xml", ContentTypes);
                Add(zip, "_rels/.rels", Relationships);
                Add(zip, "xl/workbook.xml", Workbook);
                Add(zip, "xl/_rels/workbook.xml.rels", WorkbookLinks);
                Add(zip, "xl/styles.xml", Styles);
                Sheet(zip, "xl/worksheets/sheet1.xml", rows);
                Sheet(zip, "xl/worksheets/sheet2.xml", null);
            }
            if (stream.Length > WorkbookExchange.MaxWorkbookBytes)
            {
                throw new ProjectError("E-LIMIT", "Workbook exceeds the compressed size limit.");
            }
            return stream.ToArray();
        }

        private static Stream Part(ZipArchive zip, string path)
        {
            var entry = zip.CreateEntry(path);
            entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
            return entry.Open();
        }

        private static void Add(ZipArchive zip, string path, string content)
        {
            using var part = Part(zip, path);
            part.Write(Encoding.UTF8.GetBytes(content));
        }

        private static void Sheet(ZipArchive zip, string path, IEnumerable<string[]>? rows)
        {
            using var data = new MemoryStream();
            using (var xml = XmlWriter.Create(data, new XmlWriterSettings { NewLineHandling = NewLineHandling.Entitize }))
            {
                xml.WriteStartElement("worksheet", XlsxReader.Main);
                xml.WriteRaw("""<sheetViews><sheetView workbookViewId="0"><pane ySplit="1" topLeftCell="A2" activePane="bottomLeft" state="frozen"/></sheetView></sheetViews>""");
                if (rows == null)
                {
                    xml.WriteRaw("""<cols><col min="1" max="1" width="125" customWidth="1"/></cols>""");
                    xml.WriteStartElement("sheetData");
                    for (var i = 0; i < s_instructions.Length; i++)
                    {
                        Row(xml, i + 1, new[] { s_instructions[i] });
                    }
                    xml.WriteEndElement();
                }
                else
                {
                    Translations(xml, rows, data);
                }
                xml.WriteEndElement();
            }
            using var part = Part(zip, path);
            data.WriteTo(part);
        }

        private static void Translations(XmlWriter xml, IEnumerable<string[]> rows, MemoryStream data)
        {
            xml.WriteRaw("""
                <cols>
                  <col min="1" max="1" width="28" customWidth="1"/>
                  <col min="2" max="3" width="48" customWidth="1"/>
                  <col min="4" max="7" width="32" customWidth="1"/>
                  <col min="8" max="9" width="16" customWidth="1"/>
                  <col min="10" max="10" width="40" customWidth="1"/>
                  <col min="11" max="11" width="22" customWidth="1"/>
                  <col min="12" max="12" width="12" hidden="1" customWidth="1"/>
                </cols>
                """);
            xml.WriteStartElement("sheetData");
            var number = 1;
            Row(xml, number, WorkbookRow.Headers);
            foreach (var cells in rows)
            {
                number++;
                Row(xml, number, cells);
                // Leave room for ZIP metadata, instructions and the XML writer buffer.
                if (number > XlsxReader.MaxRows + 1 || data.Length > XlsxReader.MaxExpandedBytes - 65536)
                {
                    throw new ProjectError("E-LIMIT", "Workbook exceeds the row or expanded size limit.");
                }
            }
            xml.WriteEndElement();
            xml.WriteStartElement("autoFilter");
            xml.WriteAttributeString("ref", $"A1:L{number}");
            xml.WriteEndElement();
        }

        private static void Row(XmlWriter xml, int number, string[] cells)
        {
            xml.WriteStartElement("row");
            var index = number.ToString(CultureInfo.InvariantCulture);
            xml.WriteAttributeString("r", index);
            for (var i = 0; i < cells.Length; i++)
            {
                var address = (char)('A' + i) + index;
                if (cells[i].Length > XlsxReader.MaxCell)
                {
                    throw new ProjectError("E-LIMIT", $"Cell {address} exceeds the XLSX text limit.");
                }
                xml.WriteStartElement("c");
                xml.WriteAttributeString("r", address);
                xml.WriteAttributeString("t", "inlineStr");
                xml.WriteAttributeString("s", number == 1 ? "1" : i == 2 ? "3" : "2");
                xml.WriteStartElement("is");
                xml.WriteStartElement("t");
                xml.WriteAttributeString("xml", "space", null, "preserve");
                try
                {
                    // Quote literal escape prefixes and encode controls forbidden in XML 1.0.
                    xml.WriteString(Regex.Replace(cells[i], @"_(?=x[0-9a-fA-F]{4}_)|[\x01-\x08\x0B\x0C\x0E-\x1F\uFFFE\uFFFF]",
                        match => $"_x{(int)match.Value[0]:X4}_"));
                }
                catch (ArgumentException)
                {
                    throw new ProjectError("E-XLSX", $"Cell {address} contains unsupported XML characters.");
                }
                xml.WriteEndElement();
                xml.WriteEndElement();
                xml.WriteEndElement();
            }
            xml.WriteEndElement();
        }
    }
}
