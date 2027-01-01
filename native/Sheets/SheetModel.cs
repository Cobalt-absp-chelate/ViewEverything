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
using ExcelDataReader;

namespace ViewEverything.Native;

internal readonly record struct CellAddress(int Row, int Column) : IComparable<CellAddress>
{
    internal const int MaxRows = 1_048_576;
    internal const int MaxColumns = 16_384;

    internal static string ColumnName(int column)
    {
        Span<char> letters = stackalloc char[3];
        int start = letters.Length;
        for (int remaining = column + 1; remaining > 0; remaining = (remaining - 1) / 26)
            letters[--start] = (char)('A' + (remaining - 1) % 26);
        return new string(letters[start..]);
    }

    public override string ToString() => ColumnName(Column) + (Row + 1).ToString(CultureInfo.InvariantCulture);

    public int CompareTo(CellAddress other)
    {
        int row = Row.CompareTo(other.Row);
        return row == 0 ? Column.CompareTo(other.Column) : row;
    }

    internal static bool TryParse(string? value, out CellAddress address)
    {
        address = default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        string input = value.Trim().Replace("$", "", StringComparison.Ordinal);
        int column = 0, index = 0;
        while (index < input.Length && index < 3)
        {
            char letter = char.ToUpperInvariant(input[index]);
            if (letter < 'A' || letter > 'Z') break;
            column = column * 26 + letter - 'A' + 1;
            index++;
        }
        if (column < 1 || column > MaxColumns ||
            !int.TryParse(input.AsSpan(index), NumberStyles.None, CultureInfo.InvariantCulture, out int row) ||
            row < 1 || row > MaxRows) return false;
        address = new CellAddress(row - 1, column - 1);
        return true;
    }
}

internal sealed record SheetValue(object? Data, string? Formula = null, string? Format = null)
{
    internal string Input => Formula == null ? AsText(Data, true) : "=" + Formula;
    internal string Display
    {
        get
        {
            if (Data is double number && Format?.Contains('%') == true && !Format.Contains('"') && !Format.Contains('\\'))
            {
                int dot = Format.IndexOf('.');
                int digits = dot >= 0 ? Format[(dot + 1)..].TakeWhile(character => character == '0').Count() : 0;
                return number.ToString("P" + Math.Min(digits, 8), CultureInfo.CurrentCulture);
            }
            return Data == null ? Formula == null ? "" : "=" + Formula : AsText(Data, false);
        }
    }

    private static string AsText(object? data, bool input) => data switch
    {
        null => "",
        string text => text,
        bool flag => flag ? "TRUE" : "FALSE",
        DateTime date => date.ToString(date.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        TimeSpan duration => duration.ToString("c", CultureInfo.InvariantCulture),
        IFormattable display => display.ToString(null, input ? CultureInfo.InvariantCulture : CultureInfo.CurrentCulture),
        _ => data.ToString() ?? ""
    };

    internal static SheetValue? Parse(string input, SheetValue? current, bool plainText)
    {
        if (input.Length == 0) return null;
        string? format = current?.Format;
        if (plainText) return new SheetValue(input);
        if (input[0] == '\'') return new SheetValue(input[1..], Format: format);
        if (input.StartsWith('=') && input.Length > 1) return new SheetValue(null, input[1..], format);
        if (bool.TryParse(input, out bool flag)) return new SheetValue(flag, Format: format);
        if (current?.Data is DateTime && DateTime.TryParse(input, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return new SheetValue(date, Format: format);
        if (current?.Data is TimeSpan && TimeSpan.TryParse(input, CultureInfo.InvariantCulture, out var duration))
            return new SheetValue(duration, Format: format);
        var digits = input.AsSpan().TrimStart('-').TrimStart('+');
        bool leadingZero = digits.Length > 1 && digits[0] == '0' && char.IsAsciiDigit(digits[1]);
        if (!leadingZero && input.Trim() == input && double.TryParse(input, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number))
            return new SheetValue(number, Format: format);
        return new SheetValue(input, Format: format);
    }
}

internal sealed class SheetData(string name)
{
    internal string Name { get; } = name;
    internal Dictionary<CellAddress, SheetValue> Source { get; } = [];
    internal Dictionary<CellAddress, SheetValue?> Changes { get; } = [];
    internal List<(CellAddress Start, CellAddress End)> ArrayFormulas { get; } = [];
    internal HashSet<CellAddress> CalculatedCells { get; } = [];
    internal int RowCount { get; private set; }
    internal int ColumnCount { get; private set; }
    internal bool Partial { get; set; }
    internal string? Part { get; set; }

    internal void Observe(int row, int column)
    {
        RowCount = Math.Max(RowCount, row + 1);
        ColumnCount = Math.Max(ColumnCount, column + 1);
    }

    internal void Load(CellAddress cell, SheetValue value)
    {
        Observe(cell.Row, cell.Column);
        Source[cell] = value;
    }

    internal SheetValue? Get(CellAddress cell) => Changes.TryGetValue(cell, out var change) ? change : Source.GetValueOrDefault(cell);
    internal bool IsCalculated(CellAddress cell) => CalculatedCells.Contains(cell) || ArrayFormulas.Any(span =>
        cell.Row >= span.Start.Row && cell.Row <= span.End.Row && cell.Column >= span.Start.Column && cell.Column <= span.End.Column);

    internal void Change(CellAddress cell, SheetValue? value)
    {
        if (Equals(value, Source.GetValueOrDefault(cell))) Changes.Remove(cell);
        else Changes[cell] = value;
        if (value != null) Observe(cell.Row, cell.Column);
    }

    internal Dictionary<CellAddress, SheetValue> Effective()
    {
        var cells = new Dictionary<CellAddress, SheetValue>(Source);
        foreach (var (cell, change) in Changes)
        {
            if (change == null) cells.Remove(cell);
            else cells[cell] = change;
        }
        return cells;
    }

    internal void AcceptChanges()
    {
        foreach (var (cell, value) in Changes)
        {
            if (value == null) Source.Remove(cell);
            else Source[cell] = value;
        }
        Changes.Clear();
    }
}

internal sealed partial class SheetBook
{
    private const int MaxPopulatedCells = 4_000_000;
    private DateTime _lastWrite;
    private long _length;

    internal string Path { get; }
    internal string Extension { get; }
    internal IReadOnlyList<SheetData> Sheets { get; }
    internal bool Delimited => SheetFormats.IsDelimited(Extension);
    internal bool NativeXlsx { get; }
    internal string? WorkbookPart { get; }
    internal bool Date1904 { get; }

    private SheetBook(string path, string extension, List<SheetData> sheets, string? workbookPart, bool date1904)
    {
        Path = path;
        Extension = extension;
        Sheets = sheets;
        WorkbookPart = workbookPart;
        NativeXlsx = workbookPart != null;
        Date1904 = date1904;
        var source = new FileInfo(path);
        _lastWrite = source.LastWriteTimeUtc;
        _length = source.Length;
    }

    internal void AssertOriginal()
    {
        var source = new FileInfo(Path);
        if (!source.Exists || source.LastWriteTimeUtc != _lastWrite || source.Length != _length)
            throw new IOException("源工作簿已更改。请重新打开文件后导出。");
    }

    internal void AcceptSourceUpdate()
    {
        var source = new FileInfo(Path);
        _lastWrite = source.LastWriteTimeUtc;
        _length = source.Length;
        foreach (var sheet in Sheets) sheet.AcceptChanges();
    }

    internal static SheetBook Open(string path, CancellationToken cancellation, bool preview = false, string? detectedExtension = null)
    {
        cancellation.ThrowIfCancellationRequested();
        string extension = detectedExtension ?? FileProbe.Detect(path);
        var limits = new ReadBudget(preview);
        List<SheetData> sheets = extension switch
        {
            ".ods" or ".ots" or ".fods" => ReadOds(path, extension, limits, cancellation),
            ".jsonl" or ".ndjson" => [ReadJsonLines(path, limits, cancellation)],
            ".dbf" => [ReadDbf(path, limits, cancellation)],
            _ => ReadExcel(path, extension, limits, cancellation)
        };
        if (sheets.Count == 0) sheets.Add(new SheetData("工作表1"));
        string? workbook = null;
        bool date1904 = false;
        if (extension is ".xlsx" or ".xlsm" or ".xltx" or ".xltm" && !sheets.Any(sheet => sheet.Partial))
        {
            using var archive = ZipFile.OpenRead(path);
            (workbook, date1904) = SheetPackage.ReadMetadata(archive, sheets, cancellation);
            // Only preserve the original package for a like-for-like XLSX export.
            if (extension != ".xlsx") workbook = null;
        }
        return new SheetBook(path, extension, sheets, workbook, date1904);
    }

    private static List<SheetData> ReadExcel(string path, string extension, ReadBudget limits, CancellationToken cancellation)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        bool delimited = SheetFormats.IsDelimited(extension);
        using IExcelDataReader reader = delimited
            ? ExcelReaderFactory.CreateCsvReader(stream, new ExcelReaderConfiguration
            {
                TrimWhiteSpace = false,
                AnalyzeInitialCsvRows = limits.Preview ? 64 : 0,
                FallbackEncoding = Encoding.GetEncoding(54936),
                AutodetectSeparators = extension switch
                {
                    ".tsv" or ".tab" => ['\t'],
                    ".psv" => ['|'],
                    ".ssv" => [';', ' ', '\t'],
                    _ => [',', ';', '\t', '|']
                }
            })
            : ExcelReaderFactory.CreateReader(stream);
        var sheets = new List<SheetData>();
        do
        {
            cancellation.ThrowIfCancellationRequested();
            var sheet = new SheetData(string.IsNullOrEmpty(reader.Name) ? $"工作表{sheets.Count + 1}" : reader.Name);
            sheets.Add(sheet);
            int row = 0;
            while (reader.Read())
            {
                cancellation.ThrowIfCancellationRequested();
                if (!limits.Include(sheet, row, reader.FieldCount)) return sheets;
                for (int col = 0; col < reader.FieldCount; col++)
                {
                    object? value = reader.GetValue(col);
                    if (value == null || value == DBNull.Value) continue;
                    if (!limits.Reserve(sheet, value)) return sheets;
                    string? format = value is string ? null : reader.GetNumberFormatString(col);
                    sheet.Load(new CellAddress(row, col), new SheetValue(value, Format: format));
                }
                if (delimited) sheet.Observe(row, Math.Max(reader.FieldCount - 1, 0));
                row++;
            }
        } while (reader.NextResult());
        return sheets;
    }

    private static List<SheetData> ReadOds(string path, string extension, ReadBudget limits, CancellationToken cancellation)
    {
        using var file = extension == ".fods" ? null : ZipFile.OpenRead(path);
        using var input = file == null ? File.OpenRead(path) :
            file.GetEntry("content.xml")?.Open() ?? throw new IOException("找不到 ODS 工作簿内容。");
        using var reader = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 128L * 1024 * 1024
        });
        XNamespace table = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";
        XNamespace office = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";
        XNamespace text = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
        var sheets = new List<SheetData>();
        if (!reader.ReadToFollowing("spreadsheet", office.NamespaceName))
            throw new InvalidDataException("找不到工作表。");
        using var workbook = reader.ReadSubtree();
        while (workbook.ReadToFollowing("table", table.NamespaceName))
        {
            cancellation.ThrowIfCancellationRequested();
            var sheet = new SheetData(workbook.GetAttribute("name", table.NamespaceName) ?? $"工作表{sheets.Count + 1}");
            sheets.Add(sheet);
            int row = 0;
            using var rowsReader = workbook.ReadSubtree();
            while (rowsReader.ReadToFollowing("table-row", table.NamespaceName))
            {
                cancellation.ThrowIfCancellationRequested();
                if (row >= CellAddress.MaxRows) break;
                using var rowReader = rowsReader.ReadSubtree();
                var rowElement = XElement.Load(rowReader, LoadOptions.PreserveWhitespace);
                int rows = Repeats(rowElement, table + "number-rows-repeated", CellAddress.MaxRows - row);
                int column = 0;
                foreach (var col in rowElement.Elements())
                {
                    if (column >= CellAddress.MaxColumns) break;
                    if (col.Name != table + "table-cell" && col.Name != table + "covered-table-cell") continue;
                    int columns = Repeats(col, table + "number-columns-repeated", CellAddress.MaxColumns - column);
                    string paragraphs = string.Join("\n", col.Elements(text + "p").Select(ParagraphText));
                    string? type = (string?)col.Attribute(office + "value-type");
                    object? data = type switch
                    {
                        "float" or "percentage" or "currency" => (double?)col.Attribute(office + "value"),
                        "boolean" => (bool?)col.Attribute(office + "boolean-value"),
                        "date" => (DateTime?)col.Attribute(office + "date-value"),
                        "time" => col.Attribute(office + "time-value") is { } duration ? XmlConvert.ToTimeSpan(duration.Value) : null,
                        "string" => (string?)col.Attribute(office + "string-value") ?? paragraphs,
                        _ => paragraphs.Length == 0 ? null : paragraphs
                    };
                    if (data != null)
                    {
                        var value = new SheetValue(data, Format: type == "percentage" ? "0.00%" : null);
                        for (int dy = 0; dy < rows; dy++)
                        {
                            cancellation.ThrowIfCancellationRequested();
                            if (!limits.Include(sheet, row + dy, column + columns) || !limits.Reserve(sheet, data, columns)) return sheets;
                            for (int dx = 0; dx < columns; dx++)
                                sheet.Load(new CellAddress(row + dy, column + dx), value);
                        }
                    }
                    column += columns;
                }
                row += rows;
            }
        }
        return sheets;

        string ParagraphText(XElement paragraph)
        {
            var output = new StringBuilder();
            foreach (var node in paragraph.DescendantNodes())
            {
                if (node is XText plain) output.Append(plain.Value);
                else if (node is XElement child && child.Name == text + "s") output.Append(' ', Repeats(child, text + "c", 32767));
                else if (node is XElement tab && tab.Name == text + "tab") output.Append('\t');
                else if (node is XElement line && line.Name == text + "line-break") output.Append('\n');
                if (output.Length > 4_194_304) throw new IOException("单元格内容过长。");
            }
            return output.ToString();
        }
    }

    private static int Repeats(XElement node, XName key, int ceiling)
        => int.TryParse((string?)node.Attribute(key), out int count) ? Math.Clamp(count, 1, ceiling) : 1;
}
