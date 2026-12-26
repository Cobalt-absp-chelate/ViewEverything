using System.Buffers;
using System.Text.Json;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Compressors.BZip2;
using SharpCompress.Compressors.Xz;
using SharpCompress.IO;
using SharpCompress.Readers;

namespace ViewEverything;

internal static class Archives
{
    private const int EntryLimit = 10_000;
    private static readonly HashSet<IWin32Window> ActiveExtractions = [];
    private static readonly string[] SequentialExtensions =
        [".tar.gz", ".tgz", ".tar.bz2", ".tbz", ".tbz2", ".tar.xz", ".txz"];

    internal static async Task Handle(IWin32Window owner, string kind, JsonElement message, string source, Action<object> send)
    {
        var request = message.GetProperty("request").GetString();
        if (kind == "archiveList")
        {
            try
            {
                var listing = await Task.Run(() => List(source));
                send(new
                {
                    kind = "archiveListResult",
                    request,
                    listing.entries,
                    listing.truncated,
                    listing.revision
                });
            }
            catch (Exception error)
            {
                System.Diagnostics.Debug.WriteLine(error);
                send(new { kind = "archiveListResult", request, error = "无法读取压缩包，文件可能已损坏、加密或格式不受支持。" });
            }
            return;
        }

        if (!ActiveExtractions.Add(owner))
        {
            send(new { kind = "archiveExtractResult", request, status = "error", error = "请先完成正在进行的提取。" });
            return;
        }

        try
        {
            int id = message.GetProperty("entry").GetInt32();
            string? revision = message.GetProperty("revision").GetString();
            var entry = await Task.Run(() => GetEntry(source, id, revision));
            if (owner is Control { IsDisposed: true })
                return;

            using var dialog = new SaveFileDialog
            {
                Title = "提取文件",
                FileName = SuggestedName(entry.path),
                Filter = "所有文件|*.*",
                AddExtension = false,
                OverwritePrompt = true,
                RestoreDirectory = true
            };
            if (dialog.ShowDialog(owner) != DialogResult.OK)
            {
                send(new { kind = "archiveExtractResult", request, status = "cancelled" });
                return;
            }

            string destination = dialog.FileName;
            if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase))
                throw new IOException("The archive cannot be replaced by its own entry.");

            bool overwrite = File.Exists(destination);
            await Task.Run(() => Extract(source, destination, entry, revision, overwrite));
            send(new { kind = "archiveExtractResult", request, status = "saved" });
        }
        catch (ArchiveChangedException)
        {
            send(new { kind = "archiveExtractResult", request, status = "error", error = "压缩包已更改。请重新打开后再提取。" });
        }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine(error);
            send(new { kind = "archiveExtractResult", request, status = "error", error = "无法提取这个文件。" });
        }
        finally
        {
            ActiveExtractions.Remove(owner);
        }
    }

    private static (EntryRow[] entries, bool truncated, string revision) List(string source)
    {
        using var stream = File.OpenRead(source);
        string revision = Revision(source, stream);
        var entries = Read(source, stream, items => items.Take(EntryLimit + 1).Select(item => item.Info).ToArray());
        return (entries.Length > EntryLimit ? entries[..EntryLimit] : entries, entries.Length > EntryLimit, revision);
    }

    private static EntryRow GetEntry(string source, int id, string? revision)
    {
        using var stream = File.OpenRead(source);
        CheckRevision(source, stream, revision);
        return Read(source, stream, items =>
        {
            EntryRow result = FindEntry(items, id).Info;
            if (!result.extractable)
                throw new InvalidDataException("The archive entry cannot be extracted.");
            return result;
        });
    }

    private static void Extract(string source, string destination, EntryRow expected, string? revision, bool overwrite)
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
        if (SequentialExtensions.Any(extension => source.EndsWith(extension, StringComparison.OrdinalIgnoreCase)))
        {
            using var reader = ReaderFactory.OpenReader(stream);
            return operation(ReadSequential(source, reader));
        }

        string extension = Path.GetExtension(source);
        if (extension.Equals(".bz2", StringComparison.OrdinalIgnoreCase))
        {
            if (!BZip2Stream.IsBZip2(stream))
                throw new InvalidDataException("Invalid BZip2 stream.");
            stream.Position = 0;
            return operation([new Candidate(StreamEntry(source), () => BZip2Stream.Create(
                stream, SharpCompress.Compressors.CompressionMode.Decompress, decompressConcatenated: true, leaveOpen: true))]);
        }

        if (extension.Equals(".xz", StringComparison.OrdinalIgnoreCase))
        {
            if (!XZStream.IsXZStream(stream))
                throw new InvalidDataException("Invalid XZ stream.");
            stream.Position = 0;
            return operation([new Candidate(StreamEntry(source), () => new XZStream(SharpCompressStream.CreateNonDisposing(stream)))]);
        }

        using var archive = ArchiveFactory.OpenArchive(stream);
        return operation(archive.Entries.Select((item, id) => new Candidate(Describe(source, item, id), item.OpenEntryStream)));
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

    private static string SuggestedName(string path)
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
    private sealed record EntryRow(int id, string path, long? size, bool directory, bool extractable);
    private sealed class ArchiveChangedException : IOException;
}
