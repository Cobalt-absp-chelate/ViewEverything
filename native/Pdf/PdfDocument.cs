using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static ViewEverything.Native.PdfNative;

namespace ViewEverything.Native;

internal sealed class PdfPasswordException : Exception;

internal readonly record struct PdfGlyph(string Value, Rect Bounds);
internal readonly record struct PdfHit(int Page, int Start, int Length, string Excerpt)
{
    public override string ToString() => $"第 {Page + 1} 页  {Excerpt}";
}
internal sealed record PdfBookmark(string Title, int Page, IReadOnlyList<PdfBookmark> Children);
internal readonly record struct PdfComment(int Index, Rect Bounds, string Text);
internal sealed record PdfSnapshot(BitmapSource Bitmap, Size Points, PdfGlyph[] Glyphs, PdfComment[] Comments)
{
    internal PdfField[] Fields { get; init; } = [];
}

internal sealed partial class PdfDocument : IDisposable
{
    private IntPtr _document;
    private readonly FileStream _input;
    private readonly ReadBlock _readBlock;
    internal bool CanCopy { get; }
    internal bool CanPrint { get; }
    internal bool CanPrintHighQuality { get; }
    internal bool CanEditPages { get; }
    internal bool CanAnnotate { get; }
    internal bool CanFill { get; }
    internal bool IsEncrypted { get; }
    internal bool HasSignatures { get; }

    internal PdfDocument(string path, string? password = null)
    {
        _input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 128 * 1024, FileOptions.RandomAccess);
        _readBlock = ReadInput;
        try
        {
            if (_input.Length > uint.MaxValue) throw new IOException("PDF 文件超过读取器支持的 4 GB 上限。");
            lock (Gate)
            {
                Initialize();
                var access = new RandomFileAccess { Length = (uint)_input.Length, Read = _readBlock };
                _document = FPDF_LoadCustomDocument(ref access, password);
                if (_document == IntPtr.Zero)
                {
                    throw FPDF_GetLastError() switch
                    {
                        4 => new PdfPasswordException(),
                        5 => new IOException("此 PDF 使用了读取器无法打开的安全处理方式。"),
                        _ => new IOException("无法打开此 PDF 文件。")
                    };
                }
                uint grant = FPDF_GetDocPermissions(_document);
                bool unprotected = FPDF_GetSecurityHandlerRevision(_document) < 0;
                IsEncrypted = !unprotected;
                HasSignatures = FPDF_GetSignatureCount(_document) > 0;
                CanCopy = unprotected || (grant & 0x10) != 0;
                CanPrint = unprotected || (grant & 0x04) != 0;
                CanPrintHighQuality = unprotected || (grant & 0x800) != 0;
                CanEditPages = unprotected || (grant & 0x408) != 0;
                CanAnnotate = unprotected || (grant & 0x20) != 0;
                CanFill = unprotected || (grant & 0x120) != 0;
                if (FPDF_GetPageCount(_document) == 0) throw new IOException("此 PDF 没有可显示的页面。");
                InitializeForm();
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private int ReadInput(IntPtr parameter, uint position, IntPtr destination, uint length)
    {
        if (length == 0) return 1;
        if (length > int.MaxValue || (long)position + length > _input.Length) return 0;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(Math.Min((int)length, 128 * 1024));
        try
        {
            _input.Position = position;
            int offset = 0;
            while (offset < length)
            {
                int count = _input.Read(buffer, 0, Math.Min(buffer.Length, (int)length - offset));
                if (count <= 0) return 0;
                Marshal.Copy(buffer, 0, IntPtr.Add(destination, offset), count);
                offset += count;
            }
            return 1;
        }
        catch (IOException) { return 0; }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private IntPtr Handle => _document != IntPtr.Zero ? _document : throw new ObjectDisposedException(nameof(PdfDocument));

    internal int Count
    {
        get { lock (Gate) return FPDF_GetPageCount(Handle); }
    }

    private T WithPage<T>(int index, Func<IntPtr, T> read)
    {
        lock (Gate)
        {
            var page = FPDF_LoadPage(Handle, index);
            if (page == IntPtr.Zero) throw new IOException($"无法读取第 {index + 1} 页。");
            try
            {
                if (_form != IntPtr.Zero) OpenFormPage(index, page);
                return read(page);
            }
            finally
            {
                if (_form != IntPtr.Zero) CloseFormPage(page);
                FPDF_ClosePage(page);
            }
        }
    }

    private static T WithText<T>(IntPtr page, Func<IntPtr, T> read, T fallback)
    {
        var text = FPDFText_LoadPage(page);
        if (text == IntPtr.Zero) return fallback;
        try { return read(text); }
        finally { FPDFText_ClosePage(text); }
    }

    private static Size SizeOf(IntPtr page)
    {
        double width = FPDF_GetPageWidthF(page);
        double height = FPDF_GetPageHeightF(page);
        if (double.IsFinite(width) && double.IsFinite(height) && width > 0 && height > 0) return new Size(width, height);
        throw new IOException("PDF 页面尺寸无效。");
    }

    internal Size PageSize(int index) => WithPage(index, SizeOf);

    internal string PageLabel(int index)
    {
        lock (Gate) return ReadWide((buffer, length) => FPDF_GetPageLabel(Handle, index, buffer, length));
    }

    private static Rect ToDisplayRect(IntPtr page, double left, double bottom, double right, double top)
    {
        if (FPDF_PageToDevice(page, 0, 0, CoordinateScale, CoordinateScale, 0, left, bottom, out int x1, out int y1) == 0 ||
            FPDF_PageToDevice(page, 0, 0, CoordinateScale, CoordinateScale, 0, right, top, out int x2, out int y2) == 0)
            return Rect.Empty;
        double width = Math.Abs((double)x2 - x1) / CoordinateScale;
        double height = Math.Abs((double)y2 - y1) / CoordinateScale;
        return width > 0 && height > 0 ? new Rect(Math.Min(x1, x2) / (double)CoordinateScale,
            Math.Min(y1, y2) / (double)CoordinateScale, width, height) : Rect.Empty;
    }

    private static Position ToPdfPosition(IntPtr page, Point point)
    {
        FPDF_DeviceToPage(page, 0, 0, CoordinateScale, CoordinateScale, 0,
            (int)Math.Round(point.X * CoordinateScale), (int)Math.Round(point.Y * CoordinateScale), out double x, out double y);
        return new Position((float)x, (float)y);
    }

    private static string ReadWide(Func<IntPtr, uint, uint> read)
    {
        uint size = read(IntPtr.Zero, 0);
        if (size < 2 || size > 2_000_000) return "";
        IntPtr memory = Marshal.AllocHGlobal((int)size);
        try { return read(memory, size) == size ? Marshal.PtrToStringUni(memory, (int)size / 2 - 1) ?? "" : ""; }
        finally { Marshal.FreeHGlobal(memory); }
    }

    private static PdfGlyph[] ReadGlyphs(IntPtr page)
    {
        return WithText(page, text =>
        {
            var glyphs = new PdfGlyph[Math.Clamp(FPDFText_CountChars(text), 0, 250_000)];
            for (int index = 0; index < glyphs.Length; index++)
            {
                uint rune = FPDFText_GetUnicode(text, index);
                string value = Rune.IsValid((int)rune) && rune != 0 ? char.ConvertFromUtf32((int)rune) : "";
                Rect bounds = FPDFText_GetCharBox(text, index, out double left, out double right, out double bottom, out double top) != 0
                    ? ToDisplayRect(page, left, bottom, right, top) : Rect.Empty;
                glyphs[index] = new PdfGlyph(value, bounds);
            }
            return glyphs;
        }, Array.Empty<PdfGlyph>());
    }

    private static PdfComment[] ReadComments(IntPtr page)
    {
        var comments = new List<PdfComment>();
        int count = FPDFPage_GetAnnotCount(page);
        for (int index = 0; index < count; index++)
        {
            var annotation = FPDFPage_GetAnnot(page, index);
            if (annotation == IntPtr.Zero) continue;
            try
            {
                if (FPDFAnnot_GetSubtype(annotation) != TextNote || (FPDFAnnot_GetFlags(annotation) & 34) != 0 ||
                    FPDFAnnot_GetRect(annotation, out var box) == 0) continue;
                Rect bounds = ToDisplayRect(page, box.Left, box.Bottom, box.Right, box.Top);
                string text = ReadWide((buffer, length) => FPDFAnnot_GetStringValue(annotation, "Contents", buffer, length));
                if (!bounds.IsEmpty) comments.Add(new PdfComment(index, bounds, text));
            }
            finally { FPDFPage_CloseAnnot(annotation); }
        }
        return comments.ToArray();
    }

    internal PdfSnapshot Render(int index, double pixelWidth, double pixelHeight, bool includeText,
        CancellationToken cancellation = default, bool printing = false)
    {
        cancellation.ThrowIfCancellationRequested();
        return WithPage(index, page =>
        {
            cancellation.ThrowIfCancellationRequested();
            Size points = SizeOf(page);
            double scale = Math.Min(Math.Min(pixelWidth / points.Width, pixelHeight / points.Height),
                5500 / Math.Max(points.Width, points.Height));
            int width = Math.Max(1, (int)Math.Round(points.Width * scale));
            int height = Math.Max(1, (int)Math.Round(points.Height * scale));
            // Let PDFium draw directly into the destination bitmap. Format 3 is BGRx.
            var source=new WriteableBitmap(width,height,96,96,PixelFormats.Bgr32,null);
            source.Lock();
            IntPtr bitmap=IntPtr.Zero;
            try
            {
                bitmap=FPDFBitmap_CreateEx(width,height,3,source.BackBuffer,source.BackBufferStride);
                if(bitmap==IntPtr.Zero)throw new IOException("无法创建 PDF 页面图像。");
                FPDFBitmap_FillRect(bitmap,0,0,width,height,0xffffffff);
                FPDF_RenderPageBitmap(bitmap,page,0,0,width,height,0,Annotation | (printing?Printing:0));
                if(_form!=IntPtr.Zero)FPDF_FFLDraw(_form,bitmap,page,0,0,width,height,0,printing?Printing:0);
                cancellation.ThrowIfCancellationRequested();
                source.AddDirtyRect(new Int32Rect(0,0,width,height));
            }
            finally
            {
                if(bitmap!=IntPtr.Zero)FPDFBitmap_Destroy(bitmap);
                source.Unlock();
            }
            source.Freeze();
            return new PdfSnapshot(source,points,includeText?ReadGlyphs(page):[],
                includeText?ReadComments(page):[]){Fields=includeText?ReadFields(page):[]};
        });
    }

    internal PdfHit[] Find(int page, string query, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        return WithPage(page, handle => WithText(handle, text =>
        {
            var search = FPDFText_FindStart(text, query, 0, 0);
            if (search == IntPtr.Zero) return Array.Empty<PdfHit>();
            try
            {
                var result = new List<PdfHit>();
                while (result.Count < 200 && FPDFText_FindNext(search) != 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                    int start = FPDFText_GetSchResultIndex(search);
                    int length = FPDFText_GetSchCount(search);
                    var excerpt = new StringBuilder();
                    int stop = Math.Min(FPDFText_CountChars(text), start + length + 23);
                    for (int index = Math.Max(0, start - 19); index < stop; index++)
                    {
                        int rune = (int)FPDFText_GetUnicode(text, index);
                        if (rune == 10 || rune == 13) excerpt.Append(' ');
                        else if (rune != 0 && Rune.IsValid(rune)) excerpt.Append(char.ConvertFromUtf32(rune));
                    }
                    result.Add(new PdfHit(page, start, length, excerpt.ToString().Trim()));
                }
                return result.ToArray();
            }
            finally { FPDFText_FindClose(search); }
        }, Array.Empty<PdfHit>()));
    }

    internal PdfBookmark[] Bookmarks()
    {
        lock (Gate)
        {
            var seen = new HashSet<IntPtr>();
            PdfBookmark[] ReadLevel(IntPtr parent, int depth)
            {
                var entries = new List<PdfBookmark>();
                if (depth > 24) return entries.ToArray();
                for (var mark = FPDFBookmark_GetFirstChild(Handle, parent); mark != IntPtr.Zero && seen.Count < 6000;
                     mark = FPDFBookmark_GetNextSibling(Handle, mark))
                {
                    if (!seen.Add(mark)) break;
                    string title = ReadWide((buffer, length) => FPDFBookmark_GetTitle(mark, buffer, length));
                    var destination = FPDFBookmark_GetDest(Handle, mark);
                    int page = destination == IntPtr.Zero ? -1 : FPDFDest_GetDestPageIndex(Handle, destination);
                    var children = ReadLevel(mark, depth + 1);
                    entries.Add(new PdfBookmark(title.Length == 0 ? "未命名书签" : title, page, children));
                }
                return entries.ToArray();
            }
            return ReadLevel(IntPtr.Zero, 0);
        }
    }

    internal void Rotate(int index, int quarterTurns)
    {
        if (!CanEditPages) throw new InvalidOperationException("此 PDF 的权限禁止修改页面。");
        WithPage(index, page =>
        {
            FPDFPage_SetRotation(page, (FPDFPage_GetRotation(page) + quarterTurns + 4) % 4);
            return true;
        });
    }

    internal void Move(int page, int destination)
    {
        if (!CanEditPages) throw new InvalidOperationException("此 PDF 的权限禁止重新排序。");
        lock (Gate)
        {
            if (page == destination) return;
            if (FPDF_MovePages(Handle, [page], 1, destination) == 0) throw new IOException("无法移动此页面。");
        }
    }

    internal void Remove(int page)
    {
        if (!CanEditPages) throw new InvalidOperationException("此 PDF 的权限禁止移除页面。");
        lock (Gate)
        {
            if (FPDF_GetPageCount(Handle) <= 1) throw new InvalidOperationException("至少保留一页。");
            FPDFPage_Delete(Handle, page);
        }
    }

    internal void Import(PdfDocument source, int index)
    {
        if (!CanEditPages || !source.CanCopy || !source.CanEditPages)
            throw new InvalidOperationException("当前 PDF 权限禁止插入或复制页面。");
        lock (Gate)
        {
            if (FPDF_ImportPagesByIndex(Handle, source.Handle, null, 0, index) == 0)
                throw new IOException("无法插入所选 PDF 的页面。");
        }
    }

    private void Annotate(int index, int type, Action<IntPtr, IntPtr> write)
    {
        if (!CanAnnotate) throw new InvalidOperationException("此 PDF 的权限禁止添加标注。");
        WithPage(index, page =>
        {
            IntPtr annotation = FPDFPage_CreateAnnot(page, type);
            if (annotation == IntPtr.Zero) throw new IOException("无法创建 PDF 标注。");
            int created = FPDFPage_GetAnnotIndex(page, annotation);
            bool completed = false;
            try
            {
                FPDFAnnot_SetFlags(annotation, PrintAnnotation);
                write(page, annotation);
                completed = true;
                return true;
            }
            finally
            {
                FPDFPage_CloseAnnot(annotation);
                if (!completed && created >= 0) FPDFPage_RemoveAnnot(page, created);
            }
        });
    }

    private static void Ensure(bool success)
    {
        if (!success) throw new IOException("无法写入 PDF 标注。");
    }

    internal void Mark(int index, int start, int length, int type)
    {
        Annotate(index, type, (page, annotation) =>
        {
            var color = type == Highlight ? Colors.Gold : type == Underline ? Colors.DodgerBlue : Colors.Crimson;
            Ensure(FPDFAnnot_SetColor(annotation, 0, color.R, color.G, color.B, type == Highlight ? 110u : 240u) != 0);
            bool added = WithText(page, text =>
            {
                int count = FPDFText_CountRects(text, start, length);
                var union = new Rectangle { Left = float.MaxValue, Bottom = float.MaxValue, Right = float.MinValue, Top = float.MinValue };
                bool any = false;
                for (int part = 0; part < count; part++)
                {
                    if (FPDFText_GetRect(text, part, out double left, out double top, out double right, out double bottom) == 0) continue;
                    var quad = new Quad
                    {
                        First = new Position((float)left, (float)top), Second = new Position((float)right, (float)top),
                        Third = new Position((float)left, (float)bottom), Fourth = new Position((float)right, (float)bottom)
                    };
                    Ensure(FPDFAnnot_AppendAttachmentPoints(annotation, quad) != 0);
                    union.Left = Math.Min(union.Left, (float)left);
                    union.Right = Math.Max(union.Right, (float)right);
                    union.Bottom = Math.Min(union.Bottom, (float)bottom);
                    union.Top = Math.Max(union.Top, (float)top);
                    any = true;
                }
                return any && FPDFAnnot_SetRect(annotation, union) != 0;
            }, false);
            Ensure(added);
        });
    }

    internal void Draw(int index, IReadOnlyList<Point> points)
    {
        Annotate(index, Ink, (page, annotation) =>
        {
            var path = points.Select(point => ToPdfPosition(page, point)).ToArray();
            if (path.Length < 2) throw new InvalidOperationException("请在页面上绘制一条线。");
            var rect = new Rectangle
            {
                Left = path.Min(point => point.X) - 3, Right = path.Max(point => point.X) + 3,
                Top = path.Max(point => point.Y) + 3, Bottom = path.Min(point => point.Y) - 3
            };
            Ensure(FPDFAnnot_SetColor(annotation, 0, 32, 103, 211, 255) != 0);
            Ensure(FPDFAnnot_SetBorder(annotation, 0, 0, 2) != 0);
            Ensure(FPDFAnnot_AddInkStroke(annotation, path, (UIntPtr)path.Length) >= 0);
            Ensure(FPDFAnnot_SetRect(annotation, rect) != 0);
        });
    }

    internal void AddNote(int index, Point point, string text)
    {
        Annotate(index, TextNote, (page, annotation) =>
        {
            var at = ToPdfPosition(page, point);
            var rect = new Rectangle { Left = at.X, Right = at.X + 22, Bottom = at.Y - 22, Top = at.Y };
            Ensure(FPDFAnnot_SetRect(annotation, rect) != 0);
            Ensure(FPDFAnnot_SetColor(annotation, 0, 255, 224, 111, 255) != 0);
            Ensure(FPDFAnnot_SetStringValue(annotation, "Contents", text) != 0);
        });
    }

    internal void ChangeNote(int index, int annotationIndex, string? text)
    {
        if (!CanAnnotate) throw new InvalidOperationException("此 PDF 的权限禁止修改标注。");
        WithPage(index, page =>
        {
            if (text == null)
            {
                Ensure(FPDFPage_RemoveAnnot(page, annotationIndex) != 0);
                return true;
            }
            var annotation = FPDFPage_GetAnnot(page, annotationIndex);
            if (annotation == IntPtr.Zero) throw new IOException("此批注已不存在。");
            try { Ensure(FPDFAnnot_SetStringValue(annotation, "Contents", text) != 0); }
            finally { FPDFPage_CloseAnnot(annotation); }
            return true;
        });
    }

    private static void WriteFile(IntPtr document, Stream output)
    {
        Exception? error = null;
        WriteBlock write = (writer, source, size) =>
        {
            if (size > int.MaxValue) return 0;
            byte[] buffer = ArrayPool<byte>.Shared.Rent(Math.Min((int)size, 128 * 1024));
            try
            {
                int offset = 0;
                while (offset < size)
                {
                    int count = Math.Min(buffer.Length, (int)size - offset);
                    Marshal.Copy(IntPtr.Add(source, offset), buffer, 0, count);
                    output.Write(buffer, 0, count);
                    offset += count;
                }
                return 1;
            }
            catch (Exception failure)
            {
                error = failure;
                return 0;
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
        };
        var callback = new FileWrite { Version = 1, Write = write };
        int saved = FPDF_SaveAsCopy(document, ref callback, 2);
        GC.KeepAlive(write);
        if (saved == 0 || error != null) throw new IOException("无法写入 PDF 文件。", error);
    }

    private static void Commit(string path, Action<Stream> write)
    {
        string target = Path.GetFullPath(path);
        string temp = Path.Combine(Path.GetDirectoryName(target)!, $".vieweverything-{Guid.NewGuid():N}.pdf");
        bool committed = false;
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                write(output);
                output.Flush(true);
            }
            File.Move(temp, target, true);
            committed = true;
        }
        finally
        {
            if (!committed)
            {
                try { File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private void WriteOriginal(string path)
    {
        Commit(path, output =>
        {
            _input.Position = 0;
            _input.CopyTo(output);
        });
    }

    internal void Save(string path, bool edited, int[]? pages = null)
    {
        if (pages != null && (!CanCopy || !CanEditPages)) throw new InvalidOperationException("此 PDF 的权限禁止导出页面。");
        lock (Gate)
        {
            var handle = Handle;
            if (!edited && pages == null)
            {
                WriteOriginal(path);
                return;
            }
            if (pages == null)
            {
                Commit(path, output => WriteFile(handle, output));
                return;
            }
            var extract = FPDF_CreateNewDocument();
            if (extract == IntPtr.Zero) throw new IOException("无法创建新 PDF。");
            try
            {
                if (FPDF_ImportPagesByIndex(extract, handle, pages, (uint)pages.Length, 0) == 0)
                    throw new IOException("无法复制所选页面。");
                Commit(path, output => WriteFile(extract, output));
            }
            finally { FPDF_CloseDocument(extract); }
        }
    }

    public void Dispose()
    {
        lock (Gate)
        {
            DisposeForm();
            if (_document != IntPtr.Zero) FPDF_CloseDocument(_document);
            _document = IntPtr.Zero;
            _input.Dispose();
            GC.KeepAlive(_readBlock);
        }
    }
}
