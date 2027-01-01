using System.IO;
namespace ViewEverything.Native;

internal static class Readers
{
    internal static IDocumentView Create(string path,bool preview)=>Path.GetExtension(path).ToLowerInvariant() switch{

        ".png" or ".jpg" or ".jpeg" or ".jfif" or ".bmp" or ".gif" or ".tiff" or ".tif" or ".ico" or ".webp" or ".avif" or ".svg" or ".psd" or ".tga" or ".jxl" or ".jp2" or ".j2k" or ".dds" or ".pnm" or ".pbm" or ".pgm" or ".ppm"=>new ImageView(path,preview),
        var ext when PhotoFormats.Contains(ext)=>new ImageView(path,preview),
        ".pdf"=>new PdfView(path,preview),
        ".docx" or ".pptx" or ".odt" or ".odp"=>new OfficeView(path,preview),
        ".xls" or ".xlsx" or ".xlsb" or ".ods" or ".csv" or ".tsv"=>new SheetView(path,preview),

        ".wav" or ".mp3" or ".wma" or ".flac" or ".aac" or ".m4a" or ".ogg" or ".opus" or ".mp4" or ".mov" or ".m4v" or ".webm" or ".wmv" or ".avi" or ".mkv" or ".mpg" or ".mpeg"=>new MediaView(path,preview),
        ".zip" or ".jar" or ".apk" or ".rar" or ".7z" or ".tar" or ".gz" or ".tgz" or ".bz2" or ".tbz" or ".tbz2" or ".xz" or ".txz"=>new ArchiveView(path,preview),
        ".epub" or ".fb2" or ".mobi" or ".prc" or ".cbz"=>new BookView(path,preview),
        ".rtf" or ".html" or ".htm" or ".xhtml"=>new RichView(path,preview),
        ".obj" or ".stl" or ".ply" or ".off" or ".dae" or ".glb" or ".gltf" or ".fbx" or ".3ds" or ".3mf" or ".blend" or ".x" or ".usd" or ".usdz" or ".usda" or ".usdc"=>new ModelView(path,preview),
        ".doc"=>new TextView(path,preview),
        _ when new FileInfo(path).Length>4*1024*1024=>new LargeTextView(path,preview),
        _=>new TextView(path,preview)
    };
}
