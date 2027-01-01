using System.Buffers;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Compressors.BZip2;
using SharpCompress.Compressors.Xz;
using SharpCompress.IO;
using SharpCompress.Readers;

namespace ViewEverything.Native;

internal static class Archives
{
    private const int EntryLimit = 10_000;

    internal static (EntryRow[] entries, bool truncated, string revision) List(string source)
    {
        using var stream = File.OpenRead(source);
        string revision = Revision(source, stream);
        var entries = Read(source, stream, items => items.Take(EntryLimit + 1).Select(item => item.Info).ToArray());
        return (entries.Length > EntryLimit ? entries[..EntryLimit] : entries, entries.Length > EntryLimit, revision);
    }

    internal static void Extract(string source, string destination, EntryRow expected, string? revision, bool overwrite)
    {
        using var stream = File.OpenRead(source);
        CheckRevision(source, stream, revision);
        Read(source, stream, items =>
        {
            Candidate item = FindEntry(items, expected.id);
            if (item.Info != expected)
                throw new ArchiveChangedException();

            string directory = Path.GetDirectoryName(destination)!;
            string temporary = Path.Combine(directory, $".ViewEverything-{Guid.NewGuid():N}.tmp");
            bool created = false;
            try
            {
                using (var input = item.Open())
                using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    CopyEntry(input, output, expected.size);
                }

                File.Move(temporary, destination, overwrite);
                created = false;
            }
            finally
            {
                if (created)
                    File.Delete(temporary);
            }

            return true;
        });
    }

    private static void CopyEntry(Stream input, Stream output, long? expectedSize)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(81_920);
        try
        {
            long total = 0;
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) != 0)
            {
                if (expectedSize is long limit && read > limit - total)
                    throw new InvalidDataException("The archive entry exceeds its recorded size.");

                output.Write(buffer, 0, read);
                total += read;
            }

            if (expectedSize.HasValue && total != expectedSize)
                throw new InvalidDataException("The archive entry is incomplete.");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static T Read<T>(string source, Stream stream, Func<IEnumerable<Candidate>, T> operation)
    {
        Span<byte> signature=stackalloc byte[6];
        int count=stream.Read(signature);
        stream.Position=0;
        var header=signature[..count];
        bool bz=header.StartsWith("BZh"u8),xz=header.StartsWith((ReadOnlySpan<byte>)[253,55,122,88,90,0]);
        if (header.StartsWith((ReadOnlySpan<byte>)[31,139,8]) || ((bz || xz) && IsCompressedTar(stream,bz)))
        {
            using var reader = ReaderFactory.OpenReader(stream);
            return operation(ReadSequential(source, reader));
        }


        if (bz)
        {
            if (!BZip2Stream.IsBZip2(stream))
                throw new InvalidDataException("Invalid BZip2 stream.");
            stream.Position = 0;
            return operation([new Candidate(StreamEntry(source), () => BZip2Stream.Create(
                stream, SharpCompress.Compressors.CompressionMode.Decompress, decompressConcatenated: true, leaveOpen: true))]);
        }

        if (xz)
        {
            if (!XZStream.IsXZStream(stream))
                throw new InvalidDataException("Invalid XZ stream.");
            stream.Position = 0;
            return operation([new Candidate(StreamEntry(source), () => new XZStream(SharpCompressStream.CreateNonDisposing(stream)))]);
        }

        using var archive = ArchiveFactory.OpenArchive(stream);
        return operation(archive.Entries.Select((item, id) => new Candidate(Describe(source, item, id), item.OpenEntryStream)));
    }

    private static bool IsCompressedTar(Stream stream,bool bz)
    {
        try{
            using Stream data=bz ? BZip2Stream.Create(stream,SharpCompress.Compressors.CompressionMode.Decompress,decompressConcatenated:true,leaveOpen:true)
                : new XZStream(SharpCompressStream.CreateNonDisposing(stream));
            Span<byte> block=stackalloc byte[262];
            return data.ReadAtLeast(block,262,false)==262 && block[257..].SequenceEqual("ustar"u8);
        }finally{stream.Position=0;}
    }

    private static IEnumerable<Candidate> ReadSequential(string source, IReader reader)
    {
        int id = 0;
        while (reader.MoveToNextEntry())
            yield return new Candidate(Describe(source, reader.Entry, id++), reader.OpenEntryStream);
    }

    private static Candidate FindEntry(IEnumerable<Candidate> items, int id)
    {
        if (id < 0 || id >= EntryLimit)
            throw new InvalidDataException("Invalid archive entry.");
        return items.ElementAtOrDefault(id) ?? throw new ArchiveChangedException();
    }

    private static EntryRow Describe(string source, IEntry entry, int id)
    {
        string path = string.IsNullOrEmpty(entry.Key)
            ? Path.GetFileNameWithoutExtension(source)
            : entry.Key;
        bool extractable = !entry.IsDirectory && !entry.IsEncrypted && string.IsNullOrEmpty(entry.LinkTarget) &&
            entry is not IArchiveEntry { IsComplete: false };
        return new EntryRow(id, path, Math.Max(0, entry.Size), entry.IsDirectory, extractable);
    }

    private static EntryRow StreamEntry(string source) => new(0, Path.GetFileNameWithoutExtension(source), null, false, true);

    internal static string SuggestedName(string path)
    {
        string leaf = path.Replace('\\', '/').Split('/').LastOrDefault() ?? "";
        char[] invalid = Path.GetInvalidFileNameChars();
        string name = new string(leaf.Select(c => invalid.Contains(c) ? '_' : c).Take(180).ToArray()).Trim(' ', '.');
        if (name.Length == 0)
            return "文件";

        string stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" ||
            (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && "123456789¹²³".Contains(stem[3])))
        {
            return "_" + name;
        }

        return name;
    }

    private static string Revision(string path, FileStream stream) => $"{stream.Length}:{File.GetLastWriteTimeUtc(path).Ticks}";

    private static void CheckRevision(string path, FileStream stream, string? revision)
    {
        if (!string.Equals(Revision(path, stream), revision, StringComparison.Ordinal))
            throw new ArchiveChangedException();
    }

    private sealed record Candidate(EntryRow Info, Func<Stream> Open);
    internal sealed record EntryRow(int id, string path, long? size, bool directory, bool extractable)
    {
        public string DisplaySize => size is long n && !directory ? Ui.Size(n) : "—";
        public string Type => directory?"文件夹":Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
    }
    private sealed class ArchiveChangedException : IOException;
}
