using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ViewEverything.Native;

internal sealed class MarkupNode(string name, string text = "")
{
    internal string Name { get; } = name;
    internal string Text { get; } = text;
    internal List<MarkupNode> Children { get; } = [];
    internal Dictionary<string, string> Attributes { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal string Attribute(string name) => Attributes.GetValueOrDefault(name, "");

    internal IEnumerable<MarkupNode> Descendants()
    {
        foreach (var child in Children)
        {
            yield return child;
            foreach (var descendant in child.Descendants()) yield return descendant;
        }
    }
}

internal static class NativeMarkup
{
    private static readonly Regex Tokens = new(
        """<!--[\s\S]*?(?:-->|$)|<![^>]*>|<\?[^>]*>|</?[A-Za-z_][A-Za-z0-9:_-]*(?:"[^"]*"|'[^']*'|[^<>'"])*>|[^<]+|<""",
        RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
    private static readonly Regex Attributes = new(
        """([A-Za-z_:][A-Za-z0-9:_.-]*)(?:\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s"'=<>]+)))?""",
        RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
    private static readonly Regex Space = new("[ \t\r\n\f]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly HashSet<string> Void = new(StringComparer.Ordinal)
        { "img", "image", "br", "hr", "meta", "link", "area", "base", "col", "input", "source", "wbr", "param", "embed", "track" };
    private static readonly HashSet<string> Hidden = new(StringComparer.Ordinal)
        { "head", "script", "style", "iframe", "object", "embed", "video", "audio", "template", "noscript", "title", "textarea", "select" };
    private static readonly HashSet<string> Blocks = new(StringComparer.Ordinal)
        { "p", "div", "article", "section", "main", "nav", "header", "footer", "aside", "figure", "figcaption", "address",
          "h1", "h2", "h3", "h4", "h5", "h6", "ul", "ol", "li", "dl", "dt", "dd", "blockquote", "pre",
          "table", "thead", "tbody", "tfoot", "tr", "td", "th", "hr", "center" };

    internal static MarkupNode Parse(string source, CancellationToken token = default)
    {
        var root = new MarkupNode("document");
        var open = new List<MarkupNode> { root };
        string? ignored = null;
        int count = 0;
        foreach (Match tokenMatch in Tokens.Matches(source))
        {
            if ((++count & 1023) == 0) token.ThrowIfCancellationRequested();
            if (count > 200_000) throw new InvalidDataException("文档包含过多的 HTML 节点。");
            string value = tokenMatch.Value;
            if (value.StartsWith("<!", StringComparison.Ordinal) || value.StartsWith("<?", StringComparison.Ordinal)) continue;

            if (value.Length < 2 || value[0] != '<')
            {
                if (ignored is null)
                {
                    string text = WebUtility.HtmlDecode(value);
                    if (text.Length > 0) open[^1].Children.Add(new MarkupNode("#text", text));
                }
                continue;
            }

            bool endTag = value[1] == '/';
            int start = endTag ? 2 : 1;
            int end = start;
            while (end < value.Length && (char.IsAsciiLetterOrDigit(value[end]) || value[end] is '_' or '-' or ':')) end++;
            string tag = value[start..end].ToLowerInvariant();
            tag = tag[(tag.IndexOf(':') + 1)..];
            if (ignored is not null)
            {
                if (endTag && tag == ignored) ignored = null;
                continue;
            }

            if (endTag)
            {
                int index = open.FindLastIndex(node => node.Name == tag);
                if (index > 0) open.RemoveRange(index, open.Count - index);
                continue;
            }

            bool selfClosing = Void.Contains(tag) || value.EndsWith("/>", StringComparison.Ordinal);
            if (Hidden.Contains(tag))
            {
                if (!selfClosing) ignored = tag;
                continue;
            }

            if (Blocks.Contains(tag) && open[^1].Name == "p") open.RemoveAt(open.Count - 1);
            if (tag is "li" or "tr" or "td" or "th")
            {
                for (int i = open.Count - 1; i > 0; i--)
                {
                    if (tag is "li" ? open[i].Name is "ul" or "ol" : open[i].Name == (tag is "tr" ? "table" : "tr")) break;
                    if (open[i].Name == tag || (tag is "td" or "th") && open[i].Name is "td" or "th")
                    {
                        open.RemoveRange(i, open.Count - i);
                        break;
                    }
                }
            }

            if(tag=="input" && value.Contains("checkbox",StringComparison.OrdinalIgnoreCase)){
                open[^1].Children.Add(new MarkupNode("#text",value.Contains("checked",StringComparison.OrdinalIgnoreCase)?"☑ ":"☐ "));
                continue;
            }
            var parsed = new MarkupNode(tag);
            foreach (Match attribute in Attributes.Matches(value[end..^1]))
            {
                string key = attribute.Groups[1].Value.ToLowerInvariant();
                string raw = attribute.Groups[2].Success ? attribute.Groups[2].Value
                    : attribute.Groups[3].Success ? attribute.Groups[3].Value : attribute.Groups[4].Value;
                if (key is "id" or "name" or "href" or "xlink:href" or "src" or "alt" or "title" or "recindex"
                    or "lang" or "dir" or "colspan" or "rowspan" or "align" or "style" or "start")
                    parsed.Attributes.TryAdd(key, WebUtility.HtmlDecode(raw));
            }
            open[^1].Children.Add(parsed);
            if (!selfClosing && open.Count < 64) open.Add(parsed);
        }
        return root;
    }

    internal sealed record Page(FlowDocument Document, Dictionary<string, FrameworkContentElement> Anchors,
        IReadOnlyList<Image> Images, bool Comic);

    internal static Page Render(MarkupNode root, IReadOnlyDictionary<string, BitmapSource>? images,
        Action<string>? link = null, bool comic = false)
    {
        var doc = new FlowDocument
        {
            FontFamily = new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI"),
            FontSize = comic ? 15 : 17,
            PagePadding = comic ? new Thickness(6, 10, 6, 10) : new Thickness(26, 19, 26, 35),
            ColumnWidth = double.PositiveInfinity,
        };
        doc.SetResourceReference(TextElement.ForegroundProperty, "Ink");
        var renderer = new Renderer(images, link, comic);
        var body = root.Descendants().FirstOrDefault(node => node.Name == "body") ?? root;
        renderer.WriteBlocks(body.Children, doc.Blocks, 0);
        return new Page(doc, renderer.Anchors, renderer.Images, comic);
    }

    internal static void FitImages(Page? page, FlowDocumentScrollViewer viewer)
    {
        if (viewer.ActualWidth > 0) FitImages(page, viewer.ActualWidth, viewer.Zoom);
    }

    internal static void FitImages(Page? page, double viewportWidth, double zoom)
    {
        if (page is null || viewportWidth <= 0) return;
        var margin = page.Document.PagePadding;
        double width = Math.Max(16, (viewportWidth - 20) * 100 / zoom - margin.Left - margin.Right);
        foreach (Image image in page.Images)
            if (image.Source is BitmapSource bitmap)
                FitImage(image, bitmap, Math.Min(page.Comic ? 950 : 700, width), page.Comic ? 1400 : 590);
    }

    private static void FitImage(Image image, BitmapSource bitmap, double width, double height)
    {
        double scale = Math.Min(1, Math.Min(width / bitmap.Width, height / bitmap.Height));
        image.Width = bitmap.Width * scale;
        image.Height = bitmap.Height * scale;
    }

    internal static string? ImageReference(MarkupNode node)
    {
        if (node.Name is not ("img" or "image")) return null;
        foreach (string key in new[] { "src", "href", "xlink:href", "recindex" })
        {
            string src = node.Attribute(key);
            if (src.Length > 0) return src;
        }
        return null;
    }

    internal static void BringAnchorIntoView(FlowDocumentScrollViewer viewer, FrameworkContentElement target)
    {
        if (target is not TextElement text) return;
        viewer.UpdateLayout();
        var pointer = text.ContentStart.GetNextInsertionPosition(LogicalDirection.Forward) ?? text.ContentStart;
        var rect = pointer.GetCharacterRect(LogicalDirection.Forward);
        if (!rect.IsEmpty && viewer.Template.FindName("PART_ContentHost", viewer) is ScrollViewer scroll)
            scroll.ScrollToVerticalOffset(Math.Max(0, scroll.VerticalOffset + rect.Top - 18));
    }

    internal static BitmapSource DecodeImage(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        var first = decoder.Frames[0];
        if (first.PixelWidth < 1 || first.PixelHeight < 1 || (long)first.PixelWidth * first.PixelHeight > 60_000_000)
            throw new InvalidDataException("图片尺寸过大。");

        stream.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = Math.Min(first.PixelWidth, 1800);
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private sealed class Renderer(IReadOnlyDictionary<string, BitmapSource>? images, Action<string>? link, bool comic)
    {
        internal Dictionary<string, FrameworkContentElement> Anchors { get; } = new(StringComparer.Ordinal);
        internal List<Image> Images { get; } = [];
        private static readonly FontFamily Code = new("Cascadia Mono, Consolas");

        internal void WriteBlocks(IEnumerable<MarkupNode> source, BlockCollection target, int depth)
        {
            if (depth > 64) return;
            Paragraph? paragraph = null;
            foreach (var node in source)
            {
                if (Blocks.Contains(node.Name))
                {
                    paragraph = null;
                    Block value = BlockFrom(node, depth + 1);
                    Anchor(node, value);
                    target.Add(value);
                }
                else if (node.Name == "#text" && string.IsNullOrWhiteSpace(node.Text) && paragraph is null)
                {
                    continue;
                }
                else
                {
                    if (paragraph is null)
                    {
                        paragraph = NewParagraph();
                        target.Add(paragraph);
                    }
                    WriteInline(node, paragraph.Inlines, depth + 1);
                }
            }
            if (target.Count == 0) target.Add(NewParagraph());
        }

        private Block BlockFrom(MarkupNode node, int depth)
        {
            switch (node.Name)
            {
                case "ol":
                case "ul":
                    var list = new System.Windows.Documents.List
                    {
                        MarkerStyle = node.Name == "ol" ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
                        Margin = new Thickness(18, 4, 0, 12)
                    };
                    if (int.TryParse(node.Attribute("start"), out int start) && start > 0) list.StartIndex = start;
                    foreach (var item in node.Children.Where(item => item.Name == "li"))
                    {
                        var listItem = new ListItem();
                        WriteBlocks(item.Children, listItem.Blocks, depth + 1);
                        Anchor(item, listItem);
                        list.ListItems.Add(listItem);
                    }
                    if (list.ListItems.Count > 0) return list;
                    return ItemsAsSection(node, depth);
                case "table":
                    return MakeTable(node, depth);
                case "hr":
                    var rule = new BlockUIContainer(new Border { Height = 1, Margin = new Thickness(0, 5, 0, 5) });
                    ((Border)rule.Child).SetResourceReference(Border.BackgroundProperty, "Line");
                    return rule;
                case "blockquote":
                    var quote = ItemsAsSection(node, depth);
                    quote.Margin = new Thickness(18, 6, 0, 7);
                    quote.Padding = new Thickness(12, 0, 0, 0);
                    quote.BorderThickness = new Thickness(2, 0, 0, 0);
                    quote.SetResourceReference(Block.BorderBrushProperty, "Accent");
                    return quote;
                case "pre":
                    var code = NewParagraph();
                    code.FontFamily = Code;
                    code.FontSize = 14;
                    code.Padding = new Thickness(10);
                    code.SetResourceReference(TextElement.BackgroundProperty, "Canvas");
                    code.Inlines.Add(new Run(string.Concat(node.Descendants().Where(n => n.Name == "#text").Select(n => n.Text))));
                    return code;
                case "h1": case "h2": case "h3": case "h4": case "h5": case "h6":
                    var heading = NewParagraph();
                    heading.FontSize = node.Name[1] switch { '1' => 32, '2' => 26, '3' => 21, _ => 18 };
                    heading.FontWeight = FontWeights.SemiBold;
                    heading.Margin = new Thickness(0, 10, 0, 10);
                    WriteInlines(node.Children, heading.Inlines, depth);
                    return heading;
                case "p":
                case "figcaption":
                case "dt":
                case "address":
                    var p = NewParagraph();
                    ApplyAlignment(node, p);
                    if (node.Name == "figcaption") p.SetResourceReference(TextElement.ForegroundProperty, "Muted");
                    if (node.Name == "dt") p.FontWeight = FontWeights.SemiBold;
                    WriteInlines(node.Children, p.Inlines, depth);
                    return p;
                default:
                    var section = ItemsAsSection(node, depth);
                    if (node.Name == "center") section.TextAlignment = TextAlignment.Center;
                    return section;
            }
        }

        private Section ItemsAsSection(MarkupNode node, int depth)
        {
            var section = new Section();
            ApplyAlignment(node, section);
            WriteBlocks(node.Children, section.Blocks, depth);
            return section;
        }

        private Block MakeTable(MarkupNode node, int depth)
        {
            var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 6, 0, 14) };
            var group = new TableRowGroup();
            table.RowGroups.Add(group);
            var rows = node.Children.SelectMany(row => row.Name is "thead" or "tbody" or "tfoot" ? row.Children : [row]);
            int columns = 0;
            foreach (var rowNode in rows.Where(row => row.Name == "tr").Take(1_000))
            {
                var row = new TableRow();
                int rowColumns = 0;
                foreach (var cell in rowNode.Children.Where(cell => cell.Name is "th" or "td").Take(100))
                {
                    var value = new TableCell { Padding = new Thickness(7, 4, 7, 4), BorderThickness = new Thickness(0.5) };
                    value.SetResourceReference(TableCell.BorderBrushProperty, "Line");
                    if (cell.Name == "th")
                    {
                        value.FontWeight = FontWeights.SemiBold;
                        value.SetResourceReference(TextElement.BackgroundProperty, "Canvas");
                    }
                    value.ColumnSpan = int.TryParse(cell.Attribute("colspan"), out int cs) ? Math.Clamp(cs, 1, 32) : 1;
                    value.RowSpan = int.TryParse(cell.Attribute("rowspan"), out int rs) ? Math.Clamp(rs, 1, 64) : 1;
                    rowColumns += value.ColumnSpan;
                    WriteBlocks(cell.Children, value.Blocks, depth + 1);
                    if (value.Blocks.FirstBlock is Paragraph p) p.Margin = new Thickness(0);
                    row.Cells.Add(value);
                }
                if (row.Cells.Count > 0) group.Rows.Add(row);
                columns = Math.Max(columns, rowColumns);
            }
            for (int i = 0; i < columns; i++) table.Columns.Add(new TableColumn());
            return columns > 0 ? table : NewParagraph();
        }

        private void WriteInlines(IEnumerable<MarkupNode> items, InlineCollection target, int depth)
        {
            foreach (var item in items) WriteInline(item, target, depth);
        }

        private void WriteInline(MarkupNode node, InlineCollection target, int depth)
        {
            if (depth > 64) return;
            if (node.Name == "#text")
            {
                target.Add(new Run(Space.Replace(node.Text, " ")));
                return;
            }
            if (node.Name == "br")
            {
                target.Add(new LineBreak());
                return;
            }
            if (ImageReference(node) is string src)
            {
                if (images?.TryGetValue(src, out var bitmap) == true)
                {
                    var image = new Image { Source = bitmap, Stretch = Stretch.Uniform };
                    if (node.Attribute("alt") is { Length: > 0 } alt)
                        System.Windows.Automation.AutomationProperties.SetName(image, alt);
                    FitImage(image, bitmap, comic ? 950 : 700, comic ? 1400 : 590);
                    Images.Add(image);
                    target.Add(new InlineUIContainer(image) { BaselineAlignment = BaselineAlignment.Center });
                }
                else if (node.Attribute("alt") is { Length: > 0 } alt) target.Add(new Run("［" + alt + "］"));
                return;
            }

            Span span = node.Name switch
            {
                "strong" or "b" => new Bold(),
                "i" or "em" or "cite" => new Italic(),
                "u" or "ins" => new Underline(),
                "sup" => new Span { BaselineAlignment = BaselineAlignment.Superscript, FontSize = 11 },
                "sub" => new Span { BaselineAlignment = BaselineAlignment.Subscript, FontSize = 11 },
                "code" or "kbd" or "samp" => new Span { FontFamily = Code },
                "s" or "del" => new Span { TextDecorations = TextDecorations.Strikethrough },
                "a" when link is not null && node.Attribute("href") is { Length: > 0 } href => Link(href, link),
                _ => new Span()
            };
            if(node.Name is "mark" or "code")span.SetResourceReference(TextElement.BackgroundProperty,"Selection");
            WriteInlines(node.Children, span.Inlines, depth + 1);
            if (Blocks.Contains(node.Name)) span.Inlines.Add(new LineBreak());
            Anchor(node, span);
            target.Add(span);
        }

        private static Hyperlink Link(string href, Action<string> click)
        {
            var hyperlink = new Hyperlink();
            hyperlink.SetResourceReference(TextElement.ForegroundProperty, "Accent");
            hyperlink.Click += (_, _) => click(href);
            return hyperlink;
        }

        private void Anchor(MarkupNode node, FrameworkContentElement element)
        {
            string id = node.Attribute("id");
            if (id.Length == 0) id = node.Attribute("name");
            if (id.Length > 0) Anchors.TryAdd(id, element);
        }

        private static Paragraph NewParagraph() => new() { Margin = new Thickness(0, 0, 0, 10) };

        private static void ApplyAlignment(MarkupNode node, Block block)
        {
            string alignment = node.Attribute("align");
            if (alignment.Length == 0)
            {
                foreach (string style in node.Attribute("style").Split(';'))
                {
                    string[] pair = style.Split(':', 2, StringSplitOptions.TrimEntries);
                    if (pair.Length == 2 && string.Equals(pair[0], "text-align", StringComparison.OrdinalIgnoreCase))
                    { alignment = pair[1]; break; }
                }
            }
            if (alignment.ToLowerInvariant() is "center") block.TextAlignment = TextAlignment.Center;
            if (alignment.ToLowerInvariant() is "right") block.TextAlignment = TextAlignment.Right;
            if (alignment.ToLowerInvariant() is "justify") block.TextAlignment = TextAlignment.Justify;
        }
    }
}
