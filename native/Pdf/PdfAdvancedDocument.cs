using System;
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

internal readonly record struct PdfField(int Index, Rect Bounds, int Type, string Name, string Value, bool ReadOnly, string[] Options, int[] Selected);

internal sealed partial class PdfDocument
{
    private const string BookmarkKey = "VEUserBookmark";
    private IntPtr _form;
    private IntPtr _formInfo;
    private int _formPageIndex = -1;
    private IntPtr _formPage;
    private static readonly FormInvalidate IgnoreFormInvalidation = (information, page, left, top, right, bottom) => { };
    private FormGetPage? _formGetPage;

    private void InitializeForm()
    {
        if (FPDF_GetFormType(Handle) != 1) return;
        // The v1 struct begins with an int then callback slots aligned to pointer size.
        // Only the invalidation and page lookup callbacks are needed for native form controls.
        _formInfo = Marshal.AllocHGlobal(48 * IntPtr.Size);
        Marshal.Copy(new byte[48 * IntPtr.Size], 0, _formInfo, 48 * IntPtr.Size);
        Marshal.WriteInt32(_formInfo, 1);
        _formGetPage = (information, document, index) => index == _formPageIndex ? _formPage : IntPtr.Zero;
        Marshal.WriteIntPtr(_formInfo, 2 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(IgnoreFormInvalidation));
        Marshal.WriteIntPtr(_formInfo, 9 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_formGetPage));
        _form = FPDFDOC_InitFormFillEnvironment(Handle, _formInfo);
    }

    private void DisposeForm()
    {
        if (_form != IntPtr.Zero) FPDFDOC_ExitFormFillEnvironment(_form);
        _form = IntPtr.Zero;
        _formGetPage = null;
        if (_formInfo != IntPtr.Zero) Marshal.FreeHGlobal(_formInfo);
        _formInfo = IntPtr.Zero;
    }

    private void OpenFormPage(int index, IntPtr page)
    {
        _formPage = page;
        _formPageIndex = index;
        FORM_OnAfterLoadPage(page, _form);
    }

    private void CloseFormPage(IntPtr page)
    {
        FORM_OnBeforeClosePage(page, _form);
        _formPage = IntPtr.Zero;
        _formPageIndex = -1;
    }

    private PdfField[] ReadFields(IntPtr page)
    {
        if (_form == IntPtr.Zero) return [];
        var fields = new List<PdfField>();
        int count = FPDFPage_GetAnnotCount(page);
        for (int index = 0; index < count; index++)
        {
            var annotation = FPDFPage_GetAnnot(page, index);
            if (annotation == IntPtr.Zero) continue;
            try
            {
                if (FPDFAnnot_GetSubtype(annotation) != Widget || (FPDFAnnot_GetFlags(annotation) & 34) != 0 ||
                    FPDFAnnot_GetRect(annotation, out var box) == 0) continue;
                int type = FPDFAnnot_GetFormFieldType(_form, annotation);
                if (type is < 2 or > 6) continue;
                Rect bounds = ToDisplayRect(page, box.Left, box.Bottom, box.Right, box.Top);
                if (bounds.IsEmpty) continue;
                string name = ReadWide((buffer, length) => FPDFAnnot_GetFormFieldName(_form, annotation, buffer, length));
                string value = ReadWide((buffer, length) => FPDFAnnot_GetFormFieldValue(_form, annotation, buffer, length));
                int flags = FPDFAnnot_GetFormFieldFlags(_form, annotation);
                int options = Math.Clamp(FPDFAnnot_GetOptionCount(_form, annotation), 0, 5000);
                var labels = new string[options];
                var selected = new List<int>();
                for (int item = 0; item < options; item++)
                {
                    labels[item] = ReadWide((buffer, length) => FPDFAnnot_GetOptionLabel(_form, annotation, item, buffer, length));
                    if (FPDFAnnot_IsOptionSelected(_form, annotation, item) != 0) selected.Add(item);
                }
                fields.Add(new PdfField(index, bounds, type, name, value, (flags & 1) != 0, labels, selected.ToArray()));
            }
            finally { FPDFPage_CloseAnnot(annotation); }
        }
        return fields.ToArray();
    }

    internal void Fill(int pageIndex, PdfField field, string? text, int? option)
    {
        if (!CanFill || field.ReadOnly || _form == IntPtr.Zero) throw new InvalidOperationException("此 PDF 表单字段为只读。");
        WithPage(pageIndex, page =>
        {
            var widget = FPDFPage_GetAnnot(page, field.Index);
            if (widget == IntPtr.Zero) throw new IOException("无法找到表单字段。");
            try
            {
                if (field.Type is 2 or 3)
                {
                    var center = ToPdfPosition(page, new Point(field.Bounds.X + field.Bounds.Width / 2, field.Bounds.Y + field.Bounds.Height / 2));
                    FORM_OnMouseMove(_form, page, 0, center.X, center.Y);
                    FORM_OnLButtonDown(_form, page, 0, center.X, center.Y);
                    FORM_OnLButtonUp(_form, page, 0, center.X, center.Y);
                }
                else
                {
                    Ensure(FORM_SetFocusedAnnot(_form, widget) != 0);
                    if (option is { } choice) Ensure(FORM_SetIndexSelected(_form, page, choice, 1) != 0);
                    else
                    {
                        FORM_SelectAllText(_form, page);
                        FORM_ReplaceSelection(_form, page, text ?? "");
                    }
                }
                FORM_ForceToKillFocus(_form);
                return true;
            }
            finally { FPDFPage_CloseAnnot(widget); }
        });
    }

    internal void Crop(int index, Rect region)
    {
        if (!CanEditPages) throw new InvalidOperationException("此 PDF 的权限禁止裁剪。");
        WithPage(index, page =>
        {
            var first = ToPdfPosition(page, region.TopLeft);
            var last = ToPdfPosition(page, region.BottomRight);
            if (Math.Abs(first.X - last.X) < 3 || Math.Abs(first.Y - last.Y) < 3)
                throw new InvalidOperationException("请拖动选取更大的裁剪区域。");
            FPDFPage_SetCropBox(page, Math.Min(first.X, last.X), Math.Min(first.Y, last.Y),
                Math.Max(first.X, last.X), Math.Max(first.Y, last.Y));
            return true;
        });
    }

    internal void StampBitmap(int index, Point position, BitmapSource image, double widthInPoints, string description)
    {
        BitmapSource bitmapImage = image.Format == PixelFormats.Bgra32 ? image : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        int stride = bitmapImage.PixelWidth * 4;
        var bytes = new byte[stride * bitmapImage.PixelHeight];
        bitmapImage.CopyPixels(bytes, stride, 0);
        Annotate(index, Stamp, (page, annotation) =>
        {
            var size = SizeOf(page);
            double width = Math.Min(widthInPoints, size.Width * .72);
            double height = width * bitmapImage.PixelHeight / bitmapImage.PixelWidth;
            var at = new Point(Math.Clamp(position.X, 0, 1 - width / size.Width), Math.Clamp(position.Y, 0, Math.Max(0, 1 - height / size.Height)));
            double bottom = Math.Min(1, at.Y + height / size.Height);
            var lowerLeft = ToPdfPosition(page, new Point(at.X, bottom));
            var lowerRight = ToPdfPosition(page, new Point(at.X + width / size.Width, bottom));
            var upperLeft = ToPdfPosition(page, at);
            var rect = new Rectangle { Left = Math.Min(lowerRight.X, upperLeft.X), Right = Math.Max(lowerRight.X, upperLeft.X),
                Bottom = Math.Min(lowerRight.Y, upperLeft.Y), Top = Math.Max(lowerRight.Y, upperLeft.Y) };
            Ensure(FPDFAnnot_SetRect(annotation, rect) != 0);
            Ensure(FPDFAnnot_SetStringValue(annotation, "Contents", description) != 0);
            var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            var bitmap = IntPtr.Zero;
            var pageObject = IntPtr.Zero;
            try
            {
                bitmap = FPDFBitmap_CreateEx(bitmapImage.PixelWidth, bitmapImage.PixelHeight, 4, pin.AddrOfPinnedObject(), stride);
                pageObject = FPDFPageObj_NewImageObj(Handle);
                Ensure(bitmap != IntPtr.Zero && pageObject != IntPtr.Zero);
                Ensure(FPDFImageObj_SetBitmap(IntPtr.Zero, 0, pageObject, bitmap) != 0);
                var matrix = new PdfNative.Matrix(lowerRight.X - lowerLeft.X, lowerRight.Y - lowerLeft.Y,
                    upperLeft.X - lowerLeft.X, upperLeft.Y - lowerLeft.Y, lowerLeft.X, lowerLeft.Y);
                Ensure(FPDFPageObj_SetMatrix(pageObject, matrix) != 0);
                Ensure(FPDFAnnot_AppendObject(annotation, pageObject) != 0);
                pageObject = IntPtr.Zero;
            }
            finally
            {
                if (pageObject != IntPtr.Zero) FPDFPageObj_Destroy(pageObject);
                if (bitmap != IntPtr.Zero) FPDFBitmap_Destroy(bitmap);
                pin.Free();
            }
        });
    }

    private static int FindBookmark(IntPtr page, out string title)
    {
        title = "";
        int count = FPDFPage_GetAnnotCount(page);
        for (int index = 0; index < count; index++)
        {
            var annotation = FPDFPage_GetAnnot(page, index);
            if (annotation == IntPtr.Zero) continue;
            try
            {
                if (FPDFAnnot_GetSubtype(annotation) != TextNote) continue;
                title = ReadWide((buffer, length) => FPDFAnnot_GetStringValue(annotation, BookmarkKey, buffer, length));
                if (title.Length > 0) return index;
            }
            finally { FPDFPage_CloseAnnot(annotation); }
        }
        return -1;
    }

    internal string PageBookmark(int index) => WithPage(index, page => { FindBookmark(page, out var title); return title; });

    internal void UpdateBookmark(int index, string? title)
    {
        if (!CanAnnotate) throw new InvalidOperationException("此 PDF 的权限禁止添加书签。");
        WithPage(index, page =>
        {
            int existing = FindBookmark(page, out _);
            if (existing >= 0) Ensure(FPDFPage_RemoveAnnot(page, existing) != 0);
            return true;
        });
        if (title == null) return;
        Annotate(index, TextNote, (page, annotation) =>
        {
            var box = new Rectangle { Left = 0, Right = 1, Bottom = 0, Top = 1 };
            Ensure(FPDFAnnot_SetRect(annotation, box) != 0);
            Ensure(FPDFAnnot_SetStringValue(annotation, BookmarkKey, title) != 0);
            Ensure(FPDFAnnot_SetFlags(annotation, 34) != 0);
        });
    }

    internal string PageText(int index)
    {
        if (!CanCopy) throw new InvalidOperationException("此 PDF 的权限禁止导出文字。");
        return WithPage(index, page => string.Concat(ReadGlyphs(page).Select(glyph => glyph.Value)));
    }
}
