using System.Runtime.InteropServices;

namespace StudyCompanion.Helpers
{
    /// <summary>
    /// NativeAOT-safe source-generated P/Invoke bindings for the official PDFium C API
    /// (bblanchon.PDFium.Win32, without V8/JavaScript).
    /// Note: On Windows x64/ARM64 (LLP64), C <c>unsigned long</c> is 32-bit <see cref="uint"/>.
    /// </summary>
    internal static partial class PdfiumInterop
    {
        private const string Lib = "pdfium";

        public const int FPDFBitmap_BGRA = 4;

        public const int FPDF_ANNOT = 0x01;
        public const int FPDF_LCD_TEXT = 0x02;

        public const uint PDFACTION_GOTO = 1;
        public const uint PDFACTION_URI = 3;

        public const uint PDFDEST_VIEW_XYZ = 1;
        public const uint PDFDEST_VIEW_FITH = 3;
        public const uint PDFDEST_VIEW_FITR = 5;
        public const uint PDFDEST_VIEW_FITBH = 7;

        public const uint FPDF_ERR_SUCCESS = 0;
        public const uint FPDF_ERR_FILE = 2;
        public const uint FPDF_ERR_FORMAT = 3;
        public const uint FPDF_ERR_PASSWORD = 4;
        public const uint FPDF_ERR_SECURITY = 5;

        [StructLayout(LayoutKind.Sequential)]
        public struct FsSizeF
        {
            public float Width;
            public float Height;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct FsRectF
        {
            public float Left;
            public float Top;
            public float Right;
            public float Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        public unsafe struct FpdfFileAccess
        {
            public uint FileLen;
            public delegate* unmanaged[Cdecl]<nint, uint, byte*, uint, int> GetBlock;
            public nint Param;
        }

        [LibraryImport(Lib)]
        public static partial void FPDF_InitLibrary();

        [LibraryImport(Lib)]
        public static unsafe partial nint FPDF_LoadCustomDocument(FpdfFileAccess* pFileAccess, nint password);

        [LibraryImport(Lib)]
        public static partial void FPDF_CloseDocument(nint document);

        [LibraryImport(Lib)]
        public static partial uint FPDF_GetLastError();

        [LibraryImport(Lib)]
        public static partial int FPDF_GetPageCount(nint document);

        [LibraryImport(Lib)]
        public static partial int FPDF_GetPageSizeByIndexF(nint document, int page_index, out FsSizeF size);

        [LibraryImport(Lib)]
        public static partial nint FPDF_LoadPage(nint document, int page_index);

        [LibraryImport(Lib)]
        public static partial void FPDF_ClosePage(nint page);

        [LibraryImport(Lib)]
        public static partial float FPDF_GetPageWidthF(nint page);

        [LibraryImport(Lib)]
        public static partial float FPDF_GetPageHeightF(nint page);

        [LibraryImport(Lib)]
        public static partial int FPDF_PageToDevice(
            nint page,
            int start_x,
            int start_y,
            int size_x,
            int size_y,
            int rotate,
            double page_x,
            double page_y,
            out int device_x,
            out int device_y);

        [LibraryImport(Lib)]
        public static partial int FPDF_DeviceToPage(
            nint page,
            int start_x,
            int start_y,
            int size_x,
            int size_y,
            int rotate,
            int device_x,
            int device_y,
            out double page_x,
            out double page_y);

        [LibraryImport(Lib)]
        public static partial nint FPDFText_LoadPage(nint page);

        [LibraryImport(Lib)]
        public static partial void FPDFText_ClosePage(nint text_page);

        [LibraryImport(Lib)]
        public static partial int FPDFText_CountChars(nint text_page);

        [LibraryImport(Lib)]
        public static partial uint FPDFText_GetUnicode(nint text_page, int index);

        [LibraryImport(Lib)]
        public static partial int FPDFText_GetCharIndexAtPos(
            nint text_page,
            double x,
            double y,
            double xTolerance,
            double yTolerance);

        [LibraryImport(Lib)]
        public static unsafe partial int FPDFText_GetText(
            nint text_page,
            int start_index,
            int count,
            ushort* result);

        [LibraryImport(Lib)]
        public static partial int FPDFText_CountRects(nint text_page, int start_index, int count);

        [LibraryImport(Lib)]
        public static partial int FPDFText_GetRect(
            nint text_page,
            int rect_index,
            out double left,
            out double top,
            out double right,
            out double bottom);

        [LibraryImport(Lib)]
        public static partial nint FPDFBitmap_CreateEx(
            int width,
            int height,
            int format,
            nint first_scan,
            int stride);

        [LibraryImport(Lib)]
        public static partial void FPDFBitmap_FillRect(
            nint bitmap,
            int left,
            int top,
            int width,
            int height,
            uint color);

        [LibraryImport(Lib)]
        public static partial void FPDF_RenderPageBitmap(
            nint bitmap,
            nint page,
            int start_x,
            int start_y,
            int size_x,
            int size_y,
            int rotate,
            int flags);

        [LibraryImport(Lib)]
        public static partial void FPDFBitmap_Destroy(nint bitmap);

        [LibraryImport(Lib)]
        public static partial int FPDFLink_Enumerate(nint page, ref int start_pos, out nint link_annot);

        [LibraryImport(Lib)]
        public static partial int FPDFLink_GetAnnotRect(nint link_annot, out FsRectF rect);

        [LibraryImport(Lib)]
        public static partial nint FPDFLink_GetDest(nint document, nint link_annot);

        [LibraryImport(Lib)]
        public static partial nint FPDFLink_GetAction(nint link_annot);

        [LibraryImport(Lib)]
        public static partial uint FPDFAction_GetType(nint action);

        [LibraryImport(Lib)]
        public static partial nint FPDFAction_GetDest(nint document, nint action);

        [LibraryImport(Lib)]
        public static partial uint FPDFAction_GetURIPath(nint document, nint action, nint buffer, uint buflen);

        [LibraryImport(Lib)]
        public static partial int FPDFDest_GetDestPageIndex(nint document, nint dest);

        [LibraryImport(Lib)]
        public static partial int FPDFDest_GetLocationInPage(
            nint dest,
            out int hasXVal,
            out int hasYVal,
            out int hasZoomVal,
            out float x,
            out float y,
            out float zoom);

        [LibraryImport(Lib)]
        public static unsafe partial uint FPDFDest_GetView(nint dest, out uint pNumParams, float* pParams);

        [LibraryImport(Lib)]
        public static partial nint FPDFBookmark_GetFirstChild(nint document, nint bookmark);

        [LibraryImport(Lib)]
        public static partial nint FPDFBookmark_GetNextSibling(nint document, nint bookmark);

        [LibraryImport(Lib)]
        public static partial uint FPDFBookmark_GetTitle(nint bookmark, nint buffer, uint buflen);

        [LibraryImport(Lib)]
        public static partial nint FPDFBookmark_GetDest(nint document, nint bookmark);

        [LibraryImport(Lib)]
        public static partial nint FPDFBookmark_GetAction(nint bookmark);
    }
}

