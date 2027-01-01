using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using StudyCompanion.Models;

namespace StudyCompanion.Helpers
{
    /// <summary>
    /// Thread-safe, NativeAOT-compatible wrapper around a single PDFium document handle.
    /// Streams bytes directly from a <see cref="FileStream"/> via <c>FPDF_LoadCustomDocument</c>
    /// so Unicode Windows paths work reliably and large PDFs stay off the managed heap.
    /// </summary>
    public sealed unsafe class PdfiumDocument : IDisposable
    {
        private const double PointsToDips = 96.0 / 72.0;
        private const int DeviceNormScale = 10000;
        private const int MaxOutlineItems = 2000;
        private const int MaxOutlineDepth = 5;
        private const int MaxCachedTextPages = 3;

        private sealed record CachedTextPage(int PageIndex, nint PageHandle, nint TextPageHandle, int CharCount);

        private static readonly object SyncRoot = new();
        private static bool _libraryInitialized;

        private readonly FileStream _stream;
        private readonly Dictionary<int, IReadOnlyList<PdfPageLink>> _linksCache = new();
        private readonly LinkedList<CachedTextPage> _textPageCache = new();

        private GCHandle _selfHandle;
        private PdfiumInterop.FpdfFileAccess* _fileAccess;
        private nint _doc;
        private bool _disposed;

        public int PageCount { get; }
        public IReadOnlyList<(double WidthDip, double HeightDip)> PageSizes { get; }
        public IReadOnlyList<PdfOutlineEntry> Outlines { get; }

        private PdfiumDocument(
            FileStream stream,
            GCHandle selfHandle,
            PdfiumInterop.FpdfFileAccess* fileAccess,
            nint doc)
        {
            _stream = stream;
            _selfHandle = selfHandle;
            _fileAccess = fileAccess;
            _doc = doc;

            int count = PdfiumInterop.FPDF_GetPageCount(doc);
            if (count < 0) count = 0;
            PageCount = count;

            var sizes = new (double WidthDip, double HeightDip)[count];
            for (int i = 0; i < count; i++)
            {
                if (PdfiumInterop.FPDF_GetPageSizeByIndexF(doc, i, out PdfiumInterop.FsSizeF sz) != 0 &&
                    sz.Width > 0 && sz.Height > 0)
                {
                    sizes[i] = (sz.Width * PointsToDips, sz.Height * PointsToDips);
                }
                else
                {
                    nint page = PdfiumInterop.FPDF_LoadPage(doc, i);
                    if (page != 0)
                    {
                        try
                        {
                            float w = Math.Max(1f, PdfiumInterop.FPDF_GetPageWidthF(page));
                            float h = Math.Max(1f, PdfiumInterop.FPDF_GetPageHeightF(page));
                            sizes[i] = (w * PointsToDips, h * PointsToDips);
                        }
                        finally
                        {
                            PdfiumInterop.FPDF_ClosePage(page);
                        }
                    }
                    else
                    {
                        sizes[i] = (595.28 * PointsToDips, 841.89 * PointsToDips);
                    }
                }
            }

            PageSizes = sizes;
            Outlines = ExtractOutlinesInternal(doc, count);
        }

        public static PdfiumDocument Open(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                throw new FileNotFoundException("PDF-Datei wurde nicht gefunden.", filePath);
            }

            FileStream stream = new(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                bufferSize: 16384);

            bool ownershipTransferred = false;
            GCHandle selfHandle = default;
            PdfiumInterop.FpdfFileAccess* accessPtr = null;

            try
            {
                long length = stream.Length;
                if (length <= 0 || length > uint.MaxValue)
                {
                    throw new InvalidOperationException("PDF-Datei ist leer oder größer als 4 GB.");
                }

                lock (SyncRoot)
                {
                    EnsureLibraryInitialized();

                    selfHandle = GCHandle.Alloc(stream);
                    accessPtr = (PdfiumInterop.FpdfFileAccess*)NativeMemory.AllocZeroed(
                        (nuint)sizeof(PdfiumInterop.FpdfFileAccess));
                    accessPtr->FileLen = (uint)length;
                    accessPtr->GetBlock = &ReadBlockCallback;
                    accessPtr->Param = GCHandle.ToIntPtr(selfHandle);

                    nint doc = PdfiumInterop.FPDF_LoadCustomDocument(accessPtr, 0);
                    if (doc == 0)
                    {
                        uint err = PdfiumInterop.FPDF_GetLastError();
                        string msg = err switch
                        {
                            PdfiumInterop.FPDF_ERR_PASSWORD => "Diese PDF-Datei ist passwortgeschützt.",
                            PdfiumInterop.FPDF_ERR_SECURITY => "Die Sicherheitseinstellungen dieser PDF-Datei werden nicht unterstützt.",
                            PdfiumInterop.FPDF_ERR_FORMAT => "Die PDF-Datei ist beschädigt oder hat ein ungültiges Format.",
                            PdfiumInterop.FPDF_ERR_FILE => "Die PDF-Datei konnte nicht gelesen werden.",
                            _ => $"Die PDF-Datei konnte nicht geöffnet werden (Fehlercode {err})."
                        };
                        throw new InvalidOperationException(msg);
                    }

                    ownershipTransferred = true;
                    return new PdfiumDocument(stream, selfHandle, accessPtr, doc);
                }
            }
            finally
            {
                if (!ownershipTransferred)
                {
                    if (accessPtr != null) NativeMemory.Free(accessPtr);
                    if (selfHandle.IsAllocated) selfHandle.Free();
                    stream.Dispose();
                }
            }
        }

        private static void EnsureLibraryInitialized()
        {
            if (!_libraryInitialized)
            {
                PdfiumInterop.FPDF_InitLibrary();
                _libraryInitialized = true;
            }
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static int ReadBlockCallback(nint param, uint position, byte* pBuf, uint size)
        {
            if (param == 0 || pBuf == null)
            {
                return 0;
            }

            try
            {
                GCHandle handle = GCHandle.FromIntPtr(param);
                if (handle.Target is not FileStream stream)
                {
                    return 0;
                }

                if (size == 0)
                {
                    return 1;
                }

                long targetPos = position;
                int requested = (int)Math.Min(size, int.MaxValue);
                if (targetPos + requested > stream.Length)
                {
                    return 0;
                }

                Span<byte> dest = new(pBuf, requested);
                stream.Position = targetPos;

                int total = 0;
                while (total < requested)
                {
                    int read = stream.Read(dest.Slice(total));
                    if (read <= 0)
                    {
                        return 0;
                    }
                    total += read;
                }

                return 1;
            }
            catch
            {
                return 0;
            }
        }

        public bool TryRenderPageAndExtractLinks(
            int pageIndex,
            int pixelWidth,
            int pixelHeight,
            byte[] destinationBgra,
            out IReadOnlyList<PdfPageLink> links)
        {
            links = Array.Empty<PdfPageLink>();
            if (pixelWidth <= 0 || pixelHeight <= 0 || pageIndex < 0)
            {
                return false;
            }

            long requiredBytes = (long)pixelWidth * pixelHeight * 4L;
            if (destinationBgra.Length < requiredBytes)
            {
                return false;
            }

            lock (SyncRoot)
            {
                if (_disposed || _doc == 0 || pageIndex >= PageCount)
                {
                    return false;
                }

                nint page = PdfiumInterop.FPDF_LoadPage(_doc, pageIndex);
                if (page == 0)
                {
                    return false;
                }

                try
                {
                    fixed (byte* pBuf = destinationBgra)
                    {
                        nint bmp = PdfiumInterop.FPDFBitmap_CreateEx(
                            pixelWidth,
                            pixelHeight,
                            PdfiumInterop.FPDFBitmap_BGRA,
                            (nint)pBuf,
                            pixelWidth * 4);

                        if (bmp == 0)
                        {
                            return false;
                        }

                        try
                        {
                            PdfiumInterop.FPDFBitmap_FillRect(bmp, 0, 0, pixelWidth, pixelHeight, 0xFFFFFFFFu);
                            PdfiumInterop.FPDF_RenderPageBitmap(
                                bmp,
                                page,
                                0,
                                0,
                                pixelWidth,
                                pixelHeight,
                                rotate: 0,
                                flags: PdfiumInterop.FPDF_ANNOT | PdfiumInterop.FPDF_LCD_TEXT);
                        }
                        finally
                        {
                            PdfiumInterop.FPDFBitmap_Destroy(bmp);
                        }
                    }

                    if (!_linksCache.TryGetValue(pageIndex, out IReadOnlyList<PdfPageLink>? cachedLinks))
                    {
                        cachedLinks = ExtractLinksForPageLocked(page, pageIndex);
                        _linksCache[pageIndex] = cachedLinks;
                    }

                    links = cachedLinks;
                    return true;
                }
                finally
                {
                    PdfiumInterop.FPDF_ClosePage(page);
                }
            }
        }

        public IReadOnlyList<PdfPageLink> GetPageLinks(int pageIndex)
        {
            if (pageIndex < 0)
            {
                return Array.Empty<PdfPageLink>();
            }

            lock (SyncRoot)
            {
                if (_disposed || _doc == 0 || pageIndex >= PageCount)
                {
                    return Array.Empty<PdfPageLink>();
                }

                if (_linksCache.TryGetValue(pageIndex, out IReadOnlyList<PdfPageLink>? cached))
                {
                    return cached;
                }

                nint page = PdfiumInterop.FPDF_LoadPage(_doc, pageIndex);
                if (page == 0)
                {
                    return Array.Empty<PdfPageLink>();
                }

                try
                {
                    IReadOnlyList<PdfPageLink> extracted = ExtractLinksForPageLocked(page, pageIndex);
                    _linksCache[pageIndex] = extracted;
                    return extracted;
                }
                finally
                {
                    PdfiumInterop.FPDF_ClosePage(page);
                }
            }
        }

        public int GetPageCharCount(int pageIndex)
        {
            if (pageIndex < 0) return 0;
            lock (SyncRoot)
            {
                CachedTextPage? tp = GetOrLoadTextPageLocked(pageIndex);
                return tp?.CharCount ?? 0;
            }
        }

        public bool TryGetCharIndexAtNormalizedPoint(
            int pageIndex,
            float nx,
            float ny,
            double tolerancePoints,
            out int charIndex)
        {
            charIndex = -1;
            if (pageIndex < 0) return false;

            lock (SyncRoot)
            {
                CachedTextPage? tp = GetOrLoadTextPageLocked(pageIndex);
                if (tp is null || tp.CharCount <= 0)
                {
                    return false;
                }

                int devX = (int)Math.Round(Math.Clamp(nx, 0f, 1f) * DeviceNormScale);
                int devY = (int)Math.Round(Math.Clamp(ny, 0f, 1f) * DeviceNormScale);
                if (PdfiumInterop.FPDF_DeviceToPage(
                        tp.PageHandle, 0, 0, DeviceNormScale, DeviceNormScale, 0,
                        devX, devY, out double pdfX, out double pdfY) == 0)
                {
                    return false;
                }

                int idx = PdfiumInterop.FPDFText_GetCharIndexAtPos(
                    tp.TextPageHandle,
                    pdfX,
                    pdfY,
                    tolerancePoints,
                    tolerancePoints);

                if (idx >= 0 && idx < tp.CharCount)
                {
                    charIndex = idx;
                    return true;
                }

                return false;
            }
        }

        public bool TryGetWordRange(int pageIndex, int charIndex, out int startChar, out int charCount)
        {
            startChar = 0;
            charCount = 0;
            if (pageIndex < 0 || charIndex < 0) return false;

            lock (SyncRoot)
            {
                CachedTextPage? tp = GetOrLoadTextPageLocked(pageIndex);
                if (tp is null || charIndex >= tp.CharCount)
                {
                    return false;
                }

                uint hitCode = PdfiumInterop.FPDFText_GetUnicode(tp.TextPageHandle, charIndex);
                if (IsWordBreak(hitCode))
                {
                    return false;
                }

                int left = charIndex;
                while (left > 0 && !IsWordBreak(PdfiumInterop.FPDFText_GetUnicode(tp.TextPageHandle, left - 1)))
                {
                    left--;
                }

                int right = charIndex;
                while (right + 1 < tp.CharCount && !IsWordBreak(PdfiumInterop.FPDFText_GetUnicode(tp.TextPageHandle, right + 1)))
                {
                    right++;
                }

                startChar = left;
                charCount = right - left + 1;
                return charCount > 0;
            }
        }

        public List<PdfNormalizedRect> GetSelectionRects(int pageIndex, int startChar, int charCount)
        {
            List<PdfNormalizedRect> rects = new();
            if (pageIndex < 0 || charCount <= 0)
            {
                return rects;
            }

            lock (SyncRoot)
            {
                CachedTextPage? tp = GetOrLoadTextPageLocked(pageIndex);
                if (tp is null || tp.CharCount <= 0)
                {
                    return rects;
                }

                int s = Math.Clamp(startChar, 0, tp.CharCount - 1);
                int c = Math.Clamp(charCount, 1, tp.CharCount - s);
                int rectCount = PdfiumInterop.FPDFText_CountRects(tp.TextPageHandle, s, c);

                for (int i = 0; i < rectCount; i++)
                {
                    if (PdfiumInterop.FPDFText_GetRect(
                            tp.TextPageHandle, i,
                            out double left, out double top, out double right, out double bottom) == 0)
                    {
                        continue;
                    }

                    if (PdfiumInterop.FPDF_PageToDevice(
                            tp.PageHandle, 0, 0, DeviceNormScale, DeviceNormScale, 0,
                            left, top, out int ax, out int ay) == 0 ||
                        PdfiumInterop.FPDF_PageToDevice(
                            tp.PageHandle, 0, 0, DeviceNormScale, DeviceNormScale, 0,
                            right, bottom, out int bx, out int by) == 0)
                    {
                        continue;
                    }

                    float nl = Math.Clamp(Math.Min(ax, bx) / (float)DeviceNormScale, 0f, 1f);
                    float nt = Math.Clamp(Math.Min(ay, by) / (float)DeviceNormScale, 0f, 1f);
                    float nr = Math.Clamp(Math.Max(ax, bx) / (float)DeviceNormScale, 0f, 1f);
                    float nb = Math.Clamp(Math.Max(ay, by) / (float)DeviceNormScale, 0f, 1f);

                    if (nr > nl && nb > nt)
                    {
                        rects.Add(new PdfNormalizedRect(nl, nt, nr - nl, nb - nt));
                    }
                }
            }

            return rects;
        }

        public string GetPageTextRange(int pageIndex, int startChar, int charCount)
        {
            if (pageIndex < 0 || charCount <= 0)
            {
                return string.Empty;
            }

            lock (SyncRoot)
            {
                CachedTextPage? tp = GetOrLoadTextPageLocked(pageIndex);
                if (tp is null || tp.CharCount <= 0)
                {
                    return string.Empty;
                }

                int s = Math.Clamp(startChar, 0, tp.CharCount - 1);
                int c = Math.Clamp(charCount, 1, tp.CharCount - s);
                ushort[] buffer = new ushort[c + 1];

                fixed (ushort* pBuf = buffer)
                {
                    int written = PdfiumInterop.FPDFText_GetText(tp.TextPageHandle, s, c, pBuf);
                    if (written <= 1)
                    {
                        return string.Empty;
                    }

                    return new string((char*)pBuf, 0, Math.Min(written - 1, buffer.Length - 1));
                }
            }
        }

        private CachedTextPage? GetOrLoadTextPageLocked(int pageIndex)
        {
            if (_disposed || _doc == 0 || pageIndex < 0 || pageIndex >= PageCount)
            {
                return null;
            }

            LinkedListNode<CachedTextPage>? node = _textPageCache.First;
            while (node is not null)
            {
                if (node.Value.PageIndex == pageIndex)
                {
                    if (node != _textPageCache.First)
                    {
                        _textPageCache.Remove(node);
                        _textPageCache.AddFirst(node);
                    }
                    return node.Value;
                }
                node = node.Next;
            }

            nint page = PdfiumInterop.FPDF_LoadPage(_doc, pageIndex);
            if (page == 0)
            {
                return null;
            }

            nint textPage = PdfiumInterop.FPDFText_LoadPage(page);
            if (textPage == 0)
            {
                PdfiumInterop.FPDF_ClosePage(page);
                return null;
            }

            while (_textPageCache.Count >= MaxCachedTextPages && _textPageCache.Last is { } oldest)
            {
                _textPageCache.RemoveLast();
                PdfiumInterop.FPDFText_ClosePage(oldest.Value.TextPageHandle);
                PdfiumInterop.FPDF_ClosePage(oldest.Value.PageHandle);
            }

            int charCount = Math.Max(0, PdfiumInterop.FPDFText_CountChars(textPage));
            CachedTextPage entry = new(pageIndex, page, textPage, charCount);
            _textPageCache.AddFirst(entry);
            return entry;
        }

        private void CloseAllTextPagesLocked()
        {
            foreach (CachedTextPage tp in _textPageCache)
            {
                PdfiumInterop.FPDFText_ClosePage(tp.TextPageHandle);
                PdfiumInterop.FPDF_ClosePage(tp.PageHandle);
            }
            _textPageCache.Clear();
        }

        private static bool IsWordBreak(uint codePoint) =>
            codePoint == 0 || (codePoint <= 0xFFFF && (char.IsWhiteSpace((char)codePoint) || char.IsControl((char)codePoint)));

        private IReadOnlyList<PdfPageLink> ExtractLinksForPageLocked(nint page, int pageIndex)
        {
            List<PdfPageLink>? result = null;
            int startPos = 0;

            while (PdfiumInterop.FPDFLink_Enumerate(page, ref startPos, out nint linkAnnot) != 0)
            {
                if (linkAnnot == 0) continue;

                if (PdfiumInterop.FPDFLink_GetAnnotRect(linkAnnot, out PdfiumInterop.FsRectF rect) == 0)
                {
                    continue;
                }

                if (PdfiumInterop.FPDF_PageToDevice(
                        page, 0, 0, DeviceNormScale, DeviceNormScale, 0,
                        rect.Left, rect.Top, out int ax, out int ay) == 0 ||
                    PdfiumInterop.FPDF_PageToDevice(
                        page, 0, 0, DeviceNormScale, DeviceNormScale, 0,
                        rect.Right, rect.Bottom, out int bx, out int by) == 0)
                {
                    continue;
                }

                float left = Math.Clamp(Math.Min(ax, bx) / (float)DeviceNormScale, 0f, 1f);
                float top = Math.Clamp(Math.Min(ay, by) / (float)DeviceNormScale, 0f, 1f);
                float right = Math.Clamp(Math.Max(ax, bx) / (float)DeviceNormScale, 0f, 1f);
                float bottom = Math.Clamp(Math.Max(ay, by) / (float)DeviceNormScale, 0f, 1f);

                float width = right - left;
                float height = bottom - top;
                if (width <= 0.001f || height <= 0.001f)
                {
                    continue;
                }

                PdfNormalizedRect bounds = new(left, top, width, height);

                nint dest = PdfiumInterop.FPDFLink_GetDest(_doc, linkAnnot);
                if (dest != 0)
                {
                    if (TryResolveDestLocked(dest, page, pageIndex, out int targetPage, out float nx, out float ny))
                    {
                        result ??= new List<PdfPageLink>();
                        result.Add(new PdfPageLink
                        {
                            Bounds = bounds,
                            Kind = PdfLinkKind.InternalDest,
                            TargetPageIndex = targetPage,
                            TargetNormalizedX = nx,
                            TargetNormalizedY = ny,
                            Tooltip = $"Springe zu Seite {targetPage + 1}"
                        });
                    }
                    continue;
                }

                nint action = PdfiumInterop.FPDFLink_GetAction(linkAnnot);
                if (action == 0) continue;

                uint actionType = PdfiumInterop.FPDFAction_GetType(action);
                if (actionType == PdfiumInterop.PDFACTION_GOTO)
                {
                    nint actionDest = PdfiumInterop.FPDFAction_GetDest(_doc, action);
                    if (actionDest != 0 &&
                        TryResolveDestLocked(actionDest, page, pageIndex, out int targetPage, out float nx, out float ny))
                    {
                        result ??= new List<PdfPageLink>();
                        result.Add(new PdfPageLink
                        {
                            Bounds = bounds,
                            Kind = PdfLinkKind.InternalDest,
                            TargetPageIndex = targetPage,
                            TargetNormalizedX = nx,
                            TargetNormalizedY = ny,
                            Tooltip = $"Springe zu Seite {targetPage + 1}"
                        });
                    }
                }
                else if (actionType == PdfiumInterop.PDFACTION_URI)
                {
                    string? uri = ReadActionUriLocked(action);
                    if (!string.IsNullOrWhiteSpace(uri) && IsAllowedExternalUri(uri))
                    {
                        result ??= new List<PdfPageLink>();
                        result.Add(new PdfPageLink
                        {
                            Bounds = bounds,
                            Kind = PdfLinkKind.ExternalUri,
                            Uri = uri,
                            Tooltip = $"Link öffnen: {uri}"
                        });
                    }
                }
            }

            return result is { Count: > 0 } ? result : Array.Empty<PdfPageLink>();
        }

        private bool TryResolveDestLocked(
            nint dest,
            nint currentPageHandle,
            int currentPageIndex,
            out int targetPageIndex,
            out float targetNx,
            out float targetNy)
        {
            targetPageIndex = PdfiumInterop.FPDFDest_GetDestPageIndex(_doc, dest);
            targetNx = 0f;
            targetNy = 0f;

            if (targetPageIndex < 0 || targetPageIndex >= PageCount)
            {
                return false;
            }

            bool hasX = false;
            bool hasY = false;
            float pdfX = 0f;
            float pdfY = 0f;

            if (PdfiumInterop.FPDFDest_GetLocationInPage(
                    dest, out int hx, out int hy, out _, out float lx, out float ly, out _) != 0)
            {
                hasX = hx != 0;
                hasY = hy != 0;
                pdfX = lx;
                pdfY = ly;
            }
            else
            {
                float* viewParams = stackalloc float[4];
                uint viewMode = PdfiumInterop.FPDFDest_GetView(dest, out uint numParams, viewParams);
                if (viewMode is PdfiumInterop.PDFDEST_VIEW_FITH or PdfiumInterop.PDFDEST_VIEW_FITBH && numParams >= 1)
                {
                    hasY = true;
                    pdfY = viewParams[0];
                }
                else if (viewMode == PdfiumInterop.PDFDEST_VIEW_FITR && numParams >= 4)
                {
                    hasX = true;
                    hasY = true;
                    pdfX = viewParams[0];
                    pdfY = viewParams[3];
                }
            }

            if (hasX || hasY)
            {
                bool loadedTemp = false;
                nint targetPageHandle = currentPageHandle;
                if (targetPageHandle == 0 || targetPageIndex != currentPageIndex)
                {
                    targetPageHandle = PdfiumInterop.FPDF_LoadPage(_doc, targetPageIndex);
                    loadedTemp = targetPageHandle != 0;
                }

                if (targetPageHandle != 0)
                {
                    try
                    {
                        double px = hasX ? pdfX : 0.0;
                        double py = hasY ? pdfY : 0.0;
                        if (PdfiumInterop.FPDF_PageToDevice(
                                targetPageHandle, 0, 0, DeviceNormScale, DeviceNormScale, 0,
                                px, py, out int dx, out int dy) != 0)
                        {
                            if (hasX)
                            {
                                targetNx = Math.Clamp(dx / (float)DeviceNormScale, 0f, 1f);
                            }
                            if (hasY)
                            {
                                targetNy = Math.Clamp(dy / (float)DeviceNormScale, 0f, 1f);
                            }
                        }
                    }
                    finally
                    {
                        if (loadedTemp)
                        {
                            PdfiumInterop.FPDF_ClosePage(targetPageHandle);
                        }
                    }
                }
            }

            return true;
        }

        private string? ReadActionUriLocked(nint action)
        {
            uint len = PdfiumInterop.FPDFAction_GetURIPath(_doc, action, 0, 0);
            if (len == 0 || len > 16384)
            {
                return null;
            }

            byte[] buffer = new byte[len];
            fixed (byte* pBuf = buffer)
            {
                uint written = PdfiumInterop.FPDFAction_GetURIPath(_doc, action, (nint)pBuf, len);
                if (written == 0)
                {
                    return null;
                }

                int textLen = (int)Math.Min(written, (uint)buffer.Length);
                if (textLen > 0 && buffer[textLen - 1] == 0)
                {
                    textLen--;
                }

                return Encoding.UTF8.GetString(buffer, 0, textLen).Trim();
            }
        }

        private IReadOnlyList<PdfOutlineEntry> ExtractOutlinesInternal(nint doc, int pageCount)
        {
            nint firstRoot = PdfiumInterop.FPDFBookmark_GetFirstChild(doc, 0);
            if (firstRoot == 0 || pageCount == 0)
            {
                return Array.Empty<PdfOutlineEntry>();
            }

            List<PdfOutlineEntry> outlines = new();
            HashSet<nint> visited = new();
            WalkBookmarksLocked(doc, firstRoot, depth: 0, visited, outlines);
            return outlines;
        }

        private void WalkBookmarksLocked(
            nint doc,
            nint firstSibling,
            int depth,
            HashSet<nint> visited,
            List<PdfOutlineEntry> target)
        {
            nint current = firstSibling;
            while (current != 0 && target.Count < MaxOutlineItems)
            {
                if (!visited.Add(current))
                {
                    break;
                }

                string title = ReadBookmarkTitleLocked(current);
                nint dest = PdfiumInterop.FPDFBookmark_GetDest(doc, current);
                if (dest == 0)
                {
                    nint action = PdfiumInterop.FPDFBookmark_GetAction(current);
                    if (action != 0 && PdfiumInterop.FPDFAction_GetType(action) == PdfiumInterop.PDFACTION_GOTO)
                    {
                        dest = PdfiumInterop.FPDFAction_GetDest(doc, action);
                    }
                }

                if (dest != 0 &&
                    !string.IsNullOrWhiteSpace(title) &&
                    TryResolveDestLocked(dest, 0, -1, out int pageIdx, out _, out float ny))
                {
                    target.Add(new PdfOutlineEntry
                    {
                        Title = title,
                        Depth = depth,
                        TargetPageIndex = pageIdx,
                        TargetNormalizedY = ny
                    });
                }

                if (depth < MaxOutlineDepth)
                {
                    nint child = PdfiumInterop.FPDFBookmark_GetFirstChild(doc, current);
                    if (child != 0)
                    {
                        WalkBookmarksLocked(doc, child, depth + 1, visited, target);
                    }
                }

                current = PdfiumInterop.FPDFBookmark_GetNextSibling(doc, current);
            }
        }

        private static string ReadBookmarkTitleLocked(nint bookmark)
        {
            uint len = PdfiumInterop.FPDFBookmark_GetTitle(bookmark, 0, 0);
            if (len == 0 || len > 8192)
            {
                return string.Empty;
            }

            byte[] buffer = new byte[len];
            fixed (byte* pBuf = buffer)
            {
                uint written = PdfiumInterop.FPDFBookmark_GetTitle(bookmark, (nint)pBuf, len);
                if (written < 2)
                {
                    return string.Empty;
                }

                int textBytes = (int)Math.Min(written, (uint)buffer.Length);
                if (textBytes >= 2 && buffer[textBytes - 1] == 0 && buffer[textBytes - 2] == 0)
                {
                    textBytes -= 2;
                }

                return Encoding.Unicode.GetString(buffer, 0, textBytes).Trim();
            }
        }

        private static bool IsAllowedExternalUri(string uri) =>
            uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            uri.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase);

        public void Dispose()
        {
            lock (SyncRoot)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _linksCache.Clear();
                CloseAllTextPagesLocked();

                if (_doc != 0)
                {
                    PdfiumInterop.FPDF_CloseDocument(_doc);
                    _doc = 0;
                }

                if (_fileAccess != null)
                {
                    NativeMemory.Free(_fileAccess);
                    _fileAccess = null;
                }

                if (_selfHandle.IsAllocated)
                {
                    _selfHandle.Free();
                }
            }

            _stream.Dispose();
        }
    }
}
