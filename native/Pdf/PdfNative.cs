using System;
using System.Runtime.InteropServices;

namespace ViewEverything.Native;

internal static class PdfNative
{
    private const string Library = "pdfium";
    internal static readonly object Gate = new();
    private static bool _initialized;

    internal static void Initialize()
    {
        if (_initialized) return;
        FPDF_InitLibrary();
        _initialized = true;
    }

    internal const int Annotation = 0x01;
    internal const int Printing = 0x800;
    internal const int TextNote = 1;
    internal const int Highlight = 9;
    internal const int Underline = 10;
    internal const int Strikeout = 12;
    internal const int Ink = 15;
    internal const int Stamp = 13;
    internal const int Widget = 20;
    internal const int PrintAnnotation = 4;
    internal const int CoordinateScale = 10000;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int ReadBlock(IntPtr parameter, uint position, IntPtr buffer, uint size);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int WriteBlock(IntPtr writer, IntPtr buffer, uint size);

    [StructLayout(LayoutKind.Sequential)]
    internal struct RandomFileAccess
    {
        internal uint Length;
        internal ReadBlock Read;
        internal IntPtr Parameter;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FileWrite
    {
        internal int Version;
        internal WriteBlock Write;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Rectangle
    {
        internal float Left;
        internal float Top;
        internal float Right;
        internal float Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Position(float X, float Y);

    [StructLayout(LayoutKind.Sequential)]
    internal struct Quad
    {
        internal Position First;
        internal Position Second;
        internal Position Third;
        internal Position Fourth;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Matrix(float A, float B, float C, float D, float E, float F);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void FormInvalidate(IntPtr information, IntPtr page, double left, double top, double right, double bottom);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate IntPtr FormGetPage(IntPtr information, IntPtr document, int page);

    [DllImport(Library)] private static extern void FPDF_InitLibrary();
    [DllImport(Library)] internal static extern IntPtr FPDF_LoadCustomDocument(ref RandomFileAccess access, [MarshalAs(UnmanagedType.LPUTF8Str)] string? password);
    [DllImport(Library)] internal static extern uint FPDF_GetLastError();
    [DllImport(Library)] internal static extern void FPDF_CloseDocument(IntPtr document);
    [DllImport(Library)] internal static extern uint FPDF_GetDocPermissions(IntPtr document);
    [DllImport(Library)] internal static extern int FPDF_GetSecurityHandlerRevision(IntPtr document);
    [DllImport(Library)] internal static extern int FPDF_GetSignatureCount(IntPtr document);
    [DllImport(Library)] internal static extern int FPDF_GetPageCount(IntPtr document);
    [DllImport(Library)] internal static extern IntPtr FPDF_LoadPage(IntPtr document, int index);
    [DllImport(Library)] internal static extern void FPDF_ClosePage(IntPtr page);
    [DllImport(Library)] internal static extern float FPDF_GetPageWidthF(IntPtr page);
    [DllImport(Library)] internal static extern float FPDF_GetPageHeightF(IntPtr page);
    [DllImport(Library)] internal static extern uint FPDF_GetPageLabel(IntPtr document, int index, IntPtr buffer, uint length);
    [DllImport(Library)] internal static extern IntPtr FPDFBitmap_Create(int width, int height, int alpha);
    [DllImport(Library)] internal static extern int FPDFBitmap_FillRect(IntPtr bitmap, int x, int y, int width, int height, uint color);
    [DllImport(Library)] internal static extern void FPDFBitmap_Destroy(IntPtr bitmap);
    [DllImport(Library)] internal static extern IntPtr FPDFBitmap_GetBuffer(IntPtr bitmap);
    [DllImport(Library)] internal static extern int FPDFBitmap_GetStride(IntPtr bitmap);
    [DllImport(Library)] internal static extern void FPDF_RenderPageBitmap(IntPtr bitmap, IntPtr page, int x, int y, int width, int height, int rotate, int flags);
    [DllImport(Library)] internal static extern int FPDF_PageToDevice(IntPtr page, int startX, int startY, int width, int height, int rotate, double pageX, double pageY, out int deviceX, out int deviceY);
    [DllImport(Library)] internal static extern int FPDF_DeviceToPage(IntPtr page, int startX, int startY, int width, int height, int rotate, int deviceX, int deviceY, out double pageX, out double pageY);

    [DllImport(Library)] internal static extern IntPtr FPDFText_LoadPage(IntPtr page);
    [DllImport(Library)] internal static extern void FPDFText_ClosePage(IntPtr textPage);
    [DllImport(Library)] internal static extern int FPDFText_CountChars(IntPtr textPage);
    [DllImport(Library)] internal static extern uint FPDFText_GetUnicode(IntPtr textPage, int index);
    [DllImport(Library)] internal static extern int FPDFText_GetCharBox(IntPtr textPage, int index, out double left, out double right, out double bottom, out double top);
    [DllImport(Library)] internal static extern IntPtr FPDFText_FindStart(IntPtr textPage, [MarshalAs(UnmanagedType.LPWStr)] string query, uint flags, int index);
    [DllImport(Library)] internal static extern int FPDFText_FindNext(IntPtr search);
    [DllImport(Library)] internal static extern int FPDFText_GetSchResultIndex(IntPtr search);
    [DllImport(Library)] internal static extern int FPDFText_GetSchCount(IntPtr search);
    [DllImport(Library)] internal static extern void FPDFText_FindClose(IntPtr search);
    [DllImport(Library)] internal static extern int FPDFText_CountRects(IntPtr textPage, int start, int count);
    [DllImport(Library)] internal static extern int FPDFText_GetRect(IntPtr textPage, int index, out double left, out double top, out double right, out double bottom);

    [DllImport(Library)] internal static extern IntPtr FPDFBookmark_GetFirstChild(IntPtr document, IntPtr parent);
    [DllImport(Library)] internal static extern IntPtr FPDFBookmark_GetNextSibling(IntPtr document, IntPtr bookmark);
    [DllImport(Library)] internal static extern uint FPDFBookmark_GetTitle(IntPtr bookmark, IntPtr buffer, uint length);
    [DllImport(Library)] internal static extern IntPtr FPDFBookmark_GetDest(IntPtr document, IntPtr bookmark);
    [DllImport(Library)] internal static extern int FPDFDest_GetDestPageIndex(IntPtr document, IntPtr destination);

    [DllImport(Library)] internal static extern int FPDFPage_GetRotation(IntPtr page);
    [DllImport(Library)] internal static extern void FPDFPage_SetRotation(IntPtr page, int rotation);
    [DllImport(Library)] internal static extern IntPtr FPDF_CreateNewDocument();
    [DllImport(Library)] internal static extern void FPDFPage_Delete(IntPtr document, int page);
    [DllImport(Library)] internal static extern int FPDF_MovePages(IntPtr document, [In] int[] pages, uint count, int destination);
    [DllImport(Library)] internal static extern int FPDF_ImportPagesByIndex(IntPtr destination, IntPtr source, [In] int[]? pages, uint count, int index);
    [DllImport(Library)] internal static extern int FPDF_SaveAsCopy(IntPtr document, ref FileWrite writer, uint flags);

    [DllImport(Library)] internal static extern IntPtr FPDFPage_CreateAnnot(IntPtr page, int type);
    [DllImport(Library)] internal static extern void FPDFPage_CloseAnnot(IntPtr annotation);
    [DllImport(Library)] internal static extern int FPDFPage_GetAnnotIndex(IntPtr page, IntPtr annotation);
    [DllImport(Library)] internal static extern int FPDFPage_RemoveAnnot(IntPtr page, int index);
    [DllImport(Library)] internal static extern int FPDFPage_GetAnnotCount(IntPtr page);
    [DllImport(Library)] internal static extern IntPtr FPDFPage_GetAnnot(IntPtr page, int index);
    [DllImport(Library)] internal static extern int FPDFAnnot_GetSubtype(IntPtr annotation);
    [DllImport(Library)] internal static extern int FPDFAnnot_GetRect(IntPtr annotation, out Rectangle rectangle);
    [DllImport(Library)] internal static extern int FPDFAnnot_SetRect(IntPtr annotation, in Rectangle rectangle);
    [DllImport(Library)] internal static extern int FPDFAnnot_SetFlags(IntPtr annotation, int flags);
    [DllImport(Library)] internal static extern int FPDFAnnot_SetColor(IntPtr annotation, int type, uint red, uint green, uint blue, uint alpha);
    [DllImport(Library)] internal static extern int FPDFAnnot_AppendAttachmentPoints(IntPtr annotation, in Quad quad);
    [DllImport(Library)] internal static extern int FPDFAnnot_AddInkStroke(IntPtr annotation, [In] Position[] points, UIntPtr count);
    [DllImport(Library)] internal static extern int FPDFAnnot_SetBorder(IntPtr annotation, float horizontalRadius, float verticalRadius, float width);
    [DllImport(Library)] internal static extern int FPDFAnnot_SetStringValue(IntPtr annotation, [MarshalAs(UnmanagedType.LPUTF8Str)] string key, [MarshalAs(UnmanagedType.LPWStr)] string value);
    [DllImport(Library)] internal static extern uint FPDFAnnot_GetStringValue(IntPtr annotation, [MarshalAs(UnmanagedType.LPUTF8Str)] string key, IntPtr buffer, uint length);
    [DllImport(Library)] internal static extern int FPDFAnnot_GetFlags(IntPtr annotation);
    [DllImport(Library)] internal static extern int FPDFAnnot_AppendObject(IntPtr annotation, IntPtr pageObject);
    [DllImport(Library)] internal static extern IntPtr FPDFPageObj_NewImageObj(IntPtr document);
    [DllImport(Library)] internal static extern void FPDFPageObj_Destroy(IntPtr pageObject);
    [DllImport(Library)] internal static extern int FPDFPageObj_SetMatrix(IntPtr pageObject, in Matrix matrix);
    [DllImport(Library)] internal static extern int FPDFImageObj_SetBitmap(IntPtr pages, int count, IntPtr pageObject, IntPtr bitmap);
    [DllImport(Library)] internal static extern IntPtr FPDFBitmap_CreateEx(int width, int height, int format, IntPtr buffer, int stride);
    [DllImport(Library)] internal static extern void FPDFPage_SetCropBox(IntPtr page, float left, float bottom, float right, float top);

    [DllImport(Library)] internal static extern int FPDF_GetFormType(IntPtr document);
    [DllImport(Library)] internal static extern IntPtr FPDFDOC_InitFormFillEnvironment(IntPtr document, IntPtr information);
    [DllImport(Library)] internal static extern void FPDFDOC_ExitFormFillEnvironment(IntPtr form);
    [DllImport(Library)] internal static extern void FORM_OnAfterLoadPage(IntPtr page, IntPtr form);
    [DllImport(Library)] internal static extern void FORM_OnBeforeClosePage(IntPtr page, IntPtr form);
    [DllImport(Library)] internal static extern void FPDF_FFLDraw(IntPtr form, IntPtr bitmap, IntPtr page, int x, int y, int width, int height, int rotate, int flags);
    [DllImport(Library)] internal static extern int FPDFAnnot_GetFormFieldType(IntPtr form, IntPtr annotation);
    [DllImport(Library)] internal static extern int FPDFAnnot_GetFormFieldFlags(IntPtr form, IntPtr annotation);
    [DllImport(Library)] internal static extern uint FPDFAnnot_GetFormFieldName(IntPtr form, IntPtr annotation, IntPtr buffer, uint length);
    [DllImport(Library)] internal static extern uint FPDFAnnot_GetFormFieldValue(IntPtr form, IntPtr annotation, IntPtr buffer, uint length);
    [DllImport(Library)] internal static extern int FPDFAnnot_GetOptionCount(IntPtr form, IntPtr annotation);
    [DllImport(Library)] internal static extern uint FPDFAnnot_GetOptionLabel(IntPtr form, IntPtr annotation, int index, IntPtr buffer, uint length);
    [DllImport(Library)] internal static extern int FPDFAnnot_IsOptionSelected(IntPtr form, IntPtr annotation, int index);
    [DllImport(Library)] internal static extern int FORM_SetFocusedAnnot(IntPtr form, IntPtr annotation);
    [DllImport(Library)] internal static extern int FORM_SelectAllText(IntPtr form, IntPtr page);
    [DllImport(Library)] internal static extern void FORM_ReplaceSelection(IntPtr form, IntPtr page, [MarshalAs(UnmanagedType.LPWStr)] string text);
    [DllImport(Library)] internal static extern int FORM_ForceToKillFocus(IntPtr form);
    [DllImport(Library)] internal static extern int FORM_SetIndexSelected(IntPtr form, IntPtr page, int option, int selected);
    [DllImport(Library)] internal static extern int FORM_OnLButtonDown(IntPtr form, IntPtr page, int modifiers, double x, double y);
    [DllImport(Library)] internal static extern int FORM_OnLButtonUp(IntPtr form, IntPtr page, int modifiers, double x, double y);
    [DllImport(Library)] internal static extern int FORM_OnMouseMove(IntPtr form, IntPtr page, int modifiers, double x, double y);
}
