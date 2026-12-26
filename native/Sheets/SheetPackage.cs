using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

namespace ViewEverything.Native;

internal static class SheetPackage
{
    private static readonly XNamespace Spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Relationships = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace Office = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Types = "http://schemas.openxmlformats.org/package/2006/content-types";
    private const string WorkbookMime = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml";
    private const string WorksheetMime = "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml";
    private const string StylesMime = "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml";

    internal static XDocument LoadXml(ZipArchiveEntry entry)
    {
        const long maxPartSize = 256L * 1024 * 1024;
        if (entry.Length > maxPartSize) throw new IOException("工作簿的 XML 部分超过 256 MB。");
        using var source = entry.Open();
        using var reader = XmlReader.Create(source, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = maxPartSize
        });
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }

    private static string RelPart(string source)
    {
        int slash = source.LastIndexOf('/');
        return source[..(slash + 1)] + "_rels/" + source[(slash + 1)..] + ".rels";
    }

    private static string? ResolvePart(string source, string? target)
    {
        if (string.IsNullOrWhiteSpace(target) || target.Contains('\\') || target.Contains(':')) return null;
        string prefix = source[..(source.LastIndexOf('/') + 1)];
        var stack = new List<string>();
        foreach (string element in (target.StartsWith('/') ? target : prefix + target).Split('/'))
        {
            if (element is "" or ".") continue;
            if (element == "..")
            {
                if (stack.Count == 0) return null;
                stack.RemoveAt(stack.Count - 1);
            }
            else stack.Add(element);
        }
        return string.Join('/', stack);
    }

    private static IEnumerable<XElement> LocalRelations(XDocument document) =>
        document.Root?.Elements(Relationships + "Relationship").Where(item => (string?)item.Attribute("TargetMode") != "External") ?? [];

    private static string? RelationId(XElement element) => element.Attributes()
        .FirstOrDefault(attribute => attribute.Name.LocalName == "id" && attribute.Name.NamespaceName.EndsWith("/relationships", StringComparison.Ordinal))?.Value;

    internal static (string? Part, bool Date1904) ReadMetadata(ZipArchive zip, List<SheetData> sheets, CancellationToken cancellation)
    {
        string workbook = "xl/workbook.xml";
        if (zip.GetEntry("_rels/.rels") is { } relationships)
        {
            var relation = LocalRelations(LoadXml(relationships)).FirstOrDefault(x => ((string?)x.Attribute("Type"))?.EndsWith("/officeDocument", StringComparison.Ordinal) == true);
            workbook = ResolvePart("", (string?)relation?.Attribute("Target")) ?? workbook;
        }
        if (zip.GetEntry(workbook) is not { } workbookEntry || zip.GetEntry(RelPart(workbook)) is not { } relsEntry) return (null, false);
        var relationsById = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var relationship in LocalRelations(LoadXml(relsEntry)))
        {
            var id = (string?)relationship.Attribute("Id");
            var part = ResolvePart(workbook, (string?)relationship.Attribute("Target"));
            if (id != null && part != null) relationsById.TryAdd(id, part);
        }
        var xml = LoadXml(workbookEntry);
        if (xml.Root is not { } root) return (null, false);
        XNamespace ns = root.Name.Namespace;
        bool date1904 = ((string?)root.Element(ns + "workbookPr")?.Attribute("date1904")) is "1" or "true";
        var byName = sheets.ToDictionary(sheet => sheet.Name, StringComparer.Ordinal);
        foreach (XElement node in root.Element(ns + "sheets")?.Elements(ns + "sheet") ?? [])
        {
            cancellation.ThrowIfCancellationRequested();
            if ((string?)node.Attribute("name") is not { } name || !byName.TryGetValue(name, out var sheet) ||
                RelationId(node) is not { } id || !relationsById.TryGetValue(id, out var part) || zip.GetEntry(part) is not { } entry) continue;
            ReadFormulas(entry, sheet, cancellation);
            sheet.Part = part;
        }
        return (sheets.All(sheet => sheet.Part != null) ? workbook : null, date1904);
    }

    private static void ReadFormulas(ZipArchiveEntry entry, SheetData sheet, CancellationToken cancellation)
    {
        if (entry.Length > 256L * 1024 * 1024) throw new IOException("工作表的 XML 部分超过 256 MB。");
        using var source = entry.Open();
        using var reader = XmlReader.Create(source, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 256L * 1024 * 1024,
            IgnoreComments = true, IgnoreWhitespace = true
        });
        CellAddress? cell = null;
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element) continue;
            if (reader.LocalName == "c")
            {
                cell = CellAddress.TryParse(reader.GetAttribute("r"), out var address) ? address : null;
                continue;
            }
            if (reader.LocalName != "f" || cell is not { } current) continue;
            cancellation.ThrowIfCancellationRequested();
            string? kind = reader.GetAttribute("t");
            string? range = reader.GetAttribute("ref");
            using var inner = reader.ReadSubtree();
            inner.Read();
            string formula = inner.ReadElementContentAsString();
            if (kind is "array" or "dataTable" or "shared")
            {
                sheet.CalculatedCells.Add(current);
                if (range?.Split(':') is { Length: 2 } parts && CellAddress.TryParse(parts[0], out var first) && CellAddress.TryParse(parts[1], out var last))
                    sheet.ArrayFormulas.Add((first, last));
            }
            if (formula.Length > 0)
            {
                var cached = sheet.Get(current) ?? new SheetValue(null);
                sheet.Load(current, cached with { Formula = formula });
            }
        }
    }

    internal static void SaveWorkbook(SheetBook book, Stream destination, CancellationToken cancellation)
    {
        if (!book.NativeXlsx)
        {
            WriteNew(book, destination, cancellation);
            return;
        }
        book.AssertOriginal();
        using var source = ZipFile.OpenRead(book.Path);
        using var target = new ZipArchive(destination, ZipArchiveMode.Create, true);
        var byPart = book.Sheets.Where(sheet => sheet.Changes.Count > 0).ToDictionary(sheet => sheet.Part!, StringComparer.Ordinal);
        string workbook = book.WorkbookPart!;
        string workbookRels = RelPart(workbook);
        bool edited = byPart.Count > 0;
        var oldCalculationParts = new HashSet<string>(StringComparer.Ordinal);
        XDocument? rels = null;
        if (edited && source.GetEntry(workbookRels) is { } entry)
        {
            rels = LoadXml(entry);
            foreach (var item in LocalRelations(rels).Where(item => ((string?)item.Attribute("Type"))?.EndsWith("/calcChain", StringComparison.Ordinal) == true).ToArray())
            {
                if (ResolvePart(workbook, (string?)item.Attribute("Target")) is { } part) oldCalculationParts.Add(part);
                item.Remove();
            }
        }
        foreach (var original in source.Entries)
        {
            cancellation.ThrowIfCancellationRequested();
            string part = original.FullName;
            if (oldCalculationParts.Contains(part)) continue;
            var copy = target.CreateEntry(part, CompressionLevel.Fastest);
            copy.LastWriteTime = original.LastWriteTime;
            using var output = copy.Open();
            if (byPart.TryGetValue(part, out var sheet))
            {
                var xml = LoadXml(original);
                PatchSheet(xml, sheet, book.Date1904);
                xml.Save(output, SaveOptions.DisableFormatting);
            }
            else if (edited && part == workbook)
            {
                var xml = LoadXml(original);
                RefreshCalculation(xml);
                xml.Save(output, SaveOptions.DisableFormatting);
            }
            else if (edited && part == workbookRels && rels != null)
                rels.Save(output, SaveOptions.DisableFormatting);
            else if (oldCalculationParts.Count > 0 && part == "[Content_Types].xml")
            {
                var xml = LoadXml(original);
                foreach (var item in xml.Root!.Elements(Types + "Override")
                    .Where(item => oldCalculationParts.Contains(((string?)item.Attribute("PartName") ?? "").TrimStart('/'))).ToArray()) item.Remove();
                xml.Save(output, SaveOptions.DisableFormatting);
            }
            else
            {
                using var input = original.Open();
                input.CopyTo(output);
            }
        }
    }

    private static void RefreshCalculation(XDocument xml)
    {
        if (xml.Root is not { } root) return;
        XNamespace ns = root.Name.Namespace;
        var calc = root.Element(ns + "calcPr");
        if (calc == null)
        {
            calc = new XElement(ns + "calcPr");
            var next = root.Elements().FirstOrDefault(element => element.Name.LocalName is
                "oleSize" or "customWorkbookViews" or "pivotCaches" or "smartTagPr" or "smartTagTypes" or "webPublishing" or "fileRecoveryPr" or "webPublishObjects" or "extLst");
            if (next == null) root.Add(calc);
            else next.AddBeforeSelf(calc);
        }
        calc.SetAttributeValue("fullCalcOnLoad", "1");
        calc.SetAttributeValue("forceFullCalc", "1");
    }

    private static void PatchSheet(XDocument xml, SheetData sheet, bool date1904)
    {
        var root = xml.Root ?? throw new IOException("工作表 XML 为空。");
        XNamespace ns = root.Name.Namespace;
        var data = root.Element(ns + "sheetData") ?? throw new IOException("工作表 XML 缺少单元格数据。");
        var rows = data.Elements(ns + "row").Where(row => (int?)row.Attribute("r") is > 0)
            .GroupBy(row => (int)row.Attribute("r")!).ToDictionary(group => group.Key, group => group.First());
        var changedRows = sheet.Changes.GroupBy(item => item.Key.Row).OrderBy(group => group.Key);
        CellAddress? smallest = null, greatest = null;
        if (root.Element(ns + "dimension") is { } dimension && (string?)dimension.Attribute("ref") is { } original)
        {
            var parts = original.Split(':');
            if (CellAddress.TryParse(parts[0], out var begin) && CellAddress.TryParse(parts[^1], out var end))
            { smallest = begin; greatest = end; }
        }
        foreach (var changes in changedRows)
        {
            int rowIndex = changes.Key + 1;
            if (!rows.TryGetValue(rowIndex, out var row))
            {
                row = new XElement(ns + "row", new XAttribute("r", rowIndex));
                var nextRow = data.Elements(ns + "row").FirstOrDefault(item => (int?)item.Attribute("r") > rowIndex);
                if (nextRow == null) data.Add(row);
                else nextRow.AddBeforeSelf(row);
                rows[rowIndex] = row;
            }
            foreach (var (address, change) in changes.OrderBy(item => item.Key.Column))
            {
                var cell = row.Elements(ns + "c").FirstOrDefault(candidate => (string?)candidate.Attribute("r") == address.ToString());
                if (cell == null && change == null) continue;
                if (cell == null)
                {
                    cell = new XElement(ns + "c", new XAttribute("r", address));
                    var next = row.Elements(ns + "c").FirstOrDefault(candidate =>
                        CellAddress.TryParse((string?)candidate.Attribute("r"), out var order) && order.Column > address.Column);
                    if (next == null)
                    {
                        var extension = row.Element(ns + "extLst");
                        if (extension == null) row.Add(cell);
                        else extension.AddBeforeSelf(cell);
                    }
                    else next.AddBeforeSelf(cell);
                }
                SetCell(cell, change, date1904);
                if (change == null) continue;
                smallest = smallest is { } min ? new CellAddress(Math.Min(min.Row, address.Row), Math.Min(min.Column, address.Column)) : address;
                greatest = greatest is { } max ? new CellAddress(Math.Max(max.Row, address.Row), Math.Max(max.Column, address.Column)) : address;
            }
        }
        if (smallest is { } low && greatest is { } high && root.Element(ns + "dimension") is { } bounds)
            bounds.SetAttributeValue("ref", low == high ? low.ToString() : $"{low}:{high}");
    }

    private static void SetCell(XElement cell, SheetValue? value, bool date1904)
    {
        XNamespace ns = cell.Name.Namespace;
        cell.Elements().Where(item => item.Name == ns + "v" || item.Name == ns + "f" || item.Name == ns + "is").Remove();
        cell.Attribute("t")?.Remove();
        if (value == null) return;
        if (value.Formula != null)
        {
            cell.AddFirst(new XElement(ns + "f", value.Formula));
            return;
        }
        switch (value.Data)
        {
            case string text:
                cell.SetAttributeValue("t", "inlineStr");
                cell.AddFirst(new XElement(ns + "is", new XElement(ns + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), EscapeCellText(text))));
                break;
            case bool flag:
                cell.SetAttributeValue("t", "b");
                cell.AddFirst(new XElement(ns + "v", flag ? "1" : "0"));
                break;
            case DateTime date:
                cell.AddFirst(new XElement(ns + "v", DateSerial(date, date1904).ToString("R", CultureInfo.InvariantCulture)));
                break;
            case TimeSpan duration:
                cell.AddFirst(new XElement(ns + "v", duration.TotalDays.ToString("R", CultureInfo.InvariantCulture)));
                break;
            case IFormattable number:
                cell.AddFirst(new XElement(ns + "v", number.ToString(null, CultureInfo.InvariantCulture)));
                break;
        }
    }

    private static double DateSerial(DateTime date, bool date1904)
    {
        if (date1904) return (date - new DateTime(1904, 1, 1)).TotalDays;
        double value = date.ToOADate();
        return date < new DateTime(1900, 3, 1) ? value - 1 : value;
    }

    private static string EscapeCellText(string text)
    {
        var output = new StringBuilder(text.Length);
        for (int index = 0; index < text.Length; index++)
        {
            char character = text[index];
            if (character == '_' && index + 6 < text.Length && text[index + 1] == 'x' && text[index + 6] == '_' &&
                text.AsSpan(index + 2, 4).ToString().All(Uri.IsHexDigit)) output.Append("_x005F_");
            else if (char.IsHighSurrogate(character) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
            {
                output.Append(character);
                output.Append(text[++index]);
            }
            else if (character == '\r' || !XmlConvert.IsXmlChar(character)) output.Append($"_x{(int)character:X4}_");
            else output.Append(character);
        }
        return output.ToString();
    }

    private static void Put(ZipArchive archive, string path, XDocument data)
    {
        using var output = archive.CreateEntry(path, CompressionLevel.Fastest).Open();
        data.Save(output, SaveOptions.DisableFormatting);
    }

    private static void WriteNew(SheetBook book, Stream output, CancellationToken cancellation)
    {
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, true);
        var rootTypes = new XElement(Types + "Types",
            new XElement(Types + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(Types + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
            Part("xl/workbook.xml", WorkbookMime), Part("xl/styles.xml", StylesMime));
        var entries = new XElement(Spreadsheet + "sheets");
        var rels = new XElement(Relationships + "Relationships", Relation("styles", "styles", "styles.xml"));
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int index = 0; index < book.Sheets.Count; index++)
        {
            cancellation.ThrowIfCancellationRequested();
            var sheet = book.Sheets[index];
            string path = $"worksheets/sheet{index + 1}.xml";
            string id = $"sheet{index + 1}";
            rootTypes.Add(Part("xl/" + path, WorksheetMime));
            rels.Add(Relation(id, "worksheet", path));
            string name = SafeSheetName(sheet.Name, names);
            entries.Add(new XElement(Spreadsheet + "sheet", new XAttribute("name", name),
                new XAttribute("sheetId", index + 1), new XAttribute(Office + "id", id)));
            WriteNewSheet(zip, "xl/" + path, sheet, cancellation);
        }
        Put(zip, "[Content_Types].xml", new XDocument(rootTypes));
        Put(zip, "_rels/.rels", new XDocument(new XElement(Relationships + "Relationships", Relation("book", "officeDocument", "xl/workbook.xml"))));
        Put(zip, "xl/_rels/workbook.xml.rels", new XDocument(rels));
        Put(zip, "xl/workbook.xml", new XDocument(new XElement(Spreadsheet + "workbook", new XAttribute(XNamespace.Xmlns + "r", Office), entries,
            new XElement(Spreadsheet + "calcPr", new XAttribute("fullCalcOnLoad", "1")))));
        Put(zip, "xl/styles.xml", XDocument.Parse("""
            <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <fonts count="1"><font><sz val="11"/><name val="Calibri"/></font></fonts>
              <fills count="2"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill></fills>
              <borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders>
              <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
              <cellXfs count="5"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/><xf numFmtId="14" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/><xf numFmtId="22" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/><xf numFmtId="46" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/><xf numFmtId="10" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/></cellXfs>
              <cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>
            </styleSheet>
            """));
    }

    private static XElement Part(string part, string mime) => new(Types + "Override", new XAttribute("PartName", "/" + part), new XAttribute("ContentType", mime));
    private static XElement Relation(string id, string kind, string location) => new(Relationships + "Relationship",
        new XAttribute("Id", id), new XAttribute("Type", Office.NamespaceName + "/" + kind), new XAttribute("Target", location));

    private static string SafeSheetName(string original, HashSet<string> names)
    {
        string basis = new(original.Where(character => !":\\/?*[]".Contains(character) && XmlConvert.IsXmlChar(character)).ToArray());
        basis = basis.Trim().Trim('\'');
        if (basis.Length == 0) basis = "工作表";
        if (basis.Length > 28) basis = basis[..28];
        string name = basis;
        for (int index = 2; !names.Add(name); index++)
        {
            string suffix = $" {index}";
            name = basis[..Math.Min(basis.Length, 31 - suffix.Length)] + suffix;
        }
        return name;
    }

    private static void WriteNewSheet(ZipArchive zip, string location, SheetData sheet, CancellationToken cancellation)
    {
        using var output = zip.CreateEntry(location, CompressionLevel.Fastest).Open();
        using var writer = XmlWriter.Create(output, new XmlWriterSettings { Encoding = new UTF8Encoding(false) });
        writer.WriteStartDocument();
        writer.WriteStartElement("worksheet", Spreadsheet.NamespaceName);
        writer.WriteStartElement("sheetData");
        foreach (var row in sheet.Effective().OrderBy(item => item.Key).GroupBy(item => item.Key.Row))
        {
            cancellation.ThrowIfCancellationRequested();
            writer.WriteStartElement("row");
            writer.WriteAttributeString("r", (row.Key + 1).ToString(CultureInfo.InvariantCulture));
            foreach (var (address, value) in row)
            {
                var cell = new XElement(Spreadsheet + "c", new XAttribute("r", address));
                int style = value.Data switch
                {
                    DateTime date => date.TimeOfDay == TimeSpan.Zero ? 1 : 2,
                    TimeSpan => 3,
                    double when value.Format?.Contains('%') == true => 4,
                    _ => 0
                };
                if (style > 0) cell.SetAttributeValue("s", style);
                SetCell(cell, value, false);
                cell.WriteTo(writer);
            }
            writer.WriteEndElement();
        }
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndDocument();
    }

    internal static void WriteCsv(SheetData sheet, Stream output, CancellationToken cancellation)
    {
        if ((long)sheet.RowCount * sheet.ColumnCount > 12_000_000)
            throw new IOException("当前表的矩形区域过大，请导出 XLSX。");
        using var writer = new StreamWriter(output, new UTF8Encoding(true), 64 * 1024, true);
        for (int row = 0; row < sheet.RowCount; row++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (int column = 0; column < sheet.ColumnCount; column++)
            {
                if (column > 0) writer.Write(',');
                var value = sheet.Get(new CellAddress(row, column));
                string text = value?.Data == null ? "" : value.Display;
                if (value?.Data is string source && IsFormulaLike(source)) text = "'" + text;
                if (text.Contains(',') || text.Contains('"') || text.Contains('\r') || text.Contains('\n') || text.Trim() != text)
                {
                    writer.Write('"');
                    writer.Write(text.Replace("\"", "\"\"", StringComparison.Ordinal));
                    writer.Write('"');
                }
                else writer.Write(text);
            }
            writer.WriteLine();
        }
    }

    private static bool IsFormulaLike(string value)
    {
        if (value.Length == 0) return false;
        if (value[0] is '\r' or '\n' or '\t') return true;
        var trimmed = value.AsSpan().TrimStart();
        return trimmed.Length > 0 && trimmed[0] is '=' or '@' or '-' or '+' &&
            !double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
    }
}
