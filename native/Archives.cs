using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using K4os.Compression.LZ4.Streams;
using SharpCompress.Compressors.BZip2;
using SharpCompress.Compressors.Xz;
using SharpCompress.IO;
using SharpCompress.Providers.Default;

namespace ViewEverything.Native;

internal static partial class Archives
{
    private const int PreviewLimit = 10_000;
    internal sealed class PasswordException() : IOException("请检查压缩包密码。");
    private static IOException Changed() => new("压缩包已更改，请重新打开。");

    internal sealed record EntryRow(int id, string path, long? size, bool directory, bool extractable, bool encrypted=false)
    {
        public string DisplaySize => size is long n && !directory ? Ui.Size(n) : "—";
        public string Type => directory ? "文件夹" : Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
    }

    internal static (EntryRow[] entries, bool truncated, string revision) List(string source, string? password=null,
        bool preview=false, CancellationToken cancellation=default)
    {
        using var file=File.OpenRead(source);
        var rows=Read(file,password,preview,cancellation,null,null);
        bool truncated=preview && rows.Length>PreviewLimit;
        return (truncated ? rows[..PreviewLimit] : rows,truncated,Revision(file));
    }

    internal static void Extract(string source,string destination,EntryRow expected,string? revision,bool overwrite,
        string? password=null,CancellationToken cancellation=default,IProgress<double>? progress=null)
        => ExtractCore(source,destination,[expected],revision,password,cancellation,progress,true,overwrite);

    internal static void ExtractMany(string source,string destination,IReadOnlyList<EntryRow> entries,string? revision,
        string? password=null,CancellationToken cancellation=default,IProgress<double>? progress=null)
        => ExtractCore(source,destination,entries,revision,password,cancellation,progress,false,false);

    private static void ExtractCore(string source,string destination,IReadOnlyList<EntryRow> entries,string? revision,
        string? password,CancellationToken cancellation,IProgress<double>? progress,bool single,bool overwrite)
    {
        cancellation.ThrowIfCancellationRequested();
        using var file=File.OpenRead(source);
        if(Revision(file)!=revision)throw Changed();
        var selected=entries.ToDictionary(e=>e.id);
        if(selected.Count==0)return;
        if(password==null && entries.Any(e=>e.encrypted))throw new PasswordException();
        using var batch=new Batch(destination,entries,single,overwrite,cancellation,progress);
        Read(file,password,false,cancellation,selected,batch);
        batch.Commit();
    }

    private static string Revision(FileStream file)=>$"{file.Length}:{File.GetLastWriteTimeUtc(file.Name).Ticks}";

    private static EntryRow[] Read(FileStream file,string? password,bool preview,CancellationToken token,
        Dictionary<int,EntryRow>? selected,Batch? batch)
    {
        token.ThrowIfCancellationRequested();
        Span<byte> head=stackalloc byte[32776];
        var data=head[..file.ReadAtLeast(head,head.Length,false)];
        string? kind=ArchiveFormats.Detect(data,file.Length);
        if(kind==null && file.Length>=512)
        {
            file.Seek(-512,SeekOrigin.End);
            file.ReadExactly(head[..512]);
            kind=ArchiveFormats.DetectFooter(head[..512]);
        }
        if(kind==".rar" && data[6]==1)kind=".rar5";
        file.Position=0;
        if(kind is ".gz" or ".xz" or ".bz2" or ".zst" or ".lz4")
            return ReadCompressed(file,kind,preview,token,selected,batch);
        using var reader=new SevenReader(file,kind??"",password,token);
        if(selected!=null)
        {
            foreach(var entry in selected.Values)
            {
                token.ThrowIfCancellationRequested();
                if(reader.Row(entry.id)!=entry)throw Changed();
            }
            reader.Extract(selected,batch!);
            return [];
        }
        int count=preview ? Math.Min(PreviewLimit+1,reader.Count) : reader.Count;
        var rows=new List<EntryRow>(Math.Min(count,PreviewLimit));
        for(int index=0;index<count;index++)
        {
            token.ThrowIfCancellationRequested();
            rows.Add(reader.Row(index));
        }
        return rows.ToArray();
    }

    private static Stream Decode(FileStream file,string kind)
    {
        file.Position=0;
        return kind switch
        {
            ".gz"=>new GZipStream(file,CompressionMode.Decompress,true),
            ".bz2"=>BZip2Stream.Create(file,SharpCompress.Compressors.CompressionMode.Decompress,decompressConcatenated:true,leaveOpen:true),
            ".xz"=>new XZStream(SharpCompressStream.CreateNonDisposing(file)),
            ".lz4"=>LZ4Stream.Decode(file,leaveOpen:true),
            _=>new ZStandardCompressionProvider().CreateDecompressStream(SharpCompressStream.CreateNonDisposing(file))
        };
    }

    private static EntryRow[] ReadCompressed(FileStream file,string kind,bool preview,CancellationToken token,
        Dictionary<int,EntryRow>? selected,Batch? batch)
    {
        Span<byte> first=stackalloc byte[512];
        bool tar;
        using(var probe=Decode(file,kind))
            tar=probe.ReadAtLeast(first,512,false)==512 && ArchiveFormats.Detect(first,512)==".tar";
        if(!tar)
        {
            var row=new EntryRow(0,Path.GetFileNameWithoutExtension(file.Name),null,false,true);
            if(selected==null)return [row];
            if(selected.Count!=1 || selected.GetValueOrDefault(0)!=row)throw Changed();
            using var decoded=Decode(file,kind);
            batch!.Copy(row,decoded);
            return [];
        }
        using var input=Decode(file,kind);
        using var reader=new TarReader(input);
        var rows=new List<EntryRow>();
        int id=0,remaining=selected?.Count??0;
        while(reader.GetNextEntry() is {} entry)
        {
            token.ThrowIfCancellationRequested();
            bool directory=entry.EntryType==TarEntryType.Directory;
            bool valid=directory || entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile;
            var row=new EntryRow(id++,entry.Name,entry.Length,directory,valid);
            if(selected==null)
            {
                rows.Add(row);
                if(preview && rows.Count>PreviewLimit)break;
            }
            else if(selected.TryGetValue(row.id,out var expected))
            {
                if(row!=expected)throw Changed();
                if(!directory)batch!.Copy(row,entry.DataStream??Stream.Null);
                if(--remaining==0)break;
            }
        }
        if(remaining!=0)throw Changed();
        return rows.ToArray();
    }

    private static bool Reserved(string name)
    {
        string stem=name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (stem.Length==4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && "0123456789¹²³".Contains(stem[3]));
    }

    internal static string SuggestedName(string path)
    {
        string leaf=Path.GetFileName(path.Replace('/','\\'));
        var invalid=Path.GetInvalidFileNameChars();
        string name=new string(leaf.Take(180).Select(c=>invalid.Contains(c)?'_':c).ToArray()).Trim(' ','.');
        return name.Length==0?"文件":Reserved(name)?"_"+name:name;
    }
}
