using System;
using System.Collections.Generic;
using System.IO;

namespace ViewEverything.Native;

internal static class Readers
{
    enum Kind { Text, Markdown, Photo, Pdf, Office, Sheet, Media, Archive, Book, Rich, Model, Toolpath, Diagram }
    static readonly Dictionary<string,Kind> Formats=BuildFormats();
    internal static IEnumerable<string> Extensions=>Formats.Keys;
    static Dictionary<string,Kind> BuildFormats()
    {
        var map=new Dictionary<string,Kind>(StringComparer.OrdinalIgnoreCase);
        void Add(Kind kind,string extensions){
            foreach(var ext in extensions.Split(' ',StringSplitOptions.RemoveEmptyEntries))map.Add("."+ext,kind);
        }
        Add(Kind.Markdown,"md markdown mdown mkd mkdn mdwn mdtxt mdtext mmd mdx qmd rmd livemd mkdown");
        Add(Kind.Text,"txt text log asc nfo diz cfg conf config ini env properties toml yaml yml json jsonc geojson ipynb xml xsd xsl xslt xaml plist resx csproj props targets sln gradle tf hcl proto graphql gql sql ddl lua py pyw pyi js jsx mjs cjs ts tsx vue svelte css scss sass less c cc cpp cxx h hpp hxx cs csx java kt kts swift m mm go rs rb php sh bash zsh ps1 psm1 psd1 bat cmd vbs pl r dart scala fs fsx vb pas asm s tex bib rst adoc asciidoc org diff patch srt vtt ass lrc scad openscad glsl hlsl vert frag wgsl");
        Add(Kind.Photo,"png jpg jpeg jfif bmp gif tiff tif ico webp avif svg psd tga jxl jp2 j2k dds pnm pbm pgm ppm");
        foreach(var ext in PhotoFormats.Extensions)map.Add(ext,Kind.Photo);
        foreach(var ext in SheetFormats.Extensions)map.Add(ext,Kind.Sheet);
        Add(Kind.Pdf,"pdf");
        Add(Kind.Office,"docx docm dotx dotm pptx pptm ppsx ppsm potx potm odt ott odp otp");
        Add(Kind.Text,"doc");
        Add(Kind.Media,"wav mp3 wma flac aac m4a ogg opus mp4 m4v mov webm wmv avi mkv mpg mpeg m2ts mts h264 264 hevc h265 265");
        foreach(var ext in ArchiveFormats.Extensions)map.Add(ext,Kind.Archive);
        Add(Kind.Book,"epub fb2 mobi prc cbz");
        Add(Kind.Rich,"rtf html htm xhtml shtml");
        Add(Kind.Model,"obj stl ply off dae glb gltf fbx 3ds 3mf amf blend x usd usdz usda usdc dxf ifc x3d ac ac3d ase lwo lxo b3d ms3d md2 md3 md5mesh pmx iqm assbin mesh");
        Add(Kind.Toolpath,"gcode gco g gc ngc nc tap gcod cnc");
        Add(Kind.Diagram,"drawio dio");
        return map;
    }

    internal static bool IsPhoto(string format)=>Formats.GetValueOrDefault(format)==Kind.Photo;
    internal static string Glyph(string format)=>Formats.GetValueOrDefault(format) switch{
        Kind.Pdf=>"\uEA90",Kind.Photo=>"\uEB9F",Kind.Sheet=>"\uE80A",Kind.Archive=>"\uF012",
        Kind.Media=>"\uE714",Kind.Model or Kind.Toolpath=>"\uE809",Kind.Diagram=>"\uE8FD",_=>"\uE8A5"
    };

    internal static IDocumentView Create(string path,bool preview,string ext)
    {

        var kind=ext==".ts"?Kind.Media:ext is ".gcode.3mf" or ".mesh.xml"?Kind.Model:Formats.GetValueOrDefault(ext);
        return kind switch{
            Kind.Photo=>new ImageView(path,preview,ext),
            Kind.Pdf=>new PdfView(path,preview),
            Kind.Office=>new OfficeView(path,preview,ext),
            Kind.Sheet=>new SheetView(path,preview,ext),
            Kind.Media=>new MediaView(path,preview,ext),
            Kind.Archive=>new ArchiveView(path,preview),
            Kind.Book=>new BookView(path,preview,ext),
            Kind.Rich=>new RichView(path,preview,ext),
            Kind.Model=>new ModelView(path,preview,ext),
            Kind.Toolpath=>new GCodeView(path,preview),
            Kind.Diagram=>new DrawioView(path,preview),
            Kind.Markdown when new FileInfo(path).Length>4*1024*1024=>new BookView(path,preview,ext),
            _ when ext!=".doc" && new FileInfo(path).Length>4*1024*1024=>new LargeTextView(path,preview),
            _=>new TextView(path,preview,ext)
        };
    }
}
