using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using OpenMcdf;

namespace ViewEverything.Native;

// Format codes describe the bytes that were read. File names are only used for display and registration.
internal static class FileProbe
{
    internal static string Detect(string path)
    {
        using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,4096);
        int limit=(int)Math.Min(file.Length,32775);
        byte[] bytes=ArrayPool<byte>.Shared.Rent(limit);
        try{
            int n=file.ReadAtLeast(bytes.AsSpan(0,limit),limit,false);
            return Inspect(file,bytes.AsSpan(0,n));
        }finally{ArrayPool<byte>.Shared.Return(bytes);}
    }

    static string Inspect(FileStream file,ReadOnlySpan<byte> h)
    {
        if(h.IsEmpty)return ".txt";
        if(h.StartsWith("%PDF-"u8))return ".pdf";
        if(h.StartsWith("PK\x03\x04"u8)||h.StartsWith("PK\x05\x06"u8)){
            try{return Package(file);}
            catch(Exception e) when(e is InvalidDataException or IOException or NotSupportedException){return ".zip";}
        }
        if(h.StartsWith((ReadOnlySpan<byte>)[208,207,17,224,161,177,26,225])){
            using var root=RootStorage.OpenRead(file.Name);
            if(root.ContainsEntry("WordDocument"))return ".doc";
            if(root.ContainsEntry("Workbook")||root.ContainsEntry("Book"))return ".xls";
            return ".bin";
        }

        if(h.Length>=68 && h[60..].StartsWith("BOOKMOBI"u8))return ".mobi";
        if(h.Length>=65 && h[0] is 2 or 3 or 4 or 5 or 48 or 49 or 50 or 67 or 99 or 131 or 139 or 203 or 245){
            int offset=BinaryPrimitives.ReadUInt16LittleEndian(h[8..]);
            long count=BinaryPrimitives.ReadUInt32LittleEndian(h[4..]);
            int width=BinaryPrimitives.ReadUInt16LittleEndian(h[10..]);
            if(h[2]<=12 && h[3]<=31 && h[32]!=0 && offset>=65 && width>1 && offset+width*count<=file.Length &&
                h[48]!=0 && (offset>h.Length||h[offset-1]==13))return ".dbf";
        }
        if(ImageFormats.Detect(h,"") is {} image)return image;
        if(Media(h) is {} media)return media;
        if(ArchiveFormats.Detect(h,file.Length) is {} archive)return archive;
        var codec=TextCodec.Probe(h);
        string text=codec.Hex ? (h.StartsWith("ply"u8)||h.StartsWith("xof "u8)?Encoding.ASCII.GetString(h[..Math.Min(512,h.Length)]):"")
            :codec.Encoding.GetString(h[codec.Skip..]).TrimStart();
        if(text.StartsWith('<')){
            if(ImageFormats.Detect(h,text) is {} svg)return svg;
            if(text.Contains("<mxfile",StringComparison.OrdinalIgnoreCase)||text.Contains("<mxGraphModel",StringComparison.OrdinalIgnoreCase))return ".drawio";
            if(text.Contains("<FictionBook",StringComparison.OrdinalIgnoreCase))return ".fb2";
            if(text.StartsWith("<!doctype html",StringComparison.OrdinalIgnoreCase)||text.Contains("<html",StringComparison.OrdinalIgnoreCase))return ".html";
        }
        if(text.StartsWith(@"{\rtf",StringComparison.OrdinalIgnoreCase))return ".rtf";
        if(PrintFormats.Detect(h,text,file.Length) is {} model)return model;
        if(codec.Hex){
            if(file.Length>=512){
                Span<byte> footer=stackalloc byte[512];
                file.Seek(-512,SeekOrigin.End);
                if(file.ReadAtLeast(footer,512,false)==512 && ArchiveFormats.DetectFooter(footer) is {} disk)return disk;
            }
            return ".bin";
        }
        if(SheetFormats.DetectText(text) is {} sheet)return sheet;
        if(text.StartsWith('{')||text.StartsWith('[')){
            try{var json=new System.Text.Json.Utf8JsonReader(Encoding.UTF8.GetBytes(text),false,default);if(json.Read()&&json.Read())return ".json";}
            catch(System.Text.Json.JsonException){}
        }
        if(MarkdownPages.LooksLike(text))return ".md";
        return ".txt";
    }

    static string? Media(ReadOnlySpan<byte> h)
    {
        if(h.Length<12)return null;
        if(h.Length>376 && h[0]==0x47 && h[188]==0x47 && h[376]==0x47)return ".ts";
        if(h.Length>388 && h[4]==0x47 && h[196]==0x47 && h[388]==0x47)return ".m2ts";
        int nal=h.StartsWith((ReadOnlySpan<byte>)[0,0,0,1])?4:h.StartsWith((ReadOnlySpan<byte>)[0,0,1])?3:0;
        if(nal!=0 && h[nal] is 0x67 or 0x27 or 0x09)return ".h264";
        if(nal!=0 && h[nal] is 0x40 or 0x42 or 0x46 && (h[nal+1]&7)!=0)return ".hevc";
        if(h.StartsWith("RIFF"u8)){
            if(h[8..].StartsWith("WAVE"u8))return ".wav";
            if(h[8..].StartsWith("AVI "u8))return ".avi";
        }
        if(h[4..].StartsWith("ftyp"u8))return h[8..].StartsWith("M4A "u8)?".m4a":h[8..].StartsWith("qt  "u8)?".mov":".mp4";
        if(h.StartsWith("fLaC"u8))return ".flac";
        if(h.StartsWith("OggS"u8))return h.IndexOf("OpusHead"u8)>=0?".opus":".ogg";
        if(h.StartsWith("ID3"u8)&&h[3] is >=2 and <=4)return ".mp3";
        if(h[0]==255 && h[1]!=254 && h[1]!=255 && (h[1]&0xe0)==0xe0 && (h[1]&24)!=8)return (h[1]&6)==0?".aac":".mp3";
        if(h.StartsWith((ReadOnlySpan<byte>)[26,69,223,163]))return h.IndexOf("webm"u8)>=0?".webm":".mkv";
        if(h.StartsWith((ReadOnlySpan<byte>)[48,38,178,117,142,102,207,17]))
            return h.IndexOf((ReadOnlySpan<byte>)[192,239,25,188,77,91,207,17])>=0?".wmv":".wma";
        if(h.StartsWith((ReadOnlySpan<byte>)[0,0,1,186])||h.StartsWith((ReadOnlySpan<byte>)[0,0,1,179]))return ".mpeg";
        return null;
    }

    static string Package(Stream stream)
    {
        stream.Position=0;
        // Skip building a second ZIP directory for large ordinary archives.
        if(stream.Length>=22){
            Span<byte> end=stackalloc byte[22];
            stream.Seek(-22,SeekOrigin.End);
            stream.ReadExactly(end);
            if(end.StartsWith("PK\x05\x06"u8) && BinaryPrimitives.ReadUInt16LittleEndian(end[10..])>10000){
                stream.Position=0;
                Span<byte> start=stackalloc byte[512];
                var prefix=start[..stream.ReadAtLeast(start,start.Length,false)];
                if(prefix.IndexOf("[Content_Types].xml"u8)<0 && prefix.IndexOf("_rels/"u8)<0 && prefix.IndexOf("mimetype"u8)<0)return ".zip";
            }
            stream.Position=0;
        }
        using var zip=new ZipArchive(stream,ZipArchiveMode.Read,true);
        bool Has(string name)=>zip.GetEntry(name)!=null;
        if(Has("word/document.xml"))return Has("word/vbaProject.bin")?".docm":".docx";
        if(Has("xl/workbook.bin"))return ".xlsb";
        if(Has("xl/workbook.xml"))return Has("xl/vbaProject.bin")?".xlsm":".xlsx";
        if(Has("ppt/presentation.xml"))return Has("ppt/vbaProject.bin")?".pptm":".pptx";
        if(Has("META-INF/container.xml"))return ".epub";
        if(zip.GetEntry("mimetype") is {Length:>0 and <256} mime){
            using var input=mime.Open();
            Span<byte> data=stackalloc byte[(int)mime.Length];
            input.ReadExactly(data);
            var type=Encoding.ASCII.GetString(data).Trim();
            if(type=="application/epub+zip")return ".epub";
            if(type.StartsWith("application/vnd.oasis.opendocument.")){
                if(type.Contains(".spreadsheet"))return ".ods";
                if(type.Contains(".presentation"))return ".odp";
                if(type.Contains(".text"))return ".odt";
            }
        }
        if(zip.Entries.Count>10000)return ".zip";
        bool models=false,paths=false,plate=false;
        foreach(var entry in zip.Entries){
            var key=entry.FullName;
            if(key.StartsWith("3D/",StringComparison.OrdinalIgnoreCase)&&key.EndsWith(".model",StringComparison.OrdinalIgnoreCase))models=true;
            if(key.StartsWith("Metadata/plate_",StringComparison.OrdinalIgnoreCase) && key.EndsWith(".png",StringComparison.OrdinalIgnoreCase))plate=true;
            if(key.StartsWith("Metadata/",StringComparison.OrdinalIgnoreCase) && key.EndsWith(".gcode",StringComparison.OrdinalIgnoreCase))paths=true;
        }
        if(paths)return ".gcode.3mf";
        if(models || plate&&(Has("Metadata/model_settings.config")||Has("Metadata/slice_info.config")))return ".3mf";
        bool comic=Has("ComicInfo.xml") || (zip.Entries.Count>=2 && !zip.Entries.Any(e=>e.Length>0 && e.FullName.Contains('/') && !e.FullName.StartsWith("__MACOSX/")));
        var files=zip.Entries.Where(e=>e.Length>0&&e.FullName!="ComicInfo.xml"&&!e.FullName.StartsWith("__MACOSX/")).Take(4).ToArray();
        if(files.Length==0)return ".zip";
        Span<byte> sample=stackalloc byte[512];
        foreach(var item in files){
            using var content=item.Open();
            int n=content.ReadAtLeast(sample,sample.Length,false);
            var header=sample[..n];
            if(header.StartsWith("PXR-USDC"u8)||header.StartsWith("#usda "u8))return ".usdz";
            if(header.IndexOf("<amf"u8)>=0)return ".amf";
            if(!comic || ImageFormats.Detect(header,"")==null)return ".zip";
        }
        return ".cbz";
    }
}
