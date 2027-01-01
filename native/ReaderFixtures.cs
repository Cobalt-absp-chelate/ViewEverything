#if DEBUG
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Windows.Media.Imaging;
using PdfSharp.Drawing;

namespace ViewEverything.Native;

internal static class ReaderFixtures
{
    internal const int PageCount = 12;

    internal static string[] Generate(string folder, BitmapEncoder frames)
    {
        string[] extensions = ["pdf","docx","pptx","odt","odp","epub","fb2","cbz"];
        var files = extensions.Select(ext => Path.Combine(folder,"coast."+ext)).ToArray();
        var pages = Enumerable.Range(1, PageCount);
        using (var pdf = new PdfSharp.Pdf.PdfDocument())
        {
            foreach (int i in pages)
            {
                var page = pdf.AddPage();
                page.Width = XUnit.FromPoint(420);
                page.Height = XUnit.FromPoint(580);
                using var gfx = XGraphics.FromPdfPage(page);
                gfx.DrawRectangle(XBrushes.SteelBlue,25,32,12+i*16,23);
                for (int y=78;y<520;y+=28) gfx.DrawLine(XPens.LightGray,25,y,372,y);
            }
            pdf.Save(files[0]);
        }
        static void Entry(ZipArchive zip, string name, string text, CompressionLevel compression = CompressionLevel.Optimal)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name, compression).Open(), new UTF8Encoding(false));
            writer.Write(text);
        }
        static string Repeat(int n, Func<int,string> generate) => string.Concat(Enumerable.Range(1,n).Select(generate));
        const string body = "沿岸的灯塔依次亮起，远处一艘小船驶向港口。";
        const string rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        const string packRel = "http://schemas.openxmlformats.org/package/2006/relationships";
        const string contentTypes = "http://schemas.openxmlformats.org/package/2006/content-types";
        static void Package(ZipArchive zip, string main, string type, string overrides = "")
        {
            Entry(zip, "_rels/.rels",
                $"<Relationships xmlns='{packRel}'><Relationship Id='rId1' Type='{rel}/officeDocument' Target='{main}'/></Relationships>");
            Entry(zip, "[Content_Types].xml",
                $"<Types xmlns='{contentTypes}'><Default Extension='rels' ContentType='application/vnd.openxmlformats-package.relationships+xml'/>" +
                $"<Default Extension='xml' ContentType='application/xml'/><Override PartName='/{main}' ContentType='{type}'/>{overrides}</Types>");
        }
        using (var doc = new ZipArchive(File.Create(files[1]),ZipArchiveMode.Create))
        {
            Package(doc, "word/document.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml");
            string content = Repeat(PageCount, page =>
                $"<w:p>{(page > 1 ? "<w:pPr><w:pageBreakBefore/></w:pPr>" : "")}<w:r><w:rPr><w:b/><w:sz w:val='36'/>" +
                $"</w:rPr><w:t>第 {page} 页 · 海岸记录</w:t></w:r></w:p>" +
                Repeat(14, row => $"<w:p><w:r><w:t>{page:D2}.{row:D2}　{body}</w:t></w:r></w:p>"));
            Entry(doc, "word/document.xml", "<w:document xmlns:w='http://schemas.openxmlformats.org/wordprocessingml/2006/main'><w:body>" +
                content + "<w:sectPr><w:pgSz w:w='9000' w:h='12750'/><w:pgMar w:top='900' w:right='900' w:bottom='900' w:left='900'/>" +
                "</w:sectPr></w:body></w:document>");
        }
        using (var slides = new ZipArchive(File.Create(files[2]),ZipArchiveMode.Create))
        {
            Package(slides, "ppt/presentation.xml", "application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml",
                Repeat(PageCount, i=>$"<Override PartName='/ppt/slides/slide{i}.xml' ContentType='application/vnd.openxmlformats-officedocument.presentationml.slide+xml'/>"));
            Entry(slides,"ppt/presentation.xml",$"<p:presentation xmlns:p='http://schemas.openxmlformats.org/presentationml/2006/main' xmlns:r='{rel}'><p:sldIdLst>"+
                Repeat(PageCount,i=>$"<p:sldId id='{255+i}' r:id='r{i}'/>")+"</p:sldIdLst><p:sldSz cx='12192000' cy='6858000'/></p:presentation>");
            Entry(slides,"ppt/_rels/presentation.xml.rels",$"<Relationships xmlns='{packRel}'>"+
                Repeat(PageCount,i=>$"<Relationship Id='r{i}' Target='slides/slide{i}.xml' Type='{rel}/slide'/>")+"</Relationships>");
            foreach(int i in pages)Entry(slides,$"ppt/slides/slide{i}.xml",
                $"<p:sld xmlns:p='http://schemas.openxmlformats.org/presentationml/2006/main' xmlns:a='http://schemas.openxmlformats.org/drawingml/2006/main'>" +
                $"<p:cSld name='沿海记录 {i}'><p:spTree><p:nvGrpSpPr><p:cNvPr id='1' name=''/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr/>" +
                "<p:sp><p:nvSpPr><p:cNvPr id='2' name='记录'/><p:cNvSpPr txBox='1'/><p:nvPr/></p:nvSpPr><p:spPr>" +
                "<a:xfrm><a:off x='760000' y='860000'/><a:ext cx='8200000' cy='2300000'/></a:xfrm></p:spPr><p:txBody><a:bodyPr/><a:lstStyle/>" +
                $"<a:p><a:r><a:rPr sz='2600'/><a:t>{i}　{body}</a:t></a:r></a:p></p:txBody></p:sp></p:spTree></p:cSld></p:sld>");
        }
        foreach(var (index,kind) in new[]{(3,"text"),(4,"presentation")})
        {
            using var odf = new ZipArchive(File.Create(files[index]),ZipArchiveMode.Create);
            string mime = "application/vnd.oasis.opendocument." + kind;
            Entry(odf, "mimetype", mime, CompressionLevel.NoCompression);
            Entry(odf, "META-INF/manifest.xml",
                "<manifest:manifest xmlns:manifest='urn:oasis:names:tc:opendocument:xmlns:manifest:1.0' manifest:version='1.2'>" +
                $"<manifest:file-entry manifest:full-path='/' manifest:media-type='{mime}'/>" +
                "<manifest:file-entry manifest:full-path='content.xml' manifest:media-type='text/xml'/></manifest:manifest>");
            var contents = index == 3
                ? Repeat(PageCount, page => $"<text:p{(page > 1 ? " text:style-name='PageStart'" : "")}>第 {page} 页 · 海岸记录</text:p>" +
                    Repeat(14, row => $"<text:p>{page:D2}.{row:D2}　{body}</text:p>"))
                : Repeat(PageCount, i => $"<draw:page draw:name='记录 {i}'><draw:frame svg:x='2cm' svg:y='2cm' svg:width='18cm' svg:height='4cm'>" +
                    $"<draw:text-box><text:p>{i}　{body}</text:p></draw:text-box></draw:frame></draw:page>");
            Entry(odf, "content.xml", "<office:document-content xmlns:office='urn:oasis:names:tc:opendocument:xmlns:office:1.0' " +
                "xmlns:text='urn:oasis:names:tc:opendocument:xmlns:text:1.0' xmlns:style='urn:oasis:names:tc:opendocument:xmlns:style:1.0' " +
                "xmlns:draw='urn:oasis:names:tc:opendocument:xmlns:drawing:1.0' xmlns:fo='urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0' " +
                "xmlns:svg='urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0' office:version='1.2'>" +
                "<office:automatic-styles><style:style style:name='PageStart' style:family='paragraph'><style:paragraph-properties fo:break-before='page'/>" +
                $"</style:style></office:automatic-styles><office:body><office:{kind}>{contents}</office:{kind}></office:body></office:document-content>");
        }
        string Chapter(int i)=>$"<h1>第 {i} 章</h1>"+Repeat(15,n=>$"<p>{n}　{body}</p>");
        using (var book = new ZipArchive(File.Create(files[5]),ZipArchiveMode.Create))
        {
            Entry(book,"mimetype","application/epub+zip", CompressionLevel.NoCompression);
            Entry(book,"META-INF/container.xml","<container><rootfiles><rootfile full-path='index.opf'/></rootfiles></container>");
            Entry(book,"index.opf","<package xmlns='http://www.idpf.org/2007/opf' unique-identifier='id' version='2.0'>" +
                "<metadata xmlns:dc='http://purl.org/dc/elements/1.1/'><dc:identifier id='id'>coast</dc:identifier><dc:title>海岸记录</dc:title>" +
                "<dc:language>zh-CN</dc:language></metadata><manifest>"+Repeat(PageCount,i=>$"<item id='c{i}' href='{i}.xhtml' media-type='application/xhtml+xml'/>")+
                "</manifest><spine>"+Repeat(PageCount,i=>$"<itemref idref='c{i}'/>")+"</spine></package>");
            foreach(int i in pages)Entry(book,$"{i}.xhtml",$"<html><body>{Chapter(i)}</body></html>");
        }
        File.WriteAllText(files[6],"<FictionBook xmlns='http://www.gribuser.ru/xml/fictionbook/2.0'><body>"+
            Repeat(PageCount,i=>$"<section><title><p>第 {i} 章</p></title>"+Repeat(15,n=>$"<p>{n}　{body}</p>")+"</section>")+"</body></FictionBook>");
        using (var comic = new ZipArchive(File.Create(files[7]),ZipArchiveMode.Create))
        {
            for(int i=0;i<frames.Frames.Count;i++)
            {
                var png=new PngBitmapEncoder();png.Frames.Add(frames.Frames[i]);
                using var buf=new MemoryStream();png.Save(buf);
                using var entry=comic.CreateEntry($"{i+1}.png").Open();
                buf.Position=0;buf.CopyTo(entry);
            }
        }
        return files;
    }
}
#endif
