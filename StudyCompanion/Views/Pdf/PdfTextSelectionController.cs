using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using StudyCompanion.Helpers;
using StudyCompanion.Helpers.Pdf;
using StudyCompanion.Models;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;

namespace StudyCompanion.Views.Pdf
{
    internal sealed class PdfTextSelectionController
    {
        private readonly ScrollViewer _scrlPdf;
        private readonly Canvas _pdfPagesCanvas;
        private readonly PdfDocumentLayout _layout;
        private readonly PdfViewportVirtualizer _virtualizer;
        private readonly Func<PdfViewMode> _getViewMode;
        private readonly Func<uint> _getCurrentPageIndex;
        private readonly Func<bool> _isAutoScrolling;
        private readonly Action _stopAutoScroll;

        private PdfiumDocument? _pdfDoc;
        private bool _selPointerDown;
        private bool _selDragging;
        private bool _selSuppressNextLinkTap;
        private uint _selAnchorPage;
        private int _selAnchorChar;
        private Point _selPressCanvasPt;
        private long _lastLeftClickTick;
        private Point _lastLeftClickCanvasPt;
        private readonly Dictionary<uint, (int StartChar, int Count, List<PdfNormalizedRect> Rects)> _pageSelections = new();

        public bool HasSelection => _pageSelections.Count > 0;
        public bool ShouldSuppressLinkTap => _selDragging || _selSuppressNextLinkTap;

        public PdfTextSelectionController(
            ScrollViewer scrlPdf,
            Canvas pdfPagesCanvas,
            PdfDocumentLayout layout,
            PdfViewportVirtualizer virtualizer,
            Func<PdfViewMode> getViewMode,
            Func<uint> getCurrentPageIndex,
            Func<bool> isAutoScrolling,
            Action stopAutoScroll)
        {
            _scrlPdf = scrlPdf;
            _pdfPagesCanvas = pdfPagesCanvas;
            _layout = layout;
            _virtualizer = virtualizer;
            _getViewMode = getViewMode;
            _getCurrentPageIndex = getCurrentPageIndex;
            _isAutoScrolling = isAutoScrolling;
            _stopAutoScroll = stopAutoScroll;

            _pdfPagesCanvas.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(PdfPagesCanvas_PointerPressed), handledEventsToo: true);
            _pdfPagesCanvas.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(PdfPagesCanvas_PointerMoved), handledEventsToo: true);
            _pdfPagesCanvas.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(PdfPagesCanvas_PointerReleased), handledEventsToo: true);
            _pdfPagesCanvas.PointerCanceled += PdfPagesCanvas_PointerCanceled;
        }

        public void AttachDocument(PdfiumDocument? doc)
        {
            _pdfDoc = doc;
        }

        public void Reset()
        {
            ClearSelection();
            _selPointerDown = false;
            _selDragging = false;
            _selSuppressNextLinkTap = false;
            _pdfDoc = null;
        }

        public IReadOnlyList<PdfNormalizedRect>? GetPageSelectionRects(uint pageIndex)
        {
            return _pageSelections.TryGetValue(pageIndex, out var sel) ? sel.Rects : null;
        }

        public void ClearSelection()
        {
            if (_pageSelections.Count == 0)
            {
                return;
            }

            _pageSelections.Clear();
            _virtualizer.ClearSelectionOverlays();
        }

        public async Task CopySelectedTextToClipboardAsync(bool deferForFlyoutClose)
        {
            if (_pdfDoc is null || _pageSelections.Count == 0)
            {
                return;
            }

            List<uint> pages = new(_pageSelections.Keys);
            pages.Sort();

            List<string> chunks = new(pages.Count);
            foreach (uint p in pages)
            {
                var (startChar, count, _) = _pageSelections[p];
                string text = _pdfDoc.GetPageTextRange((int)p, startChar, count);
                if (!string.IsNullOrEmpty(text))
                {
                    chunks.Add(text);
                }
            }

            if (chunks.Count == 0)
            {
                return;
            }

            string combined = string.Join(Environment.NewLine + Environment.NewLine, chunks);

            // When triggered from a MenuFlyoutItem, wait briefly so the popup HWND releases focus/clipboard locks.
            if (deferForFlyoutClose)
            {
                await Task.Delay(30);
            }

            DataPackage pkg = new();
            pkg.SetText(combined);

            // Avoid Clipboard.Flush(): it races with Windows Clipboard History (ClipSVC) opening the clipboard on WM_CLIPBOARDUPDATE.
            const int maxAttempts = 6;
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                try
                {
                    Clipboard.SetContent(pkg);
                    return;
                }
                catch (COMException) when (attempt < maxAttempts - 1)
                {
                    await Task.Delay(25);
                }
                catch (COMException)
                {
                    return;
                }
            }
        }

        public void HandleContextRequested(ContextRequestedEventArgs args, uint currentPageIndex)
        {
            if (_pdfDoc is null) return;

            if (_isAutoScrolling())
            {
                _stopAutoScroll();
                args.Handled = true;
                return;
            }

            MenuFlyout menu = new();

            MenuFlyoutItem copyItem = new()
            {
                Text = "Kopieren",
                Icon = UiFactory.CreateFontIcon("\uE8C8", 14),
                IsEnabled = HasSelection
            };
            copyItem.Click += (_, _) => _ = CopySelectedTextToClipboardAsync(deferForFlyoutClose: true);
            menu.Items.Add(copyItem);

            MenuFlyoutItem selectAllItem = new()
            {
                Text = "Alles auf dieser Seite markieren",
                Icon = UiFactory.CreateFontIcon("\uE8B3", 14)
            };
            selectAllItem.Click += (_, _) =>
            {
                if (_pdfDoc is null) return;
                int total = _pdfDoc.GetPageCharCount((int)currentPageIndex);
                if (total > 0)
                {
                    SetSinglePageSelection(currentPageIndex, 0, total);
                }
            };
            menu.Items.Add(selectAllItem);

            if (HasSelection)
            {
                MenuFlyoutItem clearItem = new()
                {
                    Text = "Auswahl aufheben",
                    Icon = UiFactory.CreateFontIcon("\uE711", 14)
                };
                clearItem.Click += (_, _) => ClearSelection();
                menu.Items.Add(clearItem);
            }

            if (args.TryGetPosition(_scrlPdf, out Point pt))
            {
                menu.ShowAt(_scrlPdf, new FlyoutShowOptions { Position = pt });
            }
            else
            {
                menu.ShowAt(_scrlPdf);
            }

            args.Handled = true;
        }

        private void PdfPagesCanvas_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            if (_pdfDoc is null || _isAutoScrolling())
            {
                return;
            }

            PointerPoint pt = e.GetCurrentPoint(_pdfPagesCanvas);
            if (!pt.Properties.IsLeftButtonPressed)
            {
                return;
            }

            _selSuppressNextLinkTap = false;
            _scrlPdf.Focus(FocusState.Pointer);

            Point canvasPt = pt.Position;
            long now = Environment.TickCount64;
            bool isDoubleClick = now - _lastLeftClickTick < 420 &&
                                 Math.Abs(canvasPt.X - _lastLeftClickCanvasPt.X) < 6.0 &&
                                 Math.Abs(canvasPt.Y - _lastLeftClickCanvasPt.Y) < 6.0;
            _lastLeftClickTick = now;
            _lastLeftClickCanvasPt = canvasPt;

            if (!_layout.TryResolvePageAndNormalizedPoint(
                    canvasPt,
                    _getViewMode(),
                    _getCurrentPageIndex(),
                    out uint pageIdx,
                    out float nx,
                    out float ny,
                    out bool insidePage) ||
                !insidePage)
            {
                _selPointerDown = false;
                _selDragging = false;
                ClearSelection();
                return;
            }

            if (isDoubleClick &&
                _pdfDoc.TryGetCharIndexAtNormalizedPoint((int)pageIdx, nx, ny, 6.0, out int dblChar) &&
                _pdfDoc.TryGetWordRange((int)pageIdx, dblChar, out int wordStart, out int wordLen))
            {
                _selPointerDown = false;
                _selDragging = false;
                _selSuppressNextLinkTap = true;
                SetSinglePageSelection(pageIdx, wordStart, wordLen);
                return;
            }

            if (_pdfDoc.TryGetCharIndexAtNormalizedPoint((int)pageIdx, nx, ny, 6.0, out int charIdx))
            {
                _selPointerDown = true;
                _selDragging = false;
                _selAnchorPage = pageIdx;
                _selAnchorChar = charIdx;
                _selPressCanvasPt = canvasPt;
            }
            else
            {
                _selPointerDown = false;
                _selDragging = false;
                ClearSelection();
            }
        }

        private void PdfPagesCanvas_PointerMoved(object sender, PointerRoutedEventArgs e)
        {
            if (_pdfDoc is null || _isAutoScrolling())
            {
                return;
            }

            Point canvasPt = e.GetCurrentPoint(_pdfPagesCanvas).Position;
            PdfViewMode viewMode = _getViewMode();
            uint currentPageIndex = _getCurrentPageIndex();

            if (!_selPointerDown)
            {
                if (_layout.TryResolvePageAndNormalizedPoint(
                        canvasPt,
                        viewMode,
                        currentPageIndex,
                        out uint hoverPage,
                        out float hnx,
                        out float hny,
                        out bool inside))
                {
                    if (_virtualizer.TryGetCard(hoverPage, out PdfPageCard? hoverCtrl) && hoverCtrl is not null)
                    {
                        bool overText = inside &&
                                        _pdfDoc.TryGetCharIndexAtNormalizedPoint((int)hoverPage, hnx, hny, 6.0, out _);
                        hoverCtrl.PageGrid.SetCursor(overText ? InputSystemCursorShape.IBeam : InputSystemCursorShape.Arrow);
                    }
                }
                return;
            }

            if (!_selDragging)
            {
                double dx = canvasPt.X - _selPressCanvasPt.X;
                double dy = canvasPt.Y - _selPressCanvasPt.Y;
                if (dx * dx + dy * dy < 9.0)
                {
                    return;
                }

                _selDragging = true;
                _selSuppressNextLinkTap = true;
                _pdfPagesCanvas.CapturePointer(e.Pointer);
            }

            if (_layout.TryResolvePageAndNormalizedPoint(
                    canvasPt,
                    viewMode,
                    currentPageIndex,
                    out uint targetPage,
                    out float tnx,
                    out float tny,
                    out _))
            {
                int targetChar;
                if (!_pdfDoc.TryGetCharIndexAtNormalizedPoint((int)targetPage, tnx, tny, 24.0, out targetChar))
                {
                    int total = _pdfDoc.GetPageCharCount((int)targetPage);
                    targetChar = total > 0 ? (tny > 0.5f ? total - 1 : 0) : 0;
                }

                UpdateDragSelection(_selAnchorPage, _selAnchorChar, targetPage, targetChar);
            }

            double vpY = e.GetCurrentPoint(_scrlPdf).Position.Y;
            if (vpY < 28.0 && _scrlPdf.VerticalOffset > 0.0)
            {
                _scrlPdf.ChangeView(null, Math.Max(0.0, _scrlPdf.VerticalOffset - 16.0), null, disableAnimation: true);
            }
            else if (_scrlPdf.ViewportHeight > 0 && vpY > _scrlPdf.ViewportHeight - 28.0 && _scrlPdf.VerticalOffset < _scrlPdf.ScrollableHeight)
            {
                _scrlPdf.ChangeView(null, Math.Min(_scrlPdf.ScrollableHeight, _scrlPdf.VerticalOffset + 16.0), null, disableAnimation: true);
            }
        }

        private void PdfPagesCanvas_PointerReleased(object sender, PointerRoutedEventArgs e)
        {
            if (!_selPointerDown && !_selDragging)
            {
                return;
            }

            bool wasDragging = _selDragging;
            _selPointerDown = false;
            _selDragging = false;
            _pdfPagesCanvas.ReleasePointerCapture(e.Pointer);

            if (!wasDragging)
            {
                ClearSelection();
                _selSuppressNextLinkTap = false;
            }
            else
            {
                e.Handled = true;
            }
        }

        private void PdfPagesCanvas_PointerCanceled(object sender, PointerRoutedEventArgs e)
        {
            _selPointerDown = false;
            _selDragging = false;
            _selSuppressNextLinkTap = false;
        }

        private void SetSinglePageSelection(uint pageIndex, int startChar, int charCount)
        {
            if (_pdfDoc is null || charCount <= 0)
            {
                ClearSelection();
                return;
            }

            _pageSelections.Clear();
            List<PdfNormalizedRect> rects = _pdfDoc.GetSelectionRects((int)pageIndex, startChar, charCount);
            if (rects.Count > 0)
            {
                _pageSelections[pageIndex] = (startChar, charCount, rects);
            }

            _virtualizer.RefreshSelectionOverlays(_getViewMode());
        }

        private void UpdateDragSelection(uint anchorPage, int anchorChar, uint currentPage, int currentChar)
        {
            if (_pdfDoc is null)
            {
                return;
            }

            uint startPage;
            int startChar;
            uint endPage;
            int endChar;

            if (anchorPage < currentPage || (anchorPage == currentPage && anchorChar <= currentChar))
            {
                startPage = anchorPage;
                startChar = anchorChar;
                endPage = currentPage;
                endChar = currentChar;
            }
            else
            {
                startPage = currentPage;
                startChar = currentChar;
                endPage = anchorPage;
                endChar = anchorChar;
            }

            _pageSelections.Clear();

            for (uint p = startPage; p <= endPage; p++)
            {
                int total = _pdfDoc.GetPageCharCount((int)p);
                if (total <= 0) continue;

                int s = p == startPage ? Math.Clamp(startChar, 0, total - 1) : 0;
                int e = p == endPage ? Math.Clamp(endChar, 0, total - 1) : total - 1;
                if (e < s) continue;

                int count = e - s + 1;
                List<PdfNormalizedRect> rects = _pdfDoc.GetSelectionRects((int)p, s, count);
                if (rects.Count > 0)
                {
                    _pageSelections[p] = (s, count, rects);
                }
            }

            _virtualizer.RefreshSelectionOverlays(_getViewMode());
        }
    }
}

