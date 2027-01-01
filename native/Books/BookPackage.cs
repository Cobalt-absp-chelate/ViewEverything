using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Media.Imaging;
using System.Xml;
using System.Xml.Linq;

namespace ViewEverything.Native;

internal abstract class BookPackage
{
    internal readonly record struct Chapter(string Path, string Title);
    internal readonly record struct Content(MarkupNode Markup, IReadOnlyDictionary<string, BitmapSource> Images);

    internal string Title { get; private protected set; } = "";
    internal string Author { get; private protected set; } = "";
    internal IReadOnlyList<Chapter> Chapters { get; private protected set; } = [];
    internal bool Comic { get; private protected set; }

    internal abstract Content Read(int chapter, CancellationToken token);

    internal static BookPackage Open(string path, CancellationToken token,string format) => format switch
    {
        ".md" => new MarkdownBook(path,token),
        ".fb2" => FictionBook.OpenFile(path, token),
        ".mobi" or ".prc" => MobiBook.OpenFile(path, token),
        ".cbz" => ArchiveBook.OpenComic(path, token),
        _ => ArchiveBook.OpenEpub(path, token)
    };

    internal static string LocalName(XElement element) => element.Name.LocalName;
    internal static string Attribute(XElement element, string name) => element.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value ?? "";

    internal static XDocument ReadXml(Stream stream, long limit)
    {
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
            MaxCharactersInDocument = limit
        });
        return XDocument.Load(reader, LoadOptions.None);
    }

    internal static string? Resolve(string current, string reference)
    {
        string value = reference.Split('#', '?')[0].Trim();
        if (value.Length == 0) return current.Length > 0 && reference.StartsWith('#') ? current : null;
        if (value.Contains('\\') || value.Contains(':') || value.StartsWith('/')) return null;

        value = Uri.UnescapeDataString(value);
        if (value.Contains('\\') || value.Contains(':') || value.Contains('\0') || value.StartsWith('/')) return null;
        var output = new List<string>();
        int slash = current.LastIndexOf('/');
        if (slash >= 0) output.AddRange(current[..slash].Split('/'));
        foreach (string part in value.Split('/'))
        {
            if (part is "" or ".") continue;
            if (part == "..")
            {
                if (output.Count == 0) return null;
                output.RemoveAt(output.Count - 1);
            }
            else output.Add(part);
        }
        return output.Count == 0 ? null : string.Join('/', output);
    }

    protected static Content LoadContent(MarkupNode root, Func<string, byte[]?> load, CancellationToken token)
    {
        var images = new Dictionary<string, BitmapSource>(StringComparer.Ordinal);
        var references = root.Descendants().Select(NativeMarkup.ImageReference).OfType<string>()
            .Distinct(StringComparer.Ordinal).Take(64);
        long total = 0;
        foreach (string reference in references)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (load(reference) is not { Length: > 0 } bytes) continue;
                total += bytes.Length;
                if (total > 56L * 1024 * 1024) break;
                images[reference] = NativeMarkup.DecodeImage(bytes);
            }
            catch (Exception error) when (error is IOException or NotSupportedException or ArgumentException or System.Runtime.InteropServices.COMException) { }
        }
        return new Content(root, images);
    }

    private sealed class ArchiveBook(string path) : BookPackage
    {
        private const int MaxXml = 12 * 1024 * 1024;
        private const int MaxImage = 24 * 1024 * 1024;
        private sealed record Item(string? Path, string Type, string Properties, string Fallback);

        internal static ArchiveBook OpenEpub(string path, CancellationToken token)
        {
            using var zip = ZipFile.OpenRead(path);
            var container = XmlEntry(zip, "META-INF/container.xml") ?? throw new InvalidDataException("EPUB 缺少容器目录。");
            string packagePath = container.Descendants().Where(element => LocalName(element) == "rootfile")
                .Select(element => Attribute(element, "full-path")).FirstOrDefault(value => value.Length > 0)
                ?? throw new InvalidDataException("EPUB 缺少内容清单。");
            var package = XmlEntry(zip, packagePath) ?? throw new InvalidDataException("无法读取 EPUB 内容清单。");
            XElement root = package.Root ?? throw new InvalidDataException("无效的 EPUB 内容清单。");
            XElement manifest = root.Elements().FirstOrDefault(element => LocalName(element) == "manifest")
                ?? throw new InvalidDataException("EPUB 缺少资源清单。");
            XElement spine = root.Elements().FirstOrDefault(element => LocalName(element) == "spine")
                ?? throw new InvalidDataException("EPUB 缺少阅读顺序。");

            var items = new Dictionary<string, Item>(StringComparer.Ordinal);
            foreach (XElement element in manifest.Elements().Take(20_000))
            {
                token.ThrowIfCancellationRequested();
                items.TryAdd(Attribute(element, "id"), new Item(
                    Resolve(packagePath, Attribute(element, "href")), Attribute(element, "media-type"),
                    Attribute(element, "properties"), Attribute(element, "fallback")));
            }
            var titles = ReadNavTitles(zip, items.Values.FirstOrDefault(item =>
                item.Properties.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("nav"))?.Path);
            if (items.TryGetValue(Attribute(spine, "toc"), out var ncx) && ncx.Path is string ncxPath)
                ReadNcxTitles(zip, ncxPath, titles);

            var chapters = new List<Chapter>();
            foreach (XElement entry in spine.Elements().Where(element => LocalName(element) == "itemref").Take(10_000))
            {
                token.ThrowIfCancellationRequested();
                string id = Attribute(entry, "idref");
                for (int fallback = 0; fallback < 12 && items.TryGetValue(id, out var item); fallback++)
                {
                    if (item.Path is string part && (item.Type is "application/xhtml+xml" or "text/html"
                        || Path.GetExtension(part).ToLowerInvariant() is ".html" or ".htm" or ".xhtml") && zip.GetEntry(part) != null)
                    {
                        chapters.Add(new Chapter(part, titles.GetValueOrDefault(part, Path.GetFileNameWithoutExtension(part))));
                        break;
                    }
                    id = item.Fallback;
                    if (id.Length == 0) break;
                }
            }

            if (chapters.Count == 0) throw new InvalidDataException("找不到可阅读的 EPUB 章节。");
            var metadata = root.Elements().FirstOrDefault(element => LocalName(element) == "metadata");
            return new ArchiveBook(path)
            {
                Title = metadata?.Elements().FirstOrDefault(element => LocalName(element) == "title")?.Value.Trim() ?? Path.GetFileNameWithoutExtension(path),
                Author = string.Join("、", metadata?.Elements().Where(element => LocalName(element) == "creator")
                    .Select(element => element.Value.Trim()).Where(author => author.Length > 0) ?? []),
                Chapters = chapters
            };
        }

        internal static ArchiveBook OpenComic(string path, CancellationToken token)
        {
            using var zip = ZipFile.OpenRead(path);
            bool IsPage(ZipArchiveEntry entry)
            {
                token.ThrowIfCancellationRequested();
                using var input=entry.Open();
                Span<byte> header=stackalloc byte[64];
                int count=input.ReadAtLeast(header,header.Length,false);
                return ImageFormats.Detect(header[..count],"") is ".jpg" or ".png" or ".gif" or ".bmp" or ".webp" or ".tiff";
            }
            var pages = zip.Entries.Where(entry => entry.Length is > 0 and <= MaxImage
                && !entry.FullName.StartsWith("__MACOSX/", StringComparison.Ordinal)
                && !Path.GetFileName(entry.FullName).StartsWith('.')
                && IsPage(entry))
                .OrderBy(entry => NumberSortKey(entry.FullName), StringComparer.OrdinalIgnoreCase)
                .Take(10_000).Select(entry => new Chapter(entry.FullName, Path.GetFileNameWithoutExtension(entry.Name))).ToArray();
            token.ThrowIfCancellationRequested();
            if (pages.Length == 0) throw new InvalidDataException("找不到可显示的漫画页面。");
            return new ArchiveBook(path)
            {
                Title = Path.GetFileNameWithoutExtension(path),
                Chapters = pages,
                Comic = true
            };
        }

        internal override Content Read(int chapter, CancellationToken token)
        {
            using var zip = ZipFile.OpenRead(path);
            string entry = Chapters[chapter].Path;
            if (Comic)
            {
                var root = new MarkupNode("document");
                var image = new MarkupNode("img");
                image.Attributes.Add("src", entry);
                image.Attributes.Add("alt", Chapters[chapter].Title);
                root.Children.Add(image);
                return LoadContent(root, reference => Bytes(zip, reference, MaxImage), token);
            }
            byte[] chapterBytes = Bytes(zip, entry, MaxXml) ?? throw new InvalidDataException("无法读取 EPUB 章节。");
            string markup = RichTextFiles.Decode(chapterBytes);
            return LoadContent(NativeMarkup.Parse(markup, token), reference =>
                Resolve(entry, reference) is string resolved ? Bytes(zip, resolved, MaxImage) : null, token);
        }

        private static Dictionary<string, string> ReadNavTitles(ZipArchive zip, string? path)
        {
            var titles = new Dictionary<string, string>(StringComparer.Ordinal);
            if (path is null) return titles;
            try
            {
                if (Bytes(zip, path, MaxXml) is not byte[] bytes) return titles;
                MarkupNode root = NativeMarkup.Parse(RichTextFiles.Decode(bytes));
                foreach (var link in root.Descendants().Where(node => node.Name == "a"))
                    if (Resolve(path, link.Attribute("href")) is string resolved)
                        AddTitle(titles, resolved, string.Concat(link.Descendants().Where(node => node.Name == "#text").Select(node => node.Text)));
            }
            catch (Exception error) when (error is IOException or XmlException or RegexMatchTimeoutException) { }
            return titles;
        }

        private static void ReadNcxTitles(ZipArchive zip, string path, Dictionary<string, string> titles)
        {
            try
            {
                if (XmlEntry(zip, path) is not XDocument ncx) return;
                foreach (var point in ncx.Descendants().Where(element => LocalName(element) == "navPoint"))
                {
                    var target = point.Elements().FirstOrDefault(element => LocalName(element) == "content");
                    string title = point.Elements().FirstOrDefault(element => LocalName(element) == "navLabel")?.Value ?? "";
                    if (target is not null && Resolve(path, Attribute(target, "src")) is string resolved) AddTitle(titles, resolved, title);
                }
            }
            catch (Exception error) when (error is IOException or XmlException) { }
        }

        private static void AddTitle(Dictionary<string, string> titles, string path, string title)
        {
            title = title.Trim();
            if (title.Length > 0) titles.TryAdd(path, title);
        }

        private static byte[]? Bytes(ZipArchive zip, string path, int limit)
        {
            if (zip.GetEntry(path) is not { Length: > 0 } entry || entry.Length > limit) return null;
            using var stream = entry.Open();
            byte[] bytes = new byte[entry.Length];
            stream.ReadExactly(bytes);
            return bytes;
        }

        private static XDocument? XmlEntry(ZipArchive zip, string path)
        {
            if (zip.GetEntry(path) is not { Length: > 0 and <= MaxXml } entry) return null;
            using var stream = entry.Open();
            return ReadXml(stream, MaxXml);
        }

        private static string NumberSortKey(string value) => Regex.Replace(value, "[0-9]+",
            match => match.Value.TrimStart('0').PadLeft(25, '0'));
    }

    private sealed class FictionBook : BookPackage
    {
        private readonly XElement[] roots;
        private readonly Dictionary<string, XElement> images;

        private FictionBook(XElement[] roots, Dictionary<string, XElement> images)
        { this.roots = roots; this.images = images; }

        internal static FictionBook OpenFile(string path, CancellationToken token)
        {
            const long limit = 36L * 1024 * 1024;
            using var stream = File.OpenRead(path);
            if (stream.Length > limit) throw new InvalidDataException("FB2 文件过大。");
            var xml = ReadXml(stream, limit);
            token.ThrowIfCancellationRequested();
            var root = xml.Root ?? throw new InvalidDataException("无效的 FB2 文件。");
            var bodies = root.Elements().Where(element => LocalName(element) == "body").ToArray();
            var chapters = bodies.SelectMany(body =>
            {
                XElement[] sections = body.Elements().Where(element => LocalName(element) == "section").ToArray();
                return sections.Length > 0 ? sections : [body];
            }).Take(10_000).ToArray();
            if (chapters.Length == 0) throw new InvalidDataException("找不到可阅读的 FB2 章节。");
            var binaries = new Dictionary<string, XElement>(StringComparer.Ordinal);
            foreach (var binary in root.Elements().Where(element => LocalName(element) == "binary").Take(10_000))
                binaries.TryAdd(Attribute(binary, "id"), binary);

            return new FictionBook(chapters, binaries)
            {
                Title = root.Descendants().FirstOrDefault(element => LocalName(element) == "book-title")?.Value.Trim() ?? Path.GetFileNameWithoutExtension(path),
                Author = string.Join("、", root.Descendants().Where(element => LocalName(element) == "author").Select(author =>
                    string.Join(" ", author.Elements().Where(element => LocalName(element) is "first-name" or "middle-name" or "last-name" or "nickname")
                        .Select(element => element.Value.Trim()))).Where(author => author.Length > 0).Distinct()),
                Chapters = chapters.Select((chapter, index) => new Chapter(index.ToString(CultureInfo.InvariantCulture),
                    chapter.Elements().FirstOrDefault(element => LocalName(element) == "title")?.Value.Trim() is { Length: > 0 } title ? title : $"章节 {index + 1}")).ToArray()
            };
        }

        internal override Content Read(int chapter, CancellationToken token)
        {
            MarkupNode root = ConvertElement(roots[chapter], 0, token);
            return LoadContent(root, reference =>
            {
                if (!reference.StartsWith('#') || !images.TryGetValue(reference[1..], out XElement? item)
                    || item.Value.Length > 28 * 1024 * 1024) return null;
                try { return Convert.FromBase64String(item.Value); }
                catch (FormatException) { return null; }
            }, token);
        }

        private static MarkupNode ConvertElement(XElement source, int depth, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string name = LocalName(source) switch
            {
                "title" => "h2",
                "subtitle" => "h3",
                "emphasis" => "em",
                "strikethrough" => "s",
                "cite" or "epigraph" => "blockquote",
                "poem" or "stanza" => "section",
                "v" or "text-author" => "p",
                "empty-line" => "br",
                "section" or "body" => "section",
                var other => other
            };
            var result = new MarkupNode(name);
            if (depth >= 64) return result;
            foreach (var attribute in source.Attributes().Where(attribute => attribute.Name.LocalName is "href" or "id" or "alt" or "colspan" or "rowspan"))
                result.Attributes.TryAdd(attribute.Name.LocalName, attribute.Value);
            foreach (XNode node in source.Nodes())
            {
                if (node is XText text) result.Children.Add(new MarkupNode("#text", text.Value));
                else if (node is XElement child) result.Children.Add(ConvertElement(child, depth + 1, token));
            }
            return result;
        }
    }

    private sealed class MobiBook(string file, int[] offsets, int imageBase, string[] content) : BookPackage
    {
        internal static MobiBook OpenFile(string path, CancellationToken token)
        {
            using var input = File.OpenRead(path);
            if (input.Length > 512L * 1024 * 1024) throw new InvalidDataException("MOBI 文件过大。");
            byte[] header = ReadPart(input, 0, 78);
            int count = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(76));
            if (count < 2) throw new InvalidDataException("无效的 MOBI 记录。");
            byte[] table = ReadPart(input, 78, count * 8);
            var offsets = new int[count + 1];
            offsets[count] = (int)input.Length;
            for (int i = 0; i < count; i++)
            {
                offsets[i] = BinaryPrimitives.ReadInt32BigEndian(table.AsSpan(i * 8));
                if (offsets[i] < 78 + count * 8 || offsets[i] > input.Length || (i > 0 && offsets[i] < offsets[i - 1]))
                    throw new InvalidDataException("MOBI 记录位置无效。");
            }
            byte[] first = Record(input, offsets, 0, 1024 * 1024);
            if (first.Length < 112 || !first.AsSpan(16, 4).SequenceEqual("MOBI"u8))
                throw new InvalidDataException("无法识别旧版 MOBI 的文件头。");
            if (BinaryPrimitives.ReadUInt16BigEndian(first.AsSpan(12)) != 0)
                throw new InvalidDataException("MOBI 文件受 DRM 保护。");
            int compression = BinaryPrimitives.ReadUInt16BigEndian(first);
            int recordCount = BinaryPrimitives.ReadUInt16BigEndian(first.AsSpan(8));
            int size = BinaryPrimitives.ReadInt32BigEndian(first.AsSpan(4));
            if (size < 1 || size > 32 * 1024 * 1024 || recordCount < 1 || recordCount >= count)
                throw new InvalidDataException("MOBI 文本数据无效或过大。");
            if (compression is not (1 or 2) || BinaryPrimitives.ReadUInt32BigEndian(first.AsSpan(36)) >= 8)
                throw new InvalidDataException("此 MOBI 使用 KF8 或 Huffman 压缩。");

            int image = BinaryPrimitives.ReadInt32BigEndian(first.AsSpan(108));
            int codePage = BinaryPrimitives.ReadInt32BigEndian(first.AsSpan(28));
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            Encoding encoding = codePage is 1252 or 65001 ? Encoding.GetEncoding(codePage) : Encoding.UTF8;
            uint mobiHeaderLength = BinaryPrimitives.ReadUInt32BigEndian(first.AsSpan(20));
            int extra = mobiHeaderLength >= 228 && first.Length >= 244 ? BinaryPrimitives.ReadUInt16BigEndian(first.AsSpan(242)) : 0;
            using var text = new MemoryStream(size);
            for (int i = 1; i <= recordCount && text.Length < size; i++)
            {
                token.ThrowIfCancellationRequested();
                byte[] record = Record(input, offsets, i, 128 * 1024);
                ReadOnlySpan<byte> meaningful = WithoutExtra(record, extra);
                if (compression == 1) text.Write(meaningful[..Math.Min(meaningful.Length, size - (int)text.Length)]);
                else Inflate(meaningful, text, size);
            }
            string full = encoding.GetString(text.GetBuffer(), 0, (int)text.Length);
            string[] pages = Regex.Split(full, @"<mbp:pagebreak\b[^>]*>", RegexOptions.IgnoreCase,
                TimeSpan.FromSeconds(2)).Where(part => part.Trim().Length > 0).Take(10_000).ToArray();
            if (pages.Length == 0) throw new InvalidDataException("MOBI 没有可读文本。");
            string title = encoding.GetString(header.AsSpan(0, 32)).Trim('\0', ' ');
            return new MobiBook(path, offsets, image, pages)
            {
                Title = title.Length > 0 ? title : Path.GetFileNameWithoutExtension(path),
                Chapters = pages.Select((page, index) => new Chapter(index.ToString(CultureInfo.InvariantCulture), $"章节 {index + 1}")).ToArray()
            };
        }

        internal override Content Read(int chapter, CancellationToken token)
        {
            using var stream = File.OpenRead(file);
            return LoadContent(NativeMarkup.Parse(content[chapter], token), reference =>
            {
                if (imageBase < 0 || !int.TryParse(reference, out int offset) || offset < 1
                    || (long)imageBase + offset - 1 >= offsets.Length - 1) return null;
                return Record(stream, offsets, imageBase + offset - 1, 24 * 1024 * 1024);
            }, token);
        }

        private static byte[] Record(Stream stream, int[] offsets, int index, int limit)
        {
            int length = offsets[index + 1] - offsets[index];
            if (length > limit) throw new InvalidDataException("MOBI 记录过大。");
            return ReadPart(stream, offsets[index], length);
        }

        private static byte[] ReadPart(Stream stream, int offset, int length)
        {
            stream.Position = offset;
            byte[] bytes = new byte[length];
            stream.ReadExactly(bytes);
            return bytes;
        }

        private static ReadOnlySpan<byte> WithoutExtra(ReadOnlySpan<byte> input, int flags)
        {
            int length = input.Length;
            for (int tail = flags >> 1; tail != 0; tail >>= 1)
            {
                if ((tail & 1) == 0) continue;
                int size = 0;
                for (int i = 0; i < 4 && i < length; i++)
                {
                    byte value = input[length - 1 - i];
                    size |= (value & 127) << (7 * i);
                    if ((value & 128) != 0) break;
                }
                if (size < 1 || size > length) throw new InvalidDataException("MOBI 记录尾部无效。");
                length -= size;
            }
            if ((flags & 1) != 0 && length > 0) length -= (input[length - 1] & 3) + 1;
            if (length < 0) throw new InvalidDataException("MOBI 记录尾部无效。");
            return input[..length];
        }

        private static void Inflate(ReadOnlySpan<byte> input, MemoryStream output, int limit)
        {
            long blockStart = output.Length;
            for (int i = 0; i < input.Length && output.Length < limit;)
            {
                byte value = input[i++];
                if (value is >= 1 and <= 8)
                {
                    if (i + value > input.Length) throw new InvalidDataException("MOBI 文本记录不完整。");
                    output.Write(input.Slice(i, Math.Min(value, limit - (int)output.Length)));
                    i += value;
                }
                else if (value < 128) output.WriteByte(value);
                else if (value >= 192)
                {
                    output.WriteByte(32);
                    if (output.Length < limit) output.WriteByte((byte)(value ^ 128));
                }
                else
                {
                    if (i >= input.Length) throw new InvalidDataException("MOBI 文本记录不完整。");
                    int packed = (value << 8) | input[i++];
                    int distance = (packed >> 3) & 0x7ff;
                    int count = (packed & 7) + 3;
                    if (distance < 1 || output.Length - distance < blockStart) throw new InvalidDataException("无效的 PalmDOC 反向引用。");
                    for (int j = 0; j < count && output.Length < limit; j++)
                        output.WriteByte(output.GetBuffer()[output.Length - distance]);
                }
            }
        }
    }
}
