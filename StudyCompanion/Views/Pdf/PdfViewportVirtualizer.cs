using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using StudyCompanion.Helpers;
using StudyCompanion.Helpers.Pdf;
using StudyCompanion.Models;

namespace StudyCompanion.Views.Pdf
{
    internal sealed class PdfViewportVirtualizer
    {
        private readonly Canvas _pagesCanvas;
        private readonly PdfDocumentLayout _layout;
        private readonly PdfRenderPipeline _renderPipeline;
        private readonly Func<bool> _shouldSuppressLinkTap;
        private readonly Action<PdfPageLink> _onLinkActivated;
        private readonly Func<uint, IReadOnlyList<PdfNormalizedRect>?> _getSelectionRects;

        private readonly Dictionary<uint, PdfPageCard> _realizedPages = new();
        private readonly Stack<PdfPageCard> _pagePool = new();

        private uint _pendingHighlightPage = uint.MaxValue;
        private float _pendingHighlightNy;

        public IReadOnlyCollection<uint> RealizedPageIndices => _realizedPages.Keys;

        public PdfViewportVirtualizer(
            Canvas pagesCanvas,
            PdfDocumentLayout layout,
            PdfRenderPipeline renderPipeline,
            Func<bool> shouldSuppressLinkTap,
            Action<PdfPageLink> onLinkActivated,
            Func<uint, IReadOnlyList<PdfNormalizedRect>?> getSelectionRects)
        {
            _pagesCanvas = pagesCanvas;
            _layout = layout;
            _renderPipeline = renderPipeline;
            _shouldSuppressLinkTap = shouldSuppressLinkTap;
            _onLinkActivated = onLinkActivated;
            _getSelectionRects = getSelectionRects;
        }

        public bool TryGetCard(uint pageIndex, out PdfPageCard? card) =>
            _realizedPages.TryGetValue(pageIndex, out card);

        public void RecycleAll()
        {
            foreach (PdfPageCard card in _realizedPages.Values)
            {
                card.ClearForRecycle();
                _pagesCanvas.Children.Remove(card.RootCard);
                _pagePool.Push(card);
            }
            _realizedPages.Clear();
        }

        public void Reset()
        {
            RecycleAll();
            _pendingHighlightPage = uint.MaxValue;
            _pendingHighlightNy = 0f;
        }

        public void QueueDeferredHighlight(uint pageIndex, float normalizedY)
        {
            _pendingHighlightPage = pageIndex;
            _pendingHighlightNy = normalizedY;
        }

        public void RequestJumpHighlight(uint pageIndex, float normalizedY, PdfViewMode viewMode)
        {
            if (_realizedPages.TryGetValue(pageIndex, out PdfPageCard? card))
            {
                card.TriggerHighlightAnimation(_layout.GetEffectiveSlot(pageIndex, viewMode), normalizedY);
                _pendingHighlightPage = uint.MaxValue;
            }
            else
            {
                _pendingHighlightPage = pageIndex;
                _pendingHighlightNy = normalizedY;
            }
        }

        public uint? UpdateVirtualization(
            PdfiumDocument? doc,
            PdfViewMode viewMode,
            uint currentPageIndex,
            float pdfZoom,
            double verticalOffset,
            double viewportHeight)
        {
            if (doc is null || _layout.PageCount == 0)
            {
                return null;
            }

            int realizeStart;
            int realizeEnd;
            uint? detectedActivePage = null;

            if (viewMode == PdfViewMode.SinglePage)
            {
                int current = (int)Math.Min(currentPageIndex, (uint)_layout.PageCount - 1);
                realizeStart = current;
                realizeEnd = current;
            }
            else
            {
                double zoom = Math.Max(0.1, pdfZoom);
                double effectiveViewportHeight = viewportHeight > 0 ? viewportHeight : 700.0;
                double visibleTop = verticalOffset / zoom;
                double visibleBottom = (verticalOffset + effectiveViewportHeight) / zoom;

                int firstVisible = _layout.FindFirstPageAtOrAfter(visibleTop);
                int lastVisible = _layout.FindLastPageAtOrBefore(visibleBottom);
                if (lastVisible < firstVisible) lastVisible = firstVisible;

                double focusY = visibleTop + Math.Min(160.0, (visibleBottom - visibleTop) * 0.35);
                int activeIdx = _layout.FindPageContainingY(focusY);
                detectedActivePage = (uint)Math.Clamp(activeIdx, 0, _layout.PageCount - 1);

                realizeStart = Math.Max(0, firstVisible - 1);
                realizeEnd = Math.Min(_layout.PageCount - 1, lastVisible + 1);
            }

            List<uint>? toRecycle = null;
            foreach (uint key in _realizedPages.Keys)
            {
                if (key < (uint)realizeStart || key > (uint)realizeEnd)
                {
                    toRecycle ??= new List<uint>();
                    toRecycle.Add(key);
                }
            }

            if (toRecycle is not null)
            {
                foreach (uint idx in toRecycle)
                {
                    PdfPageCard card = _realizedPages[idx];
                    _realizedPages.Remove(idx);
                    card.ClearForRecycle();
                    _pagesCanvas.Children.Remove(card.RootCard);
                    _pagePool.Push(card);
                }
            }

            for (int i = realizeStart; i <= realizeEnd; i++)
            {
                uint pageIdx = (uint)i;
                PageSlot slot = _layout.GetEffectiveSlot(pageIdx, viewMode);
                if (!_realizedPages.TryGetValue(pageIdx, out PdfPageCard? card))
                {
                    card = _pagePool.Count > 0 ? _pagePool.Pop() : new PdfPageCard();
                    card.BindSlotGeometry(slot);
                    TryApplyCachedImages(card, pageIdx);
                    card.ApplySelectionOverlay(slot, _getSelectionRects(pageIdx));
                    EnsureLinksBound(doc, card, slot);
                    _realizedPages[pageIdx] = card;
                    _pagesCanvas.Children.Add(card.RootCard);
                }
                else
                {
                    TryApplyCachedImages(card, pageIdx);
                    if (!card.LinksBound)
                    {
                        EnsureLinksBound(doc, card, slot);
                    }
                }

                if (pageIdx == _pendingHighlightPage)
                {
                    card.TriggerHighlightAnimation(slot, _pendingHighlightNy);
                    _pendingHighlightPage = uint.MaxValue;
                }
            }

            return detectedActivePage;
        }

        public void OnMainPageReady(
            PdfiumDocument doc,
            PdfViewMode viewMode,
            uint pageIndex,
            uint bucket,
            WriteableBitmap bmp,
            IReadOnlyList<PdfPageLink>? links)
        {
            if (!_realizedPages.TryGetValue(pageIndex, out PdfPageCard? card))
            {
                return;
            }

            if (links is null)
            {
                if (card.BoundHighResBucket != bucket)
                {
                    card.SetHighResImage(bmp, bucket);
                }
                if (!card.LinksBound)
                {
                    card.PopulateLinkOverlay(
                        _layout.GetEffectiveSlot(pageIndex, viewMode),
                        doc.GetPageLinks((int)pageIndex),
                        _shouldSuppressLinkTap,
                        _onLinkActivated);
                }
            }
            else
            {
                card.SetHighResImage(bmp, bucket);
                card.PopulateLinkOverlay(
                    _layout.GetEffectiveSlot(pageIndex, viewMode),
                    links,
                    _shouldSuppressLinkTap,
                    _onLinkActivated);
            }
        }

        public void OnThumbnailRendered(uint pageIndex, WriteableBitmap bmp)
        {
            if (_realizedPages.TryGetValue(pageIndex, out PdfPageCard? card) &&
                card.HighResImg.Source is null)
            {
                card.PreviewImg.Source = bmp;
            }
        }

        public void RefreshSelectionOverlays(PdfViewMode viewMode)
        {
            foreach (PdfPageCard card in _realizedPages.Values)
            {
                if (card.BoundPageIndex < (uint)_layout.PageCount)
                {
                    PageSlot slot = _layout.GetEffectiveSlot(card.BoundPageIndex, viewMode);
                    card.ApplySelectionOverlay(slot, _getSelectionRects(card.BoundPageIndex));
                }
            }
        }

        public void ClearSelectionOverlays()
        {
            foreach (PdfPageCard card in _realizedPages.Values)
            {
                card.SelectionOverlay.Children.Clear();
            }
        }

        private void TryApplyCachedImages(PdfPageCard card, uint pageIndex)
        {
            if (_renderPipeline.TryGetBestMainBitmap(pageIndex, out WriteableBitmap? bmp, out uint resolvedBucket) &&
                bmp is not null)
            {
                card.SetHighResImage(bmp, resolvedBucket);
                return;
            }

            _renderPipeline.TryGetThumbnail(pageIndex, touchLru: true, out WriteableBitmap? thumb);
            card.SetPreviewFallback(thumb);
        }

        private void EnsureLinksBound(PdfiumDocument doc, PdfPageCard card, PageSlot slot)
        {
            if (card.LinksBound)
            {
                return;
            }

            if (card.HighResImg.Source is not null)
            {
                IReadOnlyList<PdfPageLink> links = doc.GetPageLinks((int)slot.PageIndex);
                card.PopulateLinkOverlay(slot, links, _shouldSuppressLinkTap, _onLinkActivated);
            }
        }
    }
}

