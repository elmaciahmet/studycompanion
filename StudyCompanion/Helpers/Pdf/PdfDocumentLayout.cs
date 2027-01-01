using System;
using System.Collections.Generic;
using StudyCompanion.Models;
using Windows.Foundation;

namespace StudyCompanion.Helpers.Pdf
{
    public sealed class PdfDocumentLayout
    {
        public const double PageGap = 16.0;
        public const double CanvasPadding = 24.0;

        private readonly List<PageSlot> _pageSlots = new();

        public IReadOnlyList<PageSlot> Slots => _pageSlots;
        public int PageCount => _pageSlots.Count;
        public double ContinuousCanvasWidth { get; private set; }
        public double ContinuousCanvasHeight { get; private set; }

        public List<PdfThumbnailItem> Build(IReadOnlyList<(double WidthDip, double HeightDip)> pageSizes)
        {
            _pageSlots.Clear();

            int count = pageSizes.Count;
            List<PdfThumbnailItem> thumbnails = new(count);
            double maxWidth = 0;
            double y = CanvasPadding;

            List<(double LogicalW, double LogicalH, double RawW, double RawH)> dims = new(count);
            for (int i = 0; i < count; i++)
            {
                var (rawW, rawH) = pageSizes[i];
                rawW = Math.Max(1.0, rawW);
                rawH = Math.Max(1.0, rawH);
                double logicalW = Math.Clamp(rawW * 1.08, 520.0, 920.0);
                double logicalH = Math.Round(logicalW * (rawH / rawW));
                dims.Add((logicalW, logicalH, rawW, rawH));
                if (logicalW > maxWidth) maxWidth = logicalW;
            }

            ContinuousCanvasWidth = maxWidth + CanvasPadding * 2.0;

            for (int i = 0; i < count; i++)
            {
                var (lw, lh, rw, rh) = dims[i];
                double leftX = (ContinuousCanvasWidth - lw) / 2.0;
                _pageSlots.Add(new PageSlot((uint)i, y, leftX, lw, lh, rw, rh));
                y += lh + PageGap;

                double scale = Math.Min(124.0 / lw, 172.0 / lh);
                double tw = Math.Max(48.0, Math.Round(lw * scale));
                double th = Math.Max(48.0, Math.Round(lh * scale));
                thumbnails.Add(new PdfThumbnailItem((uint)i, tw, th)
                {
                    IsCurrentPage = i == 0
                });
            }

            ContinuousCanvasHeight = count > 0 ? y - PageGap + CanvasPadding : 0;
            return thumbnails;
        }

        public void Clear()
        {
            _pageSlots.Clear();
            ContinuousCanvasWidth = 0;
            ContinuousCanvasHeight = 0;
        }

        public PageSlot GetEffectiveSlot(uint pageIndex, PdfViewMode viewMode)
        {
            PageSlot baseSlot = _pageSlots[(int)pageIndex];
            if (viewMode == PdfViewMode.SinglePage)
            {
                return baseSlot with
                {
                    LeftX = CanvasPadding,
                    TopY = CanvasPadding
                };
            }

            return baseSlot;
        }

        public (double Width, double Height) GetCanvasSize(PdfViewMode viewMode, uint activePageIndex)
        {
            if (_pageSlots.Count == 0)
            {
                return (0, 0);
            }

            if (viewMode == PdfViewMode.SinglePage)
            {
                PageSlot s = _pageSlots[(int)Math.Min(activePageIndex, (uint)_pageSlots.Count - 1)];
                return (s.LogicalWidth + CanvasPadding * 2.0, s.LogicalHeight + CanvasPadding * 2.0);
            }

            return (ContinuousCanvasWidth, ContinuousCanvasHeight);
        }

        public int FindFirstPageAtOrAfter(double y)
        {
            if (_pageSlots.Count == 0) return 0;

            int lo = 0;
            int hi = _pageSlots.Count - 1;
            int ans = hi;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                PageSlot s = _pageSlots[mid];
                if (s.TopY + s.LogicalHeight >= y)
                {
                    ans = mid;
                    hi = mid - 1;
                }
                else
                {
                    lo = mid + 1;
                }
            }
            return Math.Max(0, ans);
        }

        public int FindLastPageAtOrBefore(double y)
        {
            if (_pageSlots.Count == 0) return 0;

            int lo = 0;
            int hi = _pageSlots.Count - 1;
            int ans = 0;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (_pageSlots[mid].TopY <= y)
                {
                    ans = mid;
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }
            return Math.Max(0, ans);
        }

        public int FindPageContainingY(double y)
        {
            if (_pageSlots.Count == 0) return 0;

            int lo = 0;
            int hi = _pageSlots.Count - 1;
            int ans = 0;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (_pageSlots[mid].TopY <= y)
                {
                    ans = mid;
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }
            return Math.Clamp(ans, 0, Math.Max(0, _pageSlots.Count - 1));
        }

        public bool TryResolvePageAndNormalizedPoint(
            Point canvasPt,
            PdfViewMode viewMode,
            uint currentPageIndex,
            out uint pageIndex,
            out float nx,
            out float ny,
            out bool insidePage)
        {
            pageIndex = 0;
            nx = 0f;
            ny = 0f;
            insidePage = false;

            if (_pageSlots.Count == 0)
            {
                return false;
            }

            if (viewMode == PdfViewMode.SinglePage)
            {
                pageIndex = Math.Min(currentPageIndex, (uint)_pageSlots.Count - 1);
                PageSlot slot = GetEffectiveSlot(pageIndex, viewMode);
                insidePage = canvasPt.X >= slot.LeftX && canvasPt.X <= slot.LeftX + slot.LogicalWidth &&
                             canvasPt.Y >= slot.TopY && canvasPt.Y <= slot.TopY + slot.LogicalHeight;
                nx = (float)Math.Clamp((canvasPt.X - slot.LeftX) / Math.Max(1.0, slot.LogicalWidth), 0.0, 1.0);
                ny = (float)Math.Clamp((canvasPt.Y - slot.TopY) / Math.Max(1.0, slot.LogicalHeight), 0.0, 1.0);
                return true;
            }

            int idx = FindPageContainingY(canvasPt.Y);
            if (idx < 0 || idx >= _pageSlots.Count)
            {
                return false;
            }

            PageSlot s = _pageSlots[idx];
            if (canvasPt.Y > s.TopY + s.LogicalHeight && idx + 1 < _pageSlots.Count)
            {
                PageSlot next = _pageSlots[idx + 1];
                double distCur = canvasPt.Y - (s.TopY + s.LogicalHeight);
                double distNext = next.TopY - canvasPt.Y;
                if (distNext < distCur)
                {
                    s = next;
                }
            }

            pageIndex = s.PageIndex;
            insidePage = canvasPt.X >= s.LeftX && canvasPt.X <= s.LeftX + s.LogicalWidth &&
                         canvasPt.Y >= s.TopY && canvasPt.Y <= s.TopY + s.LogicalHeight;
            nx = (float)Math.Clamp((canvasPt.X - s.LeftX) / Math.Max(1.0, s.LogicalWidth), 0.0, 1.0);
            ny = (float)Math.Clamp((canvasPt.Y - s.TopY) / Math.Max(1.0, s.LogicalHeight), 0.0, 1.0);
            return true;
        }
    }
}

