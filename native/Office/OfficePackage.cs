using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;
using System.Xml.Linq;

namespace ViewEverything.Native;

internal enum OfficeKind { Word, Writer, PowerPoint, Impress }

internal static class OfficeXml
{
    internal static XElement? Child(this XContainer? element, string name) => element?.Elements().FirstOrDefault(e => e.Name.LocalName == name);
    internal static IEnumerable<XElement> Children(this XContainer? element, string name) =>
        element?.Elements().Where(e => e.Name.LocalName == name) ?? [];
    internal static IEnumerable<XElement> Find(this XContainer? element, string name) =>
        element?.Descendants().Where(e => e.Name.LocalName == name) ?? [];
    internal static string? Attr(this XElement? element, string name) => element?.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value;
    internal static double Number(string? value, double fallback = 0) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : fallback;
    internal static double Length(string? value, double fallback = 0)
    {
        if (string.IsNullOrWhiteSpace(value))
            return fallback;
        string text = value.Trim();
        if (text.Length < 3)
            return Number(text, fallback);
        double scale = text[^2..].ToLowerInvariant() switch
        {
            "cm" => 96 / 2.54, "mm" => 96 / 25.4, "in" => 96, "pt" => 96 / 72.0, "pc" => 16, "px" => 1, _ => 0
        };
        return scale > 0 ? Number(text[..^2], fallback / scale) * scale : Number(text, fallback);
    }

    internal static Color? Color(string? value)
    {
        string text = value?.TrimStart('#') ?? "";
        if (text.Length != 6 || !int.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb))
            return null;
        return System.Windows.Media.Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }

    internal static string? Link(this XElement element, string name = "id") => element.Attributes()
        .FirstOrDefault(a => a.Name.LocalName == name && a.Name.NamespaceName.EndsWith("/relationships", StringComparison.Ordinal))?.Value;
}

internal sealed class OfficePackage : IDisposable
{
    private const long XmlLimit = 32 * 1024 * 1024;
    private const long ImageLimit = 64 * 1024 * 1024;
    private readonly string path;
    private readonly FileStream file;
    private readonly ZipArchive zip;
    private readonly Dictionary<string, XDocument> xml = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, Relation>> relations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BitmapSource?> pictures = new(StringComparer.Ordinal);
    private long imagePixels;
    private readonly long length;
    private readonly long timestamp;

    internal OfficePackage(string path)
    {
        this.path = path;
        file = File.OpenRead(path);
        try
        {
            length = file.Length;
            timestamp = File.GetLastWriteTimeUtc(path).Ticks;
            zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    internal XDocument? Xml(string part)
    {
        if (xml.TryGetValue(part, out var cached))
            return cached;
        var entry = zip.GetEntry(part);
        if (entry is null)
            return null;
        if (entry.Length > XmlLimit)
            throw new InvalidDataException("文档中的 XML 部分超出支持大小。");
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = XmlLimit,
            MaxCharactersFromEntities = 0
        });
        var result = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        xml.Add(part, result);
        return result;
    }

    internal string MainPart(string fallback)
    {
        return Relationships("").Values.FirstOrDefault(r => r.Type.EndsWith("/officeDocument", StringComparison.Ordinal))?.Part ?? fallback;
    }

    internal string? Related(string part, string? id)
    {
        return id is not null && Relationships(part).TryGetValue(id, out var result) ? result.Part : null;
    }

    internal string? RelatedType(string part, string kind) =>
        Relationships(part).Values.FirstOrDefault(r => r.Type.EndsWith("/" + kind, StringComparison.Ordinal))?.Part;

    private Dictionary<string, Relation> Relationships(string part)
    {
        if (relations.TryGetValue(part, out var cached))
            return cached;
        string entry = "_rels/.rels";
        if (part.Length > 0)
        {
            int slash = part.LastIndexOf('/');
            entry = part[..(slash + 1)] + "_rels/" + part[(slash + 1)..] + ".rels";
        }
        var result = new Dictionary<string, Relation>(StringComparer.Ordinal);
        foreach (var relation in Xml(entry)?.Root.Children("Relationship") ?? [])
        {
            if (relation.Attr("TargetMode")?.Equals("External", StringComparison.OrdinalIgnoreCase) == true ||
                relation.Attr("Id") is not { } id || relation.Attr("Target") is not { } destination ||
                Resolve(part, destination) is not { } normalized)
                continue;
            result.TryAdd(id, new Relation(normalized, relation.Attr("Type") ?? ""));
        }
        relations.Add(part, result);
        return result;
    }

    internal static string? Resolve(string context, string target)
    {
        if (string.IsNullOrWhiteSpace(target) || target.StartsWith("//", StringComparison.Ordinal) || target.Contains('\\'))
            return null;
        string part = Uri.UnescapeDataString(target.Split('#')[0]);
        if (part.Contains(':') || part.Contains('\\') || part.StartsWith("//", StringComparison.Ordinal))
            return null;
        var segments = new List<string>();
        if (!part.StartsWith('/'))
        {
            int boundary = context.LastIndexOf('/');
            if (boundary >= 0)
                segments.AddRange(context[..boundary].Split('/'));
        }
        foreach (string segment in part.Split('/'))
        {
            if (segment == "..")
            {
                if (segments.Count == 0)
                    return null;
                segments.RemoveAt(segments.Count - 1);
            }
            else if (segment.Length > 0 && segment != ".")
                segments.Add(segment);
        }
        return segments.Count > 0 ? string.Join("/", segments) : null;
    }

    internal BitmapSource? Image(string? part)
    {
        if (part is null)
            return null;
        if (pictures.TryGetValue(part, out var cached))
            return cached;
        BitmapSource? picture = null;
        try
        {
            var entry = zip.GetEntry(part);
            if (entry is not null && entry.Length <= ImageLimit)
            {
                using var image = entry.Open();
                using var seekable = new MemoryStream((int)entry.Length);
                image.CopyTo(seekable);
                seekable.Position = 0;
                var reader = BitmapDecoder.Create(seekable, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnDemand);
                var frame = reader.Frames[0];
                long pixels = (long)frame.PixelWidth * frame.PixelHeight;
                if (pixels > 0 && pixels <= 25_000_000 && imagePixels + pixels <= 120_000_000)
                {
                    var converted = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
                    int stride = checked(converted.PixelWidth * 4);
                    byte[] data = new byte[checked(stride * converted.PixelHeight)];
                    converted.CopyPixels(data, stride, 0);
                    picture = BitmapSource.Create(converted.PixelWidth, converted.PixelHeight, 96, 96,
                        PixelFormats.Pbgra32, null, data, stride);
                    picture.Freeze();
                    imagePixels += pixels;
                }
            }
        }
        catch (Exception error) when (error is IOException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            System.Diagnostics.Debug.WriteLine(error);
        }
        pictures.Add(part, picture);
        return picture;
    }

    internal void Write(Stream output, IReadOnlyDictionary<string, byte[]> changed, CancellationToken token)
    {
        if (changed.Count == 0)
        {
            file.Position = 0;
            file.CopyTo(output);
            return;
        }

        if (file.Length != length || File.GetLastWriteTimeUtc(path).Ticks != timestamp)
            throw new IOException("源文档已更改，请重新打开后再导出。");
        using var writer = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        byte[] buffer = new byte[81_920];
        foreach (var original in zip.Entries.OrderBy(entry => entry.FullName == "mimetype" ? 0 : 1))
        {
            token.ThrowIfCancellationRequested();
            var entry = writer.CreateEntry(original.FullName,
                original.FullName == "mimetype" ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
            entry.LastWriteTime = original.LastWriteTime;
            entry.ExternalAttributes = original.ExternalAttributes;
            using var destination = entry.Open();
            if (changed.TryGetValue(original.FullName, out var updated))
            {
                destination.Write(updated);
                continue;
            }

            using var source = original.Open();
            int count;
            while ((count = source.Read(buffer, 0, buffer.Length)) != 0)
            {
                token.ThrowIfCancellationRequested();
                destination.Write(buffer.AsSpan(0, count));
            }
        }
    }

    internal static byte[] Serialize(XDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream, SaveOptions.DisableFormatting);
        return stream.ToArray();
    }

    public void Dispose()
    {
        zip.Dispose();
        file.Dispose();
    }

    private sealed record Relation(string Part, string Type);
}
