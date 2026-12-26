using System;
using System.Buffers;
using System.IO;
using System.IO.Compression;
using System.Threading;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace ViewEverything.Native;

internal sealed partial class PdfDocument
{
    internal const long MaxRewriteBytes = 150L * 1024 * 1024;
    internal bool CanRewrite => !IsEncrypted && !HasSignatures && _input.Length <= MaxRewriteBytes;

    internal (long Original, long Output) RewriteCopy(string target, bool edited, string? password, CancellationToken cancellation)
    {
        if (!CanRewrite) throw new InvalidOperationException("此 PDF 超过大小上限，或包含加密和签名保护。");
        string directory = Path.GetDirectoryName(Path.GetFullPath(target))!;
        string id = Guid.NewGuid().ToString("N");
        string snapshot = Path.Combine(Path.GetTempPath(), $".vieweverything-input-{id}.tmp");
        string optimized = Path.Combine(directory, $".vieweverything-output-{id}.tmp");
        try
        {
            cancellation.ThrowIfCancellationRequested();
            Save(snapshot, edited);
            long originalSize = new FileInfo(snapshot).Length;
            if (originalSize > MaxRewriteBytes) throw new IOException("PDF 超过 150 MB 的重写上限。");
            using (var document = PdfReader.Open(snapshot, PdfDocumentOpenMode.Modify))
            {
                if (password != null)
                {
                    document.SecurityHandler.SetEncryptionToV5();
                    document.SecuritySettings.UserPassword = password;
                    document.SecuritySettings.OwnerPassword = password;
                }
                else
                {
                    foreach (var entry in document.Internals.GetAllObjects())
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (entry is PdfDictionary dictionary) Recompress(dictionary, cancellation);
                    }
                }
                document.Save(optimized);
            }
            cancellation.ThrowIfCancellationRequested();
            long outputSize = new FileInfo(optimized).Length;
            string output = password == null && outputSize >= originalSize ? snapshot : optimized;
            using (var checkedPdf = new PdfDocument(output, password))
            {
                if (checkedPdf.Count != Count || password != null && !checkedPdf.IsEncrypted)
                    throw new IOException("重写后的 PDF 无法通过验证。");
            }
            cancellation.ThrowIfCancellationRequested();
            if (output == snapshot)
                Commit(target, stream => { using var source = File.OpenRead(snapshot); source.CopyTo(stream); });
            else File.Move(output, target, true);
            return (originalSize, output == snapshot ? originalSize : outputSize);
        }
        finally
        {
            TryDelete(snapshot);
            TryDelete(optimized);
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void Recompress(PdfDictionary item, CancellationToken cancellation)
    {
        if (item.Stream is not { Length: > 16 and <= 32_000_000 } stream) return;
        var filterEntry = item.Elements["/Filter"];
        string filter = filterEntry is PdfName named ? named.Value : "";
        string type = item.Elements["/Type"] is PdfName typed ? typed.Value : "";
        if (type is "/XRef" or "/ObjStm" or "/Metadata" || filter is not ("" or "/FlateDecode") ||
            filter.Length == 0 && filterEntry != null) return;
        try
        {
            byte[] original = stream.Value;
            using var output = new MemoryStream();
            using (var compress = new ZLibStream(output, CompressionLevel.SmallestSize, true))
            {
                if (filter.Length == 0) compress.Write(original);
                else
                {
                    using var uncompress = new ZLibStream(new MemoryStream(original, false), CompressionMode.Decompress);
                    byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
                    try
                    {
                        int read, expanded = 0;
                        while ((read = uncompress.Read(buffer)) > 0)
                        {
                            cancellation.ThrowIfCancellationRequested();
                            expanded += read;
                            if (expanded > 64_000_000) return;
                            compress.Write(buffer, 0, read);
                        }
                    }
                    finally { ArrayPool<byte>.Shared.Return(buffer); }
                }
            }
            if (output.Length + (filter.Length == 0 ? 26 : 0) >= original.Length) return;
            stream.Value = output.ToArray();
            if (filter.Length == 0) item.Elements.SetName("/Filter", "/FlateDecode");
        }
        catch (InvalidDataException) { }
    }
}
