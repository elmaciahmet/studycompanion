using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media.Imaging;
using StudyCompanion.Models;

namespace StudyCompanion.Helpers.Pdf
{
    public sealed class PdfRenderPipeline
    {
        private const long MaxMainCacheBytes = 48L * 1024L * 1024L;
        private const int MaxThumbnailCacheCount = 48;
        private const int ThumbnailRasterWidth = 200;
        public const double HighResZoomThreshold = 1.6;

        private readonly record struct MainCacheKey(uint PageIndex, uint RasterBucket);

        private sealed class MainCacheEntry
        {
            public WriteableBitmap Image { get; }
            public long EstimatedBytes { get; }

            public MainCacheEntry(WriteableBitmap image, long estimatedBytes)
            {
                Image = image;
                EstimatedBytes = estimatedBytes;
            }
        }

        private readonly Dictionary<MainCacheKey, MainCacheEntry> _mainCache = new();
        private readonly LinkedList<MainCacheKey> _mainLru = new();
        private long _mainCacheBytes;

        private readonly Dictionary<uint, WriteableBitmap> _thumbCache = new();
        private readonly LinkedList<uint> _thumbLru = new();

        private PdfiumDocument? _pdfDoc;
        private PdfDocumentLayout? _layout;
        private CancellationTokenSource? _docCts;
        private CancellationTokenSource? _mainRenderCts;
        private CancellationTokenSource? _thumbRenderCts;
        private int _pendingMainRenderCount;

        public uint ActiveRasterBucket { get; private set; } = 1;

        public event Action<uint, uint, WriteableBitmap, IReadOnlyList<PdfPageLink>?>? MainPageReady;
        public event Action? MainRenderQueueDrained;
        public event Action<uint, WriteableBitmap>? ThumbnailRendered;
        public event Action<uint>? ThumbnailEvicted;

        public void AttachDocument(PdfiumDocument doc, PdfDocumentLayout layout)
        {
            CancelWork();
            _pdfDoc = doc;
            _layout = layout;
            ActiveRasterBucket = 1;
            _docCts = new CancellationTokenSource();
        }

        public void CancelWork()
        {
            _mainRenderCts?.Cancel();
            _mainRenderCts?.Dispose();
            _mainRenderCts = null;

            _thumbRenderCts?.Cancel();
            _thumbRenderCts?.Dispose();
            _thumbRenderCts = null;

            _docCts?.Cancel();
            _docCts?.Dispose();
            _docCts = null;
        }

        public void Clear()
        {
            CancelWork();

            _mainCache.Clear();
            _mainLru.Clear();
            _mainCacheBytes = 0;

            _thumbCache.Clear();
            _thumbLru.Clear();

            _pdfDoc = null;
            _layout = null;
            ActiveRasterBucket = 1;
        }

        public static uint GetDesiredBucket(float pdfZoom) =>
            pdfZoom >= HighResZoomThreshold ? 2u : 1u;

        public bool TryUpdateActiveBucket(float pdfZoom)
        {
            uint desired = GetDesiredBucket(pdfZoom);
            if (desired == ActiveRasterBucket)
            {
                return false;
            }

            ActiveRasterBucket = desired;
            return true;
        }

        public bool TryGetBestMainBitmap(uint pageIndex, out WriteableBitmap? bitmap, out uint resolvedBucket)
        {
            MainCacheKey preferredKey = new(pageIndex, ActiveRasterBucket);
            if (_mainCache.TryGetValue(preferredKey, out MainCacheEntry? preferred))
            {
                TouchMainLru(preferredKey);
                bitmap = preferred.Image;
                resolvedBucket = ActiveRasterBucket;
                return true;
            }

            uint altBucket = ActiveRasterBucket == 1u ? 2u : 1u;
            MainCacheKey altKey = new(pageIndex, altBucket);
            if (_mainCache.TryGetValue(altKey, out MainCacheEntry? alt))
            {
                TouchMainLru(altKey);
                bitmap = alt.Image;
                resolvedBucket = altBucket;
                return true;
            }

            bitmap = null;
            resolvedBucket = 0;
            return false;
        }

        public bool TryGetThumbnail(uint pageIndex, bool touchLru, out WriteableBitmap? bitmap)
        {
            if (_thumbCache.TryGetValue(pageIndex, out WriteableBitmap? cached))
            {
                if (touchLru)
                {
                    TouchThumbLru(pageIndex);
                }
                bitmap = cached;
                return true;
            }

            bitmap = null;
            return false;
        }

        public bool HasThumbnail(uint pageIndex) => _thumbCache.ContainsKey(pageIndex);

        public void ScheduleMainRender(
            IEnumerable<uint> realizedPageIndices,
            uint currentPageIndex,
            PdfViewMode viewMode)
        {
            if (_pdfDoc is null || _layout is null || _docCts is null || _docCts.IsCancellationRequested)
            {
                return;
            }

            _mainRenderCts?.Cancel();
            _mainRenderCts?.Dispose();
            _mainRenderCts = CancellationTokenSource.CreateLinkedTokenSource(_docCts.Token);

            CancellationToken ct = _mainRenderCts.Token;
            PdfiumDocument activeDoc = _pdfDoc;
            PdfDocumentLayout activeLayout = _layout;
            uint bucket = ActiveRasterBucket;

            List<uint> renderOrder = new(realizedPageIndices);
            renderOrder.Sort((a, b) =>
            {
                int da = Math.Abs((int)a - (int)currentPageIndex);
                int db = Math.Abs((int)b - (int)currentPageIndex);
                return da.CompareTo(db);
            });

            if (viewMode == PdfViewMode.SinglePage && currentPageIndex + 1 < (uint)activeLayout.PageCount)
            {
                uint nextPage = currentPageIndex + 1;
                if (!renderOrder.Contains(nextPage))
                {
                    renderOrder.Add(nextPage);
                }
            }

            _ = RunMainRenderQueueAsync(activeDoc, activeLayout, renderOrder, bucket, ct);
        }

        private async Task RunMainRenderQueueAsync(
            PdfiumDocument doc,
            PdfDocumentLayout layout,
            List<uint> pagesToRender,
            uint bucket,
            CancellationToken ct)
        {
            Interlocked.Increment(ref _pendingMainRenderCount);
            try
            {
                foreach (uint pageIndex in pagesToRender)
                {
                    ct.ThrowIfCancellationRequested();
                    if (_pdfDoc != doc) return;

                    MainCacheKey key = new(pageIndex, bucket);
                    if (_mainCache.TryGetValue(key, out MainCacheEntry? existing))
                    {
                        TouchMainLru(key);
                        MainPageReady?.Invoke(pageIndex, bucket, existing.Image, null);
                        continue;
                    }

                    if (pageIndex >= (uint)layout.PageCount) continue;
                    PageSlot slot = layout.Slots[(int)pageIndex];

                    int pixelW = bucket == 2u
                        ? (int)Math.Clamp(slot.RawWidthDip * 2.4, 1800, 2800)
                        : (int)Math.Clamp(slot.RawWidthDip * 1.5, 1000, 1750);
                    int pixelH = Math.Max(1, (int)Math.Round(pixelW * (slot.RawHeightDip / Math.Max(1.0, slot.RawWidthDip))));
                    int byteCount = pixelW * pixelH * 4;

                    byte[] rented = ArrayPool<byte>.Shared.Rent(byteCount);
                    try
                    {
                        IReadOnlyList<PdfPageLink> links = Array.Empty<PdfPageLink>();
                        bool rendered = await Task.Run(() =>
                        {
                            if (ct.IsCancellationRequested) return false;
                            return doc.TryRenderPageAndExtractLinks((int)pageIndex, pixelW, pixelH, rented, out links);
                        }, ct);

                        if (!rendered || ct.IsCancellationRequested || _pdfDoc != doc)
                        {
                            continue;
                        }

                        WriteableBitmap bmp = CreateWriteableBitmapFromBgra(pixelW, pixelH, rented, byteCount);
                        StoreMainCache(key, new MainCacheEntry(bmp, byteCount));
                        MainPageReady?.Invoke(pageIndex, bucket, bmp, links);
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(rented);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Superseded by newer scroll/zoom render pass
            }
            finally
            {
                if (Interlocked.Decrement(ref _pendingMainRenderCount) == 0 &&
                    !ct.IsCancellationRequested &&
                    _pdfDoc == doc)
                {
                    MainRenderQueueDrained?.Invoke();
                }
            }
        }

        public void ScheduleThumbnailRenders(int firstIndex, int lastIndex)
        {
            if (_pdfDoc is null || _layout is null || _docCts is null || _docCts.IsCancellationRequested)
            {
                return;
            }

            _thumbRenderCts?.Cancel();
            _thumbRenderCts?.Dispose();
            _thumbRenderCts = CancellationTokenSource.CreateLinkedTokenSource(_docCts.Token);

            CancellationToken ct = _thumbRenderCts.Token;
            PdfiumDocument activeDoc = _pdfDoc;
            PdfDocumentLayout activeLayout = _layout;

            int first = Math.Max(0, firstIndex);
            int last = Math.Min(activeLayout.PageCount - 1, lastIndex);
            if (last < first)
            {
                return;
            }

            List<uint> indices = new();
            for (int i = first; i <= last; i++)
            {
                if (!_thumbCache.ContainsKey((uint)i))
                {
                    indices.Add((uint)i);
                }
            }

            if (indices.Count == 0) return;
            _ = RunThumbnailRenderQueueAsync(activeDoc, activeLayout, indices, ct);
        }

        private async Task RunThumbnailRenderQueueAsync(
            PdfiumDocument doc,
            PdfDocumentLayout layout,
            List<uint> indices,
            CancellationToken ct)
        {
            try
            {
                foreach (uint pageIndex in indices)
                {
                    ct.ThrowIfCancellationRequested();
                    if (_pdfDoc != doc || Volatile.Read(ref _pendingMainRenderCount) > 0)
                    {
                        return;
                    }

                    if (_thumbCache.ContainsKey(pageIndex) || pageIndex >= (uint)layout.PageCount)
                    {
                        continue;
                    }

                    PageSlot slot = layout.Slots[(int)pageIndex];
                    int pixelW = ThumbnailRasterWidth;
                    int pixelH = Math.Max(1, (int)Math.Round(pixelW * (slot.RawHeightDip / Math.Max(1.0, slot.RawWidthDip))));
                    int byteCount = pixelW * pixelH * 4;

                    byte[] rented = ArrayPool<byte>.Shared.Rent(byteCount);
                    try
                    {
                        bool rendered = await Task.Run(() =>
                        {
                            if (ct.IsCancellationRequested) return false;
                            return doc.TryRenderPageAndExtractLinks((int)pageIndex, pixelW, pixelH, rented, out _);
                        }, ct);

                        if (!rendered || ct.IsCancellationRequested || _pdfDoc != doc)
                        {
                            continue;
                        }

                        WriteableBitmap bmp = CreateWriteableBitmapFromBgra(pixelW, pixelH, rented, byteCount);
                        StoreThumbCache(pageIndex, bmp);
                        ThumbnailRendered?.Invoke(pageIndex, bmp);
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(rented);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Superseded by newer thumbnail scroll
            }
        }

        private static WriteableBitmap CreateWriteableBitmapFromBgra(int width, int height, byte[] bgra, int byteCount)
        {
            WriteableBitmap wb = new(width, height);
            using (Stream pixelStream = wb.PixelBuffer.AsStream())
            {
                pixelStream.Write(bgra, 0, byteCount);
            }
            wb.Invalidate();
            return wb;
        }

        private void TouchMainLru(MainCacheKey key)
        {
            _mainLru.Remove(key);
            _mainLru.AddLast(key);
        }

        private void StoreMainCache(MainCacheKey key, MainCacheEntry entry)
        {
            if (_mainCache.TryGetValue(key, out MainCacheEntry? old))
            {
                _mainCacheBytes -= old.EstimatedBytes;
                _mainCache[key] = entry;
                _mainCacheBytes += entry.EstimatedBytes;
                TouchMainLru(key);
                return;
            }

            while (_mainCacheBytes + entry.EstimatedBytes > MaxMainCacheBytes && _mainLru.First is { } oldest)
            {
                MainCacheKey evictKey = oldest.Value;
                _mainLru.RemoveFirst();
                if (_mainCache.TryGetValue(evictKey, out MainCacheEntry? evicted))
                {
                    _mainCacheBytes -= evicted.EstimatedBytes;
                    _mainCache.Remove(evictKey);
                }
            }

            _mainCache[key] = entry;
            _mainCacheBytes += entry.EstimatedBytes;
            _mainLru.AddLast(key);
        }

        private void TouchThumbLru(uint pageIndex)
        {
            _thumbLru.Remove(pageIndex);
            _thumbLru.AddLast(pageIndex);
        }

        private void StoreThumbCache(uint pageIndex, WriteableBitmap image)
        {
            if (_thumbCache.ContainsKey(pageIndex))
            {
                _thumbCache[pageIndex] = image;
                TouchThumbLru(pageIndex);
                return;
            }

            while (_thumbCache.Count >= MaxThumbnailCacheCount && _thumbLru.First is { } oldest)
            {
                uint evictIdx = oldest.Value;
                _thumbLru.RemoveFirst();
                _thumbCache.Remove(evictIdx);
                ThumbnailEvicted?.Invoke(evictIdx);
            }

            _thumbCache[pageIndex] = image;
            _thumbLru.AddLast(pageIndex);
        }
    }
}

