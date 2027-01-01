using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace ViewEverything.Native;

internal static class SheetFormats
{
    internal static readonly string[] Extensions =
    [
        ".xls", ".xlsx", ".xlsb", ".xlsm", ".xlt", ".xltx", ".xltm",
        ".ods", ".ots", ".fods", ".csv", ".tsv", ".tab", ".psv", ".ssv", ".dsv",
        ".jsonl", ".ndjson", ".dbf"
    ];

    private static readonly HashSet<string> Known = new(Extensions, StringComparer.OrdinalIgnoreCase);
    internal static bool Contains(string extension) => Known.Contains(extension);
    internal static bool IsDelimited(string extension) => extension is ".csv" or ".tsv" or ".tab" or ".psv" or ".ssv" or ".dsv";

    internal static string? DetectText(string sample)
    {
        var text = sample.AsSpan().TrimStart('\uFEFF').TrimStart();
        if (text.IsEmpty) return null;
        if (text[0] == '<')
        {
            return text.Contains("urn:oasis:names:tc:opendocument:xmlns:office:1.0", StringComparison.Ordinal)
                && (text.Contains("application/vnd.oasis.opendocument.spreadsheet", StringComparison.Ordinal)
                    || text.Contains(":spreadsheet", StringComparison.Ordinal)) ? ".fods" : null;
        }
        if (text[0] is '{' or '[')
        {
            int count = 0;
            foreach (var row in text.EnumerateLines())
            {
                var value = row.Trim();
                if (value.IsEmpty) continue;
                if (value[0] is not ('{' or '[') || value[^1] is not ('}' or ']')) break;
                try { using var record = JsonDocument.Parse(value.ToString()); }
                catch (JsonException) { break; }
                if (++count == 2) return ".jsonl";
            }
            return null;
        }
        if (text[0] is '#' or '|' || text.StartsWith("//", StringComparison.Ordinal)) return null;

        // Count only separators outside quoted fields. A probe can end in a partial record.
        Span<int> current = stackalloc int[4], first = stackalloc int[4];
        current.Clear();
        const string separators = "\t|;,";
        int rows = 0;
        bool quoted = false, any = false;
        for (int i = 0; i <= text.Length; i++)
        {
            char ch = i == text.Length ? '\n' : text[i];
            if (ch == '"')
            {
                if (quoted && i + 1 < text.Length && text[i + 1] == '"') { i++; continue; }
                quoted = !quoted;
                any = true;
                continue;
            }
            if (quoted) continue;
            if (ch is '\r' or '\n')
            {
                if (!any) continue;
                if (rows == 0) current.CopyTo(first);
                else if (i < text.Length || rows < 2)
                    for (int j = 0; j < first.Length; j++)
                        if (first[j] != current[j]) first[j] = 0;
                if (++rows >= 12) break;
                current.Clear();
                any = false;
                continue;
            }
            if (ch is '{' or '}' or '=' or '<' or '>') return null;
            int delimiter = separators.IndexOf(ch);
            if (delimiter >= 0 && !(ch == ';' && (i + 1 == text.Length || text[i + 1] is '\r' or '\n')))
                current[delimiter]++;
            if (!char.IsWhiteSpace(ch)) any = true;
        }
        if (rows < 2) return null;
        if (first[0] > 0) return ".tsv";
        if (first[1] > 0 && !text.Contains("---", StringComparison.Ordinal)) return ".psv";
        if (first[2] > 0 || first[3] > 0) return ".csv";
        return null;
    }
}

internal sealed partial class SheetBook
{
    // Quick Look uses a bounded snapshot. Opening the editor reads the complete source.
    private sealed class ReadBudget(bool preview)
    {
        private long cells, characters;
        internal bool Preview => preview;

        internal bool Include(SheetData sheet, int row, int columns)
        {
            if (preview && (row >= 10_000 || columns > CellAddress.MaxColumns))
            {
                sheet.Partial = true;
                return false;
            }
            if (row >= CellAddress.MaxRows || columns > CellAddress.MaxColumns)
                throw new IOException("工作表大小超过 XLSX 支持的行列范围。");
            return true;
        }

        internal bool Reserve(SheetData sheet, object? value, int count = 1)
        {
            cells += count;
            if (value is string text) characters += (long)text.Length * count;
            if (preview && (cells > 80_000 || characters > 8_000_000))
            {
                sheet.Partial = true;
                return false;
            }
            if (cells > MaxPopulatedCells || characters > 128_000_000)
                throw new IOException("工作簿较大，请用空格预览前段数据。");
            return true;
        }
    }

    private static SheetData ReadJsonLines(string path, ReadBudget limits, CancellationToken cancellation)
    {
        using var input = new StreamReader(path, Encoding.UTF8, true, 16 * 1024);
        var sheet = new SheetData("数据");
        var columns = new Dictionary<string, int>(StringComparer.Ordinal);
        int row = 0;
        foreach (string line in Lines(input, cancellation))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (!limits.Include(sheet, ++row, columns.Count)) break;
            try
            {
                using var record = JsonDocument.Parse(line);
                var root = record.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    int count = 0;
                    foreach (var property in root.EnumerateObject())
                    {
                        if (!Put(property.Name, Value(property.Value))) return sheet;
                        count++;
                    }
                    if (count == 0 && !Put("值", "{}")) return sheet;
                }
                else if (root.ValueKind == JsonValueKind.Array)
                {
                    int index = 0;
                    foreach (var item in root.EnumerateArray())
                        if (!Put($"列 {++index}", Value(item))) return sheet;
                    if (index == 0 && !Put("值", "[]")) return sheet;
                }
                else if (!Put("值", Value(root))) return sheet;
            }
            catch (JsonException)
            {
                if (!Put("原文", line)) break;
            }
        }
        return sheet;

        bool Put(string key, object? value)
        {
            if (!columns.TryGetValue(key, out int col))
            {
                col = columns.Count;
                if (!limits.Include(sheet, row, col + 1) || !limits.Reserve(sheet, key)) return false;
                columns.Add(key, col);
                sheet.Load(new CellAddress(0, col), new SheetValue(key));
            }
            if (!limits.Reserve(sheet, value)) return false;
            sheet.Load(new CellAddress(row, col), new SheetValue(value));
            return true;
        }

        static object? Value(JsonElement element) => element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number when element.TryGetDecimal(out var number) && element.GetRawText().Length <= 15 => number,
            _ => element.GetRawText()
        };
    }

    private static IEnumerable<string> Lines(StreamReader source, CancellationToken cancellation)
    {
        var buffer = new char[16 * 1024];
        var line = new StringBuilder();
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellation.ThrowIfCancellationRequested();
            int start = 0;
            while (start < read)
            {
                int end = Array.IndexOf(buffer, '\n', start, read - start);
                int count = (end < 0 ? read : end) - start;
                if (line.Length + count > 4_194_304) throw new IOException("单条 JSON 记录超过 4 百万个字符。");
                line.Append(buffer, start, count);
                if (end < 0) break;
                if (line.Length > 0 && line[^1] == '\r') line.Length--;
                cancellation.ThrowIfCancellationRequested();
                yield return line.ToString();
                line.Clear();
                start = end + 1;
            }
        }
        if (line.Length > 0) yield return line.ToString();
    }

    private static SheetData ReadDbf(string path, ReadBudget limits, CancellationToken cancellation)
    {
        using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Span<byte> header = stackalloc byte[32];
        source.ReadExactly(header);
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        int offset = BinaryPrimitives.ReadUInt16LittleEndian(header[8..]);
        int width = BinaryPrimitives.ReadUInt16LittleEndian(header[10..]);
        if (offset < 65 || offset > source.Length || width < 2 || count > (source.Length - offset) / width)
            throw new InvalidDataException("DBF 表头或记录长度异常。");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Encoding encoding = Encoding.GetEncoding(header[29] switch
        {
            0x01 => 437, 0x02 => 850, 0x03 or 0x57 or 0x58 or 0x59 => 1252,
            0x4D or 0x7A => 936, 0x4F or 0x78 => 950, 0x7B or 0x13 => 932,
            0xC9 => 1251, 0xC8 => 1250, 0x79 => 949, _ => 54936
        });
        var cpg = new FileInfo(System.IO.Path.ChangeExtension(path, ".cpg"));
        if (cpg.Exists && cpg.Length < 80)
        {
            var label = File.ReadAllText(cpg.FullName).Trim();
            try { encoding = int.TryParse(label, out int cp) ? Encoding.GetEncoding(cp) : Encoding.GetEncoding(label); }
            catch (ArgumentException) { }
        }
        var sheet = new SheetData("数据");
        var fields = new List<(char Type, int Start, int Length)>();
        int start = 1;
        Span<byte> descriptor = stackalloc byte[32];
        while (source.Position < offset)
        {
            cancellation.ThrowIfCancellationRequested();
            int first = source.ReadByte();
            if (first == 13) break;
            if (first < 0 || source.Position + 31 > offset) throw new InvalidDataException("DBF 字段描述异常。");
            descriptor[0] = (byte)first;
            source.ReadExactly(descriptor[1..]);
            int length = descriptor[16];
            if (length == 0 || start + length > width) throw new InvalidDataException("DBF 字段长度异常。");
            var name = encoding.GetString(descriptor[..11]).Split('\0')[0].TrimEnd();
            sheet.Load(new CellAddress(0, fields.Count), new SheetValue(name));
            fields.Add(((char)descriptor[11], start, length));
            start += length;
        }
        if (fields.Count == 0) throw new InvalidDataException("DBF 缺少字段。");
        source.Position = offset;
        var buffer = new byte[width];
        int row = 0;
        for (uint i = 0; i < count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            source.ReadExactly(buffer);
            if (buffer[0] == '*') continue;
            if (!limits.Include(sheet, ++row, fields.Count)) break;
            sheet.Observe(row, fields.Count - 1);
            for (int col = 0; col < fields.Count; col++)
            {
                var field = fields[col];
                var bytes = buffer.AsSpan(field.Start, field.Length);
                object? data = Field(field.Type, bytes, encoding);
                if (data == null) continue;
                if (!limits.Reserve(sheet, data)) return sheet;
                sheet.Load(new CellAddress(row, col), new SheetValue(data));
            }
        }
        return sheet;
    }

    private static object? Field(char type, ReadOnlySpan<byte> bytes, Encoding encoding)
    {
        if (type == 'I' && bytes.Length == 4) return BinaryPrimitives.ReadInt32LittleEndian(bytes);
        if (type == 'Y' && bytes.Length == 8) return BinaryPrimitives.ReadInt64LittleEndian(bytes) / 10_000m;
        if (type == 'B' && bytes.Length == 8)
        {
            double number = BinaryPrimitives.ReadDoubleLittleEndian(bytes);
            return double.IsFinite(number) ? number : null;
        }
        if (type == 'L') return (char)bytes[0] switch { 'T' or 't' or 'Y' or 'y' => true, 'F' or 'f' or 'N' or 'n' => false, _ => null };
        if (type is 'M' or 'G' or 'P' or '0') return null;
        string text = encoding.GetString(bytes).TrimEnd(' ', '\0');
        if (text.Length == 0) return null;
        if (type == 'D' && DateTime.TryParseExact(text, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return date;
        if (type is 'N' or 'F' && decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)) return n;
        return text;
    }
}
