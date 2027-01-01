using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

namespace ViewEverything.Native;

internal sealed record OfficeTextStyle(double? Size = null, string? Font = null, Color? Color = null,
    bool? Bold = null, bool? Italic = null, bool? Underline = null, TextAlignment? Align = null,
    double? Before = null, double? After = null, double? Left = null, double? Right = null,
    double? Indent = null, double? Line = null, Color? Background = null, bool? BreakBefore = null)
{
    internal OfficeTextStyle Overlay(OfficeTextStyle next) => new(next.Size ?? Size, next.Font ?? Font,
        next.Color ?? Color, next.Bold ?? Bold, next.Italic ?? Italic, next.Underline ?? Underline,
        next.Align ?? Align, next.Before ?? Before, next.After ?? After, next.Left ?? Left,
        next.Right ?? Right, next.Indent ?? Indent, next.Line ?? Line, next.Background ?? Background,
        next.BreakBefore ?? BreakBefore);
}

internal sealed class OfficeText(string part, XObject source)
{
    internal string Part { get; } = part;
    internal string Original { get; } = source is XText text ? text.Value : ((XElement)source).Value;
    internal string Value
    {
        get => source is XText text ? text.Value : ((XElement)source).Value;
        set
        {
            if (source is XText text)
                text.Value = value;
            else if (source is XElement element)
            {
                element.Value = value;
                if (value.Length > 0 && (char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1])))
                    element.SetAttributeValue(XNamespace.Xml + "space", "preserve");
            }
        }
    }
}

internal abstract record OfficeBlock;
internal sealed record OfficeInline(string Text, OfficeTextStyle Style, OfficeText? Editable = null,
    BitmapSource? Image = null, double Width = 0, double Height = 0, bool Break = false, bool PageBreak = false)
{
    internal string Value => Editable?.Value ?? Text;
}
internal sealed record OfficeParagraph(OfficeTextStyle Style, IReadOnlyList<OfficeInline> Inlines, string Prefix = "",
    bool PageBreak = false) : OfficeBlock;
internal sealed record OfficeTable(IReadOnlyList<OfficeRow> Rows, IReadOnlyList<double> Widths) : OfficeBlock;
internal sealed record OfficeRow(IReadOnlyList<OfficeCell> Cells);
internal sealed record OfficeCell(IReadOnlyList<OfficeBlock> Blocks, int Span = 1, int Rows = 1, Color? Fill = null);
internal sealed record OfficeShape(Rect Bounds, double Rotate, string Geometry, Color? Fill, Color? Stroke,
    double Line, IReadOnlyList<OfficeBlock> Blocks, BitmapSource? Image, Thickness Padding, bool FlipX = false, bool FlipY = false,
    VerticalAlignment Vertical = VerticalAlignment.Top, Rect? ImageCrop = null);
internal sealed record OfficeSlide(string Label, Size Size, Color Background, IReadOnlyList<OfficeShape> Shapes);

internal sealed partial class OfficeModel : IDisposable
{
    internal OfficeKind Kind { get; }
    internal IReadOnlyList<OfficeBlock> Blocks { get; private set; } = [];
    internal IReadOnlyList<OfficeSlide> Slides { get; private set; } = [];
    internal Size Page { get; private set; } = new(816, 1056);
    internal Thickness Margins { get; private set; } = new(72, 72, 72, 72);
    internal OfficePackage Package { get; }
    internal List<OfficeText> Texts { get; } = [];
    internal bool IsSlides => Kind is OfficeKind.PowerPoint or OfficeKind.Impress;
    internal bool Partial { get; private set; }
    private readonly CancellationToken token;
    private readonly Dictionary<string, XElement> wordStyles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, XElement> odfStyles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, XElement> odfMasters = new(StringComparer.Ordinal);
    private readonly Dictionary<string, XElement> wordNumbering = new(StringComparer.Ordinal);
    private readonly Dictionary<string, XElement> wordAbstract = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> listCounters = new(StringComparer.Ordinal);
    private OfficeTextStyle wordDefaults = new(Size: 15, Font: "Calibri", After: 8);
    private OfficeTextStyle odfDefaults = new(Size: 15, Font: "Calibri", After: 6);
    private const int MaxBlocks = 24_000;
    private const int MaxSlides = 240;
    private int blockCount;

    private OfficeModel(string path, CancellationToken token,string format)
    {
        this.token = token;
        Kind = format switch
        {
            ".docx" or ".docm" or ".dotx" or ".dotm" => OfficeKind.Word,
            ".odt" or ".ott" => OfficeKind.Writer,
            ".pptx" or ".pptm" or ".ppsx" or ".ppsm" or ".potx" or ".potm" => OfficeKind.PowerPoint,
            ".odp" or ".otp" => OfficeKind.Impress,
            _ => throw new NotSupportedException("不支持这种办公文档格式。")
        };
        Package = new OfficePackage(path);
    }

    internal static OfficeModel Load(string path, CancellationToken token,string format)
    {
        var model = new OfficeModel(path, token,format);
        try
        {
            switch (model.Kind)
            {
                case OfficeKind.Word: model.ReadWord(); break;
                case OfficeKind.Writer: model.ReadOdf(slides: false); break;
                case OfficeKind.PowerPoint: model.ReadPowerPoint(); break;
                case OfficeKind.Impress: model.ReadOdf(slides: true); break;
            }
            return model;
        }
        catch
        {
            model.Dispose();
            throw;
        }
    }

    private bool CountBlock()
    {
        token.ThrowIfCancellationRequested();
        if (blockCount++ < MaxBlocks)
            return true;
        Partial = true;
        return false;
    }

    private OfficeText Text(string part, XObject source)
    {
        var item = new OfficeText(part, source);
        Texts.Add(item);
        return item;
    }

    private void ReadWord()
    {
        string part = Package.MainPart("word/document.xml");
        var content = Package.Xml(part)?.Root.Child("body") ?? throw new InvalidDataException("找不到 Word 文档正文。");
        var styles = Package.Xml(Package.RelatedType(part, "styles") ?? "word/styles.xml")?.Root;
        foreach (var style in styles.Children("style"))
        {
            if (style.Attr("styleId") is { } id)
                wordStyles[id] = style;
        }
        wordDefaults = wordDefaults.Overlay(WordStyle(styles.Child("docDefaults").Child("pPrDefault").Child("pPr")))
            .Overlay(WordStyle(styles.Child("docDefaults").Child("rPrDefault").Child("rPr")));
        var defaultParagraph = styles.Children("style").FirstOrDefault(style =>
            style.Attr("type") == "paragraph" && style.Attr("default") is "1" or "true");
        wordDefaults = wordDefaults.Overlay(WordNamedStyle(defaultParagraph.Attr("styleId"), 0));
        var numbering = Package.Xml(Package.RelatedType(part, "numbering") ?? "word/numbering.xml")?.Root;
        foreach (var number in numbering.Children("num"))
        {
            if (number.Attr("numId") is { } id)
                wordNumbering[id] = number;
        }
        foreach (var number in numbering.Children("abstractNum"))
        {
            if (number.Attr("abstractNumId") is { } id)
                wordAbstract[id] = number;
        }
        var section = content.Child("sectPr") ?? content.Find("sectPr").FirstOrDefault();
        var size = section.Child("pgSz");
        Page = StableSize(Twip(size.Attr("w"), Page.Width), Twip(size.Attr("h"), Page.Height), Page);
        var margin = section.Child("pgMar");
        Margins = MarginsFor(Page, Twip(margin.Attr("left"), 72), Twip(margin.Attr("top"), 72),
            Twip(margin.Attr("right"), 72), Twip(margin.Attr("bottom"), 72));
        Blocks = WordBlocks(part, content, 0).ToArray();
    }

    private IEnumerable<OfficeBlock> WordBlocks(string part, XElement content, int depth)
    {
        if (depth > 35)
        {
            Partial = true;
            yield break;
        }
        foreach (var element in content.Elements())
        {
            if (!CountBlock())
                yield break;
            switch (element.Name.LocalName)
            {
                case "p":
                    foreach (var paragraph in SplitPageBreaks(WordParagraph(part, element)))
                        yield return paragraph;
                    break;
                case "tbl":
                    var widths = element.Child("tblGrid").Children("gridCol").Select(column => Twip(column.Attr("w"), 90)).ToArray();
                    var rows = element.Children("tr").Take(600).Select(row => new OfficeRow(row.Children("tc").Take(120)
                        .Select(cell =>
                        {
                            var properties = cell.Child("tcPr");
                            return new OfficeCell(WordBlocks(part, cell, depth + 1).ToArray(),
                                Limit(properties.Child("gridSpan").Attr("val"), 1, 120, 1),
                                Fill: OfficeXml.Color(properties.Child("shd").Attr("fill")));
                        }).ToArray())).ToArray();
                    yield return new OfficeTable(rows, widths);
                    break;
                case "sdt":
                    if (element.Child("sdtContent") is { } nested)
                    foreach (var block in WordBlocks(part, nested, depth + 1))
                        yield return block;
                    break;
                case "customXml":
                case "ins":
                    foreach (var block in WordBlocks(part, element, depth + 1))
                        yield return block;
                    break;
            }
        }
    }

    private OfficeParagraph WordParagraph(string part, XElement paragraph)
    {
        var properties = paragraph.Child("pPr");
        var style = wordDefaults.Overlay(WordNamedStyle(properties.Child("pStyle").Attr("val"), 0))
            .Overlay(WordStyle(properties));
        string prefix = WordBullet(properties, out int level);
        if (prefix.Length > 0)
            style = style with { Left = Math.Max(level * 23 + 16, style.Left ?? 0), Indent = Math.Min(-12, style.Indent ?? 0) };

        var inlines = new List<OfficeInline>();
        foreach (var run in paragraph.Find("r").Where(run => run.Name.Namespace == paragraph.Name.Namespace &&
            !run.Ancestors().TakeWhile(a => a != paragraph)
            .Any(ancestor => ancestor.Name.LocalName is "p" or "del" or "moveFrom")))
        {
            var runProperties = run.Child("rPr");
            var format = style.Overlay(WordNamedStyle(runProperties.Child("rStyle").Attr("val"), 0))
                .Overlay(WordStyle(runProperties));
            foreach (var element in run.Elements())
            {
                if (element.Name.LocalName == "t")
                    inlines.Add(new OfficeInline("", format, Text(part, element)));
                else if (element.Name.LocalName == "tab")
                    inlines.Add(new OfficeInline("\t", format));
                else if (element.Name.LocalName is "br" or "cr")
                    inlines.Add(new OfficeInline("", format, Break: true, PageBreak: element.Attr("type") == "page"));
                else if (element.Name.LocalName == "noBreakHyphen")
                    inlines.Add(new OfficeInline("\u2011", format));
                else if (element.Name.LocalName is "drawing" or "pict")
                {
                    string? id = element.Find("blip").FirstOrDefault()?.Link("embed") ??
                        element.Find("imagedata").FirstOrDefault()?.Link();
                    var picture = Package.Image(Package.Related(part, id));
                    if (picture is not null)
                    {
                        var extent = element.Find("extent").FirstOrDefault();
                        inlines.Add(new OfficeInline("", format, Image: picture,
                            Width: Emu(extent.Attr("cx"), picture.PixelWidth), Height: Emu(extent.Attr("cy"), picture.PixelHeight)));
                    }
                }
            }
        }
        return new OfficeParagraph(style, inlines, prefix, style.BreakBefore == true);
    }

    private static IEnumerable<OfficeParagraph> SplitPageBreaks(OfficeParagraph paragraph)
    {
        if (!paragraph.Inlines.Any(inline => inline.PageBreak))
        {
            yield return paragraph;
            yield break;
        }
        bool newPage = paragraph.PageBreak;
        string prefix = paragraph.Prefix;
        var fragments = new List<OfficeInline>();
        foreach (var inline in paragraph.Inlines)
        {
            if (inline.PageBreak)
            {
                if (fragments.Count > 0 || newPage)
                    yield return paragraph with { Inlines = fragments.ToArray(), Prefix = prefix, PageBreak = newPage };
                newPage = true;
                prefix = "";
                fragments.Clear();
            }
            else
                fragments.Add(inline);
        }
        yield return paragraph with { Inlines = fragments, Prefix = prefix, PageBreak = newPage };
    }

    private OfficeTextStyle WordNamedStyle(string? id, int depth)
    {
        if (id is null || depth > 15 || !wordStyles.TryGetValue(id, out var style))
            return new OfficeTextStyle();
        return WordNamedStyle(style.Child("basedOn").Attr("val"), depth + 1)
            .Overlay(WordStyle(style.Child("pPr"))).Overlay(WordStyle(style.Child("rPr")));
    }

    private static OfficeTextStyle WordStyle(XElement? properties)
    {
        var indent = properties.Child("ind");
        var spacing = properties.Child("spacing");
        string? line = spacing.Attr("lineRule") is "exact" or "atLeast" ? spacing.Attr("line") : null;
        string? first = indent.Attr("firstLine");
        string? hanging = indent.Attr("hanging");
        return new OfficeTextStyle(
            Size: points(properties.Child("sz").Attr("val"), 2),
            Font: properties.Child("rFonts").Attr("ascii") ?? properties.Child("rFonts").Attr("hAnsi"),
            Color: OfficeXml.Color(properties.Child("color").Attr("val")),
            Bold: MaybeOn(properties.Child("b")),
            Italic: MaybeOn(properties.Child("i")),
            Underline: MaybeOn(properties.Child("u")),
            Align: Align(properties.Child("jc").Attr("val")),
            Before: NullableTwip(spacing.Attr("before")), After: NullableTwip(spacing.Attr("after")),
            Left: NullableTwip(indent.Attr("left") ?? indent.Attr("start")),
            Right: NullableTwip(indent.Attr("right") ?? indent.Attr("end")),
            Indent: first is not null ? NullableTwip(first) : hanging is not null ? -Twip(hanging) : null,
            Line: NullableTwip(line), Background: OfficeXml.Color(properties.Child("shd").Attr("fill")),
            BreakBefore: MaybeOn(properties.Child("pageBreakBefore")));
    }

    private string WordBullet(XElement? properties, out int level)
    {
        var value = properties.Child("numPr");
        level = Limit(value.Child("ilvl").Attr("val"), 0, 8, 0);
        string? id = value.Child("numId").Attr("val");
        if (id is null || id == "0" || !wordNumbering.TryGetValue(id, out var number) ||
            number.Child("abstractNumId").Attr("val") is not { } abstractId || !wordAbstract.TryGetValue(abstractId, out var specification))
            return "";
        int index = level;
        var listLevel = specification.Children("lvl").FirstOrDefault(element => Limit(element.Attr("ilvl"), 0, 8, 0) == index);
        string? kind = listLevel.Child("numFmt").Attr("val");
        if (kind is null or "none")
            return "";
        if (kind == "bullet")
            return "•  ";
        string key = $"{id}:{level}";
        int count = listCounters.TryGetValue(key, out int existing) ? existing + 1 : Limit(listLevel.Child("start").Attr("val"), 0, 9999, 1);
        listCounters[key] = count;
        return ListNumber(kind, count) + ".  ";
    }

    private static string ListNumber(string kind, int count) => kind switch
    {
        "lowerLetter" when count is > 0 and <= 26 => ((char)('a' + count - 1)).ToString(),
        "upperLetter" when count is > 0 and <= 26 => ((char)('A' + count - 1)).ToString(),
        _ => count.ToString(CultureInfo.CurrentCulture)
    };

    private void ReadOdf(bool slides)
    {
        const string part = "content.xml";
        var root = Package.Xml(part)?.Root ?? throw new InvalidDataException("找不到 OpenDocument 内容。");
        var styleRoot = Package.Xml("styles.xml")?.Root;
        foreach (var objectRoot in new[] { styleRoot, root })
        {
            foreach (var style in objectRoot.Find("style").Concat(objectRoot.Find("page-layout")).Concat(objectRoot.Find("list-style")))
            {
                if (style.Attr("name") is { } id)
                    odfStyles[id] = style;
            }
            foreach (var master in objectRoot.Find("master-page"))
            {
                if (master.Attr("name") is { } id)
                    odfMasters[id] = master;
            }
        }
        var defaults = styleRoot.Find("default-style").FirstOrDefault(style => style.Attr("family") == "paragraph");
        odfDefaults = odfDefaults.Overlay(OdfStyle(defaults));

        if (slides)
        {
            ReadImpress(part, root.Child("body").Child("presentation"));
            return;
        }

        var layout = styleRoot.Find("page-layout").FirstOrDefault().Child("page-layout-properties");
        Page = StableSize(OfficeXml.Length(layout.Attr("page-width"), 794), OfficeXml.Length(layout.Attr("page-height"), 1123), Page);
        Margins = MarginsFor(Page, OfficeXml.Length(layout.Attr("margin-left"), 72), OfficeXml.Length(layout.Attr("margin-top"), 72),
            OfficeXml.Length(layout.Attr("margin-right"), 72), OfficeXml.Length(layout.Attr("margin-bottom"), 72));
        var body = root.Child("body").Child("text") ?? throw new InvalidDataException("找不到 Writer 文档正文。");
        Blocks = OdfBlocks(part, body, 0).ToArray();
    }

    private IEnumerable<OfficeBlock> OdfBlocks(string part, XElement container, int depth, string prefix = "")
    {
        if (depth > 35)
        {
            Partial = true;
            yield break;
        }
        foreach (var element in container.Elements())
        {
            if (!CountBlock())
                yield break;
            switch (element.Name.LocalName)
            {
                case "p":
                case "h":
                    yield return OdfParagraph(part, element, prefix, depth);
                    prefix = "";
                    break;
                case "list":
                    int number = 1;
                    odfStyles.TryGetValue(element.Attr("style-name") ?? "", out var listStyle);
                    bool numbered = listStyle.Children("list-level-style-number").Any();
                    foreach (var item in element.Children("list-item"))
                    {
                        var marker = numbered ? $"{number++}.  " : "•  ";
                        foreach (var child in OdfBlocks(part, item, depth + 1, marker))
                            yield return child;
                    }
                    break;
                case "table":
                    yield return OdfTable(part, element, depth);
                    break;
                case "section":
                    foreach (var item in OdfBlocks(part, element, depth + 1))
                        yield return item;
                    break;
                case "frame":
                    if (OdfImage(part, element) is { } picture)
                        yield return new OfficeParagraph(odfDefaults, [picture]);
                    break;
            }
        }
    }

    private OfficeTable OdfTable(string part, XElement table, int depth)
    {
        var columns = new List<double>();
        foreach (var column in table.Children("table-column"))
        {
            odfStyles.TryGetValue(column.Attr("style-name") ?? "", out var style);
            double width = OfficeXml.Length(style.Child("table-column-properties").Attr("column-width"), 95);
            int repeat = Limit(column.Attr("number-columns-repeated"), 1, 80, 1);
            columns.AddRange(Enumerable.Repeat(width, repeat));
            if (columns.Count >= 120)
                break;
        }
        var rows = table.Elements().SelectMany(element => element.Name.LocalName switch
        {
            "table-row" => new[] { element },
            "table-header-rows" or "table-rows" => element.Children("table-row"),
            _ => []
        }).Take(600).Select(row =>
        {
            var cells = new List<OfficeCell>();
            foreach (var cell in row.Children("table-cell").Take(120))
            {
                var blocks = OdfBlocks(part, cell, depth + 1).ToArray();
                var fill = OdfNamed(cell.Attr("style-name")).Background;
                cells.Add(new OfficeCell(blocks, Limit(cell.Attr("number-columns-spanned"), 1, 120, 1),
                    Limit(cell.Attr("number-rows-spanned"), 1, 600, 1), fill));
            }
            return new OfficeRow(cells);
        }).ToArray();
        return new OfficeTable(rows, columns);
    }

    private OfficeParagraph OdfParagraph(string part, XElement element, string prefix = "", int depth = 0)
    {
        var format = odfDefaults.Overlay(OdfNamed(element.Attr("style-name")));
        if (element.Name.LocalName == "h" && format.Size <= 15)
            format = format with { Size = Math.Max(17, 29 - 2.5 * Limit(element.Attr("outline-level"), 1, 8, 1)), Bold = true, Before = 12 };
        if (prefix.Length > 0)
            format = format with { Left = Math.Max(format.Left ?? 0, depth * 17), Indent = -9 };
        var inlines = new List<OfficeInline>();
        OdfInlines(part, element, format, inlines, 0);
        return new OfficeParagraph(format, inlines, prefix, format.BreakBefore == true);
    }

    private void OdfInlines(string part, XElement element, OfficeTextStyle format, List<OfficeInline> fragments, int depth)
    {
        if (depth > 35)
        {
            Partial = true;
            return;
        }
        foreach (var child in element.Nodes())
        {
            if (child is XText text && text.Value.Length > 0)
            {
                fragments.Add(new OfficeInline("", format, Text(part, text)));
            }
            else if (child is XElement nested)
            {
                switch (nested.Name.LocalName)
                {
                    case "frame":
                        if (OdfImage(part, nested) is { } picture)
                            fragments.Add(picture);
                        break;
                    case "line-break":
                        fragments.Add(new OfficeInline("", format, Break: true));
                        break;
                    case "tab":
                        fragments.Add(new OfficeInline("\t", format));
                        break;
                    case "s":
                        fragments.Add(new OfficeInline(new string(' ', Limit(nested.Attr("c"), 1, 100, 1)), format));
                        break;
                    case "a":
                    case "span":
                    case "date":
                    case "author-name":
                    case "bookmark-ref":
                        OdfInlines(part, nested, format.Overlay(OdfNamed(nested.Attr("style-name"))), fragments, depth + 1);
                        break;
                }
            }
        }
    }

    private OfficeInline? OdfImage(string part, XElement frame)
    {
        var image = frame.Child("image");
        var source = Package.Image(image.Attr("href") is { } href ? OfficePackage.Resolve(part, href) : null);
        return source is null ? null : new OfficeInline("", new OfficeTextStyle(), Image: source,
            Width: OfficeXml.Length(frame.Attr("width"), source.PixelWidth),
            Height: OfficeXml.Length(frame.Attr("height"), source.PixelHeight));
    }

    private OfficeTextStyle OdfNamed(string? id, int depth = 0)
    {
        if (id is null || depth > 15 || !odfStyles.TryGetValue(id, out var style))
            return new OfficeTextStyle();
        return OdfNamed(style.Attr("parent-style-name"), depth + 1).Overlay(OdfStyle(style));
    }

    private static OfficeTextStyle OdfStyle(XElement? style)
    {
        var text = style.Child("text-properties");
        var paragraph = style.Child("paragraph-properties");
        var cell = style.Child("table-cell-properties");
        string? weight = text.Attr("font-weight"), italic = text.Attr("font-style"), underline = text.Attr("text-underline-style");
        return new OfficeTextStyle(
            Size: NullableLength(text.Attr("font-size")),
            Font: (text.Attr("font-family") ?? text.Attr("font-name"))?.Trim('\'', '"'),
            Color: OfficeXml.Color(text.Attr("color")),
            Bold: weight is null ? null : weight == "bold" || OfficeXml.Number(weight) >= 600,
            Italic: italic is null ? null : italic is "italic" or "oblique",
            Underline: underline is null ? null : underline != "none",
            Align: Align(paragraph.Attr("text-align")),
            Before: NullableLength(paragraph.Attr("margin-top")), After: NullableLength(paragraph.Attr("margin-bottom")),
            Left: NullableLength(paragraph.Attr("margin-left")), Right: NullableLength(paragraph.Attr("margin-right")),
            Indent: NullableLength(paragraph.Attr("text-indent")), Line: NullableLength(paragraph.Attr("line-height")),
            Background: OfficeXml.Color(cell.Attr("background-color") ?? paragraph.Attr("background-color")),
            BreakBefore: paragraph.Attr("break-before") is { } split ? split == "page" : null);
    }

    private static TextAlignment? Align(string? mode) => mode switch
    {
        "left" or "start" or "l" => TextAlignment.Left,
        "right" or "end" or "r" => TextAlignment.Right,
        "center" or "ctr" => TextAlignment.Center,
        "both" or "justify" or "just" or "distribute" or "dist" => TextAlignment.Justify,
        _ => null
    };

    private static bool? MaybeOn(XElement? element) => element is null ? null : On(element);
    private static bool On(XElement? element) => element is not null && element.Attr("val") is not ("false" or "0" or "off" or "none");
    private static int Limit(string? value, int min, int max, int fallback) => (int)Math.Clamp(OfficeXml.Number(value, fallback), min, max);
    private static double Twip(string? value, double fallback = 0) => OfficeXml.Number(value, fallback * 15) / 15;
    private static double? NullableTwip(string? value) => value is null ? null : Twip(value);
    private static double Emu(string? value, double fallback = 0) => OfficeXml.Number(value, fallback * 9525) / 9525;
    private static double? NullableLength(string? value) => value is null || value.EndsWith('%') ? null : OfficeXml.Length(value);
    private static double? points(string? value, double divisor) => value is null ? null : OfficeXml.Number(value) / divisor * 4 / 3;
    private static Size StableSize(double width, double height, Size fallback) =>
        width is >= 120 and <= 8000 && height is >= 120 and <= 8000 ? new Size(width, height) : fallback;

    private static Thickness MarginsFor(Size page, double left, double top, double right, double bottom) =>
        new(Math.Clamp(left, 0, page.Width * .4), Math.Clamp(top, 0, page.Height * .4),
            Math.Clamp(right, 0, page.Width * .4), Math.Clamp(bottom, 0, page.Height * .4));

    public void Dispose() => Package.Dispose();
}
