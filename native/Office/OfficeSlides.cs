using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;

namespace ViewEverything.Native;

internal sealed partial class OfficeModel
{
    private void ReadPowerPoint()
    {
        string presentation = Package.MainPart("ppt/presentation.xml");
        var root = Package.Xml(presentation)?.Root ?? throw new InvalidDataException("找不到 PowerPoint 演示文稿。");
        var size = root.Child("sldSz");
        var pageSize = StableSize(Emu(size.Attr("cx")), Emu(size.Attr("cy")), new Size(960, 540));
        var slides = new List<OfficeSlide>();
        foreach (var id in root.Child("sldIdLst").Children("sldId"))
        {
            token.ThrowIfCancellationRequested();
            if (slides.Count >= MaxSlides)
            {
                Partial = true;
                break;
            }
            if (Package.Related(presentation, id.Link()) is not { } part || Package.Xml(part)?.Root.Child("cSld") is not { } slide)
                continue;
            string layoutPart = Package.RelatedType(part, "slideLayout") ?? "";
            var layoutRoot = Package.Xml(layoutPart)?.Root;
            var layout = layoutRoot.Child("cSld");
            string masterPart = layoutPart.Length == 0 ? "" : Package.RelatedType(layoutPart, "slideMaster") ?? "";
            var master = Package.Xml(masterPart)?.Root.Child("cSld");
            var theme = Package.Xml(masterPart.Length == 0 ? "ppt/theme/theme1.xml" :
                Package.RelatedType(masterPart, "theme") ?? "ppt/theme/theme1.xml")?.Root;
            var palette = PowerPointPalette(theme);
            var names = theme.Child("themeElements").Child("fontScheme");
            string major = names.Child("majorFont").Child("latin").Attr("typeface") ?? "Calibri";
            string minor = names.Child("minorFont").Child("latin").Attr("typeface") ?? "Calibri";
            var background = PptColor(slide.Child("bg").Child("bgPr").Child("solidFill"), palette) ??
                PptColor(layout.Child("bg").Child("bgPr").Child("solidFill"), palette) ??
                PptColor(master.Child("bg").Child("bgPr").Child("solidFill"), palette) ??
                palette.GetValueOrDefault("bg1", Colors.White);
            var shapes = new List<OfficeShape>();
            if (Package.Xml(part)?.Root.Attr("showMasterSp") is not ("0" or "false") &&
                layoutRoot.Attr("showMasterSp") is not ("0" or "false"))
            {
                AddPowerPointShapes(masterPart, master.Child("spTree"), null, null,
                    palette, major, minor, shapes, Matrix.Identity, 0, decorations: true);
            }
            AddPowerPointShapes(layoutPart, layout.Child("spTree"), null, null,
                palette, major, minor, shapes, Matrix.Identity, 0, decorations: true);
            AddPowerPointShapes(part, slide.Child("spTree"), layout.Child("spTree"), master.Child("spTree"),
                palette, major, minor, shapes, Matrix.Identity, 0);
            string label = slide.Attr("name") is { Length: > 0 } name ? name : $"第 {slides.Count + 1} 页";
            slides.Add(new OfficeSlide(label, pageSize, background, shapes));
        }
        Slides = slides;
    }

    private static Dictionary<string, Color> PowerPointPalette(XElement? theme)
    {
        var palette = new Dictionary<string, Color>(StringComparer.Ordinal)
        {
            ["lt1"] = Colors.White, ["dk1"] = Colors.Black, ["lt2"] = Color.FromRgb(235, 233, 231),
            ["dk2"] = Color.FromRgb(31, 73, 125), ["accent1"] = Color.FromRgb(68, 114, 196),
            ["accent2"] = Color.FromRgb(237, 125, 49), ["accent3"] = Color.FromRgb(165, 165, 165)
        };
        foreach (var entry in theme.Child("themeElements").Child("clrScheme")?.Elements() ?? [])
        {
            var value = entry.Elements().FirstOrDefault();
            if (OfficeXml.Color(value.Attr("lastClr") ?? value.Attr("val")) is { } color)
                palette[entry.Name.LocalName] = color;
        }
        palette["tx1"] = palette["dk1"];
        palette["tx2"] = palette["dk2"];
        palette["bg1"] = palette["lt1"];
        palette["bg2"] = palette["lt2"];
        return palette;
    }

    private void AddPowerPointShapes(string part, XElement? tree, XElement? layout, XElement? master,
        Dictionary<string, Color> palette, string major, string minor, List<OfficeShape> result, Matrix parent, int depth,
        bool decorations = false)
    {
        if (depth > 30)
        {
            Partial = true;
            return;
        }
        foreach (var shape in tree?.Elements() ?? [])
        {
            if (!CountBlock())
                return;
            string kind = shape.Name.LocalName;
            if (kind == "grpSp")
            {
                var change = shape.Child("grpSpPr").Child("xfrm");
                var outer = SlideBounds(change);
                var inner = change.Child("chOff");
                var innerSize = change.Child("chExt");
                double width = Emu(innerSize.Attr("cx"), outer.Width);
                double height = Emu(innerSize.Attr("cy"), outer.Height);
                if (width <= 0 || height <= 0 || outer.IsEmpty)
                    continue;
                var transform = Matrix.Identity;
                transform.Translate(-Emu(inner.Attr("x")), -Emu(inner.Attr("y")));
                transform.Scale(outer.Width / width, outer.Height / height);
                transform.Translate(outer.X, outer.Y);
                transform.Append(parent);
                AddPowerPointShapes(part, shape, layout, master, palette, major, minor, result, transform, depth + 1, decorations);
                continue;
            }
            if (kind is not ("sp" or "pic" or "cxnSp" or "graphicFrame"))
                continue;
            var properties = shape.Child("spPr");
            var placeholder = SlidePlaceholder(shape);
            if (decorations && placeholder is not null)
                continue;
            var layoutMatch = MatchPlaceholder(layout, placeholder);
            var masterMatch = MatchPlaceholder(master, SlidePlaceholder(layoutMatch) ?? placeholder);
            var changeShape = properties.Child("xfrm") ?? shape.Child("xfrm") ??
                layoutMatch.Child("spPr").Child("xfrm") ?? masterMatch.Child("spPr").Child("xfrm");
            var frame = SlideBounds(changeShape);
            if (frame.IsEmpty)
                continue;
            frame = new MatrixTransform(parent).TransformBounds(frame);
            if (frame.Width is < 0.01 or > 100_000 || frame.Height is < 0.01 or > 100_000)
                continue;
            string geometry = properties.Child("prstGeom").Attr("prst") ?? (kind == "cxnSp" ? "line" : "rect");
            var line = properties.Child("ln");
            Color? stroke = line.Child("noFill") is null ? PptColor(line.Child("solidFill"), palette) : null;
            Color? fill = properties.Child("noFill") is null ? PptColor(properties.Child("solidFill"), palette) : null;
            if (fill is null && properties.Child("noFill") is null && placeholder is null &&
                shape.Child("style").Child("fillRef") is { } fillReference && fillReference.Attr("idx") is not ("0" or null))
                fill = PptColor(fillReference, palette);
            if (stroke is null && line.Child("noFill") is null && (geometry == "line" || line is not null))
                stroke = PptColor(shape.Child("style").Child("lnRef"), palette) ?? palette.GetValueOrDefault("tx1", Colors.Black);

            var body = shape.Child("txBody");
            var bodyProperties = body.Child("bodyPr");
            string? role = placeholder.Attr("type") ?? SlidePlaceholder(layoutMatch).Attr("type");
            bool title = role is "title" or "ctrTitle";
            var initial = new OfficeTextStyle(Size: title ? 42 : role == "subTitle" ? 28 : 22,
                Font: title ? major : minor, Color: palette.GetValueOrDefault("tx1", Colors.Black), After: 0);
            initial = initial.Overlay(PptTextStyle(masterMatch.Child("txBody").Child("p").Child("pPr").Child("defRPr"), palette, major, minor))
                .Overlay(PptTextStyle(layoutMatch.Child("txBody").Child("p").Child("pPr").Child("defRPr"), palette, major, minor));
            var blocks = new List<OfficeBlock>();
            foreach (var paragraph in body.Children("p"))
                blocks.Add(PptParagraph(part, paragraph, body.Child("lstStyle"), initial, palette, major, minor, decorations));
            if (kind == "graphicFrame" && shape.Find("tbl").FirstOrDefault() is { } table)
                blocks.Add(PptTable(part, table, initial, palette, major, minor));
            string? imageId = shape.Child("blipFill").Child("blip")?.Link("embed");
            var image = Package.Image(Package.Related(part, imageId));
            var padding = new Thickness(Emu(bodyProperties.Attr("lIns"), 9.6), Emu(bodyProperties.Attr("tIns"), 4.8),
                Emu(bodyProperties.Attr("rIns"), 9.6), Emu(bodyProperties.Attr("bIns"), 4.8));
            result.Add(new OfficeShape(frame, OfficeXml.Number(changeShape.Attr("rot")) / 60_000, geometry, fill, stroke,
                Math.Clamp(Emu(line.Attr("w"), 1), 0, 80), blocks, image, padding,
                Flag(changeShape.Attr("flipH")), Flag(changeShape.Attr("flipV")),
                bodyProperties.Attr("anchor") switch { "ctr" => VerticalAlignment.Center, "b" => VerticalAlignment.Bottom, _ => VerticalAlignment.Top },
                CropRect(shape.Child("blipFill").Child("srcRect"))));
        }
    }

    private static Rect SlideBounds(XElement? transform)
    {
        if (transform is null)
            return Rect.Empty;
        var offset = transform.Child("off");
        var extent = transform.Child("ext");
        double width = Math.Max(1, Emu(extent.Attr("cx")));
        double height = Math.Max(1, Emu(extent.Attr("cy")));
        return new Rect(Emu(offset.Attr("x")), Emu(offset.Attr("y")), width, height);
    }

    private static XElement? SlidePlaceholder(XElement? shape) => shape?.Elements()
        .FirstOrDefault(element => element.Name.LocalName.StartsWith("nv", StringComparison.Ordinal))
        .Child("nvPr").Child("ph");

    private static XElement? MatchPlaceholder(XElement? tree, XElement? placeholder)
    {
        if (tree is null || placeholder is null)
            return null;
        string? id = placeholder.Attr("idx");
        string? role = placeholder.Attr("type");
        return tree.Children("sp").FirstOrDefault(shape =>
            SlidePlaceholder(shape) is { } ph && ((id is not null && ph.Attr("idx") == id) ||
                (id is null && role is not null && ph.Attr("type") == role)));
    }

    private OfficeParagraph PptParagraph(string part, XElement paragraph, XElement? defaults, OfficeTextStyle initial,
        Dictionary<string, Color> palette, string major, string minor, bool decoration = false)
    {
        var props = paragraph.Child("pPr");
        int level = Limit(props.Attr("lvl"), 0, 8, 0);
        var levelStyle = defaults.Child($"lvl{level + 1}pPr");
        var style = initial.Overlay(PptTextStyle(levelStyle.Child("defRPr"), palette, major, minor))
            .Overlay(PptTextStyle(props.Child("defRPr"), palette, major, minor)) with
        {
            Align = Align(props.Attr("algn") ?? levelStyle.Attr("algn")) ?? initial.Align,
            Left = Emu(props.Attr("marL") ?? levelStyle.Attr("marL")),
            Right = Emu(props.Attr("marR") ?? levelStyle.Attr("marR")),
            Indent = Emu(props.Attr("indent") ?? levelStyle.Attr("indent")),
            Before = points(props.Child("spcBef").Child("spcPts").Attr("val"), 100),
            After = points(props.Child("spcAft").Child("spcPts").Attr("val"), 100),
            Line = points(props.Child("lnSpc").Child("spcPts").Attr("val"), 100)
        };
        string prefix = props.Child("buNone") is not null ? "" : props.Child("buChar").Attr("char") ?? levelStyle.Child("buChar").Attr("char") ?? "";
        if (prefix.Length == 0 && props.Child("buAutoNum") is not null)
            prefix = props.Child("buAutoNum").Attr("startAt") is { } first ? first + "." : "1.";
        if (prefix.Length > 0)
            prefix += "  ";
        var fragments = new List<OfficeInline>();
        foreach (var run in paragraph.Elements())
        {
            var text = run.Child("t");
            if (run.Name.LocalName is "r" or "fld" && text is not null)
            {
                var formatting = style.Overlay(PptTextStyle(run.Child("rPr"), palette, major, minor));
                var edit = run.Name.LocalName == "r" && !decoration ? Text(part, text) : null;
                fragments.Add(new OfficeInline(text.Value, formatting, edit));
            }
            else if (run.Name.LocalName == "br")
                fragments.Add(new OfficeInline("", style, Break: true));
        }
        return new OfficeParagraph(style, fragments, prefix);
    }

    private OfficeTable PptTable(string part, XElement table, OfficeTextStyle initial,
        Dictionary<string, Color> palette, string major, string minor)
    {
        var widths = table.Child("tblGrid").Children("gridCol").Select(column => Emu(column.Attr("w"), 50)).ToArray();
        var rows = table.Children("tr").Take(150).Select(row => new OfficeRow(row.Children("tc").Take(100)
            .Where(cell => !Flag(cell.Attr("hMerge")) && !Flag(cell.Attr("vMerge")))
            .Select(cell => new OfficeCell(
                cell.Child("txBody").Children("p").Select(paragraph =>
                    (OfficeBlock)PptParagraph(part, paragraph, null, initial, palette, major, minor)).ToArray(),
                Limit(cell.Attr("gridSpan"), 1, 100, 1), Limit(cell.Attr("rowSpan"), 1, 150, 1),
                PptColor(cell.Child("tcPr").Child("solidFill"), palette))).ToArray())).ToArray();
        return new OfficeTable(rows, widths);
    }

    private static OfficeTextStyle PptTextStyle(XElement? properties, Dictionary<string, Color> palette, string major, string minor)
    {
        string? family = properties.Child("latin").Attr("typeface");
        if (family?.StartsWith("+mj", StringComparison.Ordinal) == true)
            family = major;
        else if (family?.StartsWith("+mn", StringComparison.Ordinal) == true)
            family = minor;
        string? bold = properties.Attr("b"), italic = properties.Attr("i"), underline = properties.Attr("u");
        return new OfficeTextStyle(Size: points(properties.Attr("sz"), 100), Font: family,
            Color: PptColor(properties.Child("solidFill"), palette), Bold: bold is null ? null : Flag(bold),
            Italic: italic is null ? null : Flag(italic), Underline: underline is null ? null : underline != "none");
    }

    private static Color? PptColor(XElement? fill, Dictionary<string, Color> palette)
    {
        foreach (var child in fill?.Elements() ?? [])
        {
            string? value = child.Attr("val");
            Color? result = child.Name.LocalName switch
            {
                "srgbClr" => OfficeXml.Color(value),
                "sysClr" => OfficeXml.Color(child.Attr("lastClr")),
                "schemeClr" when value is not null && palette.TryGetValue(value, out var color) => color,
                _ => null
            };
            if (result is not Color rgb)
                continue;
            byte opacity = (byte)Math.Clamp(OfficeXml.Number(child.Child("alpha").Attr("val"), 100_000) * 255 / 100_000, 0, 255);
            double shade = OfficeXml.Number(child.Child("lumMod").Attr("val"), 100_000) / 100_000;
            double offset = OfficeXml.Number(child.Child("lumOff").Attr("val")) / 100_000;
            static byte Modify(byte color, double shift, double scale) => (byte)Math.Clamp(color * scale + 255 * shift, 0, 255);
            return Color.FromArgb(opacity, Modify(rgb.R, offset, shade), Modify(rgb.G, offset, shade), Modify(rgb.B, offset, shade));
        }
        return null;
    }

    private void ReadImpress(string part, XElement? body)
    {
        var pages = new List<OfficeSlide>();
        foreach (var page in body.Children("page"))
        {
            token.ThrowIfCancellationRequested();
            if (pages.Count >= MaxSlides)
            {
                Partial = true;
                break;
            }
            odfMasters.TryGetValue(page.Attr("master-page-name") ?? "", out var master);
            odfStyles.TryGetValue(master.Attr("page-layout-name") ?? "", out var layout);
            var properties = layout.Child("page-layout-properties");
            var size = StableSize(OfficeXml.Length(properties.Attr("page-width")),
                OfficeXml.Length(properties.Attr("page-height")), new Size(960, 540));
            var style = OdfGraphic(page.Attr("style-name") ?? master.Attr("style-name"));
            var fill = OfficeXml.Color(style.Attr("fill-color")) ?? Colors.White;
            var shapes = new List<OfficeShape>();
            AddImpressShapes(part, page, shapes, 0);
            pages.Add(new OfficeSlide(page.Attr("name") ?? $"第 {pages.Count + 1} 页", size, fill, shapes));
        }
        Slides = pages;
    }

    private void AddImpressShapes(string part, XElement parent, List<OfficeShape> shapes, int depth)
    {
        if (depth > 30)
        {
            Partial = true;
            return;
        }
        foreach (var element in parent.Elements())
        {
            if (!CountBlock())
                return;
            string type = element.Name.LocalName;
            if (type == "g")
            {
                AddImpressShapes(part, element, shapes, depth + 1);
                continue;
            }
            if (type is not ("frame" or "rect" or "ellipse" or "circle" or "line" or "custom-shape" or "connector"))
                continue;
            double x = OfficeXml.Length(element.Attr("x")), y = OfficeXml.Length(element.Attr("y"));
            double width = OfficeXml.Length(element.Attr("width")), height = OfficeXml.Length(element.Attr("height"));
            bool flipX = false, flipY = false;
            string geometry = type is "ellipse" or "circle" ? "ellipse" : "rect";
            if (type is "line" or "connector")
            {
                double x1 = OfficeXml.Length(element.Attr("x1")), x2 = OfficeXml.Length(element.Attr("x2"));
                double y1 = OfficeXml.Length(element.Attr("y1")), y2 = OfficeXml.Length(element.Attr("y2"));
                width = Math.Max(1, Math.Abs(x2 - x1));
                height = Math.Max(1, Math.Abs(y2 - y1));
                x = Math.Min(x1, x2);
                y = Math.Min(y1, y2);
                flipX = x1 > x2;
                flipY = y1 > y2;
                geometry = "line";
            }
            if (width is <= 0 or > 100_000 || height is <= 0 or > 100_000)
                continue;
            var props = OdfGraphic(element.Attr("style-name"));
            var fill = props.Attr("fill") == "none" ? null : OfficeXml.Color(props.Attr("fill-color"));
            var stroke = props.Attr("stroke") == "none" ? null : OfficeXml.Color(props.Attr("stroke-color"));
            if (geometry == "line")
                stroke ??= Colors.Black;
            var box = element.Child("text-box") ?? element;
            var blocks = OdfBlocks(part, box, depth).ToArray();
            var image = OdfImage(part, element)?.Image;
            var pads = new Thickness(OfficeXml.Length(props.Attr("padding-left"), 5), OfficeXml.Length(props.Attr("padding-top"), 4),
                OfficeXml.Length(props.Attr("padding-right"), 5), OfficeXml.Length(props.Attr("padding-bottom"), 4));
            double angle = 0;
            if (element.Attr("transform") is { } advanced)
            {
                var transform = System.Text.RegularExpressions.Regex.Match(advanced, @"rotate\s*\(\s*([+-]?\d+(?:\.\d+)?)\s*\)");
                if (transform.Success)
                    angle = -OfficeXml.Number(transform.Groups[1].Value) * 180 / Math.PI;
            }
            shapes.Add(new OfficeShape(new Rect(x, y, width, height), angle, geometry, fill, stroke,
                Math.Clamp(OfficeXml.Length(props.Attr("stroke-width"), 1), 0, 80), blocks, image, pads, flipX, flipY,
                props.Attr("textarea-vertical-align") switch { "middle" => VerticalAlignment.Center, "bottom" => VerticalAlignment.Bottom, _ => VerticalAlignment.Top }));
        }
    }

    private XElement? OdfGraphic(string? id, int depth = 0)
    {
        if (id is null || depth > 15 || !odfStyles.TryGetValue(id, out var style))
            return null;
        return style.Child("graphic-properties") ?? style.Child("drawing-page-properties") ??
            OdfGraphic(style.Attr("parent-style-name"), depth + 1);
    }

    private static bool Flag(string? value) => value is "1" or "true" or "on";

    private static Rect? CropRect(XElement? crop)
    {
        if (crop is null)
            return null;
        static double Fraction(string? value) => Math.Clamp(OfficeXml.Number(value) / 100_000, 0, 1);
        double left = Fraction(crop.Attr("l")), right = Fraction(crop.Attr("r"));
        double top = Fraction(crop.Attr("t")), bottom = Fraction(crop.Attr("b"));
        return left + right < .999 && top + bottom < .999
            ? new Rect(left, top, 1 - left - right, 1 - top - bottom) : null;
    }
}
