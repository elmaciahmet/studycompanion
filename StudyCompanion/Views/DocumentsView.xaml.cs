using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using StudyCompanion.Helpers;
using StudyCompanion.Helpers.Pdf;
using StudyCompanion.Models;
using StudyCompanion.Services;
using StudyCompanion.Views.Pdf;
using Windows.Storage;
using Windows.UI.Core;

namespace StudyCompanion.Views
{
    public sealed partial class DocumentsView : UserControl
    {
        public event Action? CloseRequested;
        public event Action? DocumentUpdated;
        public event Action<string, string>? OpenExternalUriRequested;

        private readonly PdfDocumentLayout _layout = new();
        private readonly PdfJumpHistory _jumpHistory = new();
        private readonly PdfRenderPipeline _renderPipeline = new();
        private readonly ViewportInteractionController _viewport;
        private readonly PdfViewportVirtualizer _virtualizer;
        private readonly PdfTextSelectionController _selection;
        private readonly PdfSidebarController _sidebar;
        private readonly DispatcherQueueTimer? _renderDebounceTimer;

        private TuSyncCoordinator? _coordinator;
        private DocumentItem? _currentDoc;
        private PdfiumDocument? _pdfDoc;
        private PdfViewMode _viewMode = PdfViewMode.Continuous;
        private uint _currentPageIndex;
        private int _releaseGeneration;
        private bool _suppressViewChanged;

        public DocumentsView()
        {
            InitializeComponent();

            _viewport = new ViewportInteractionController(
                DispatcherQueue,
                ViewportHostGrid,
                ScrlPdf,
                PdfZoomHost,
                PdfPagesCanvas,
                PdfCanvasScale,
                ScrlImage,
                ImageZoomHost,
                ImageCard,
                ImageCanvasScale,
                BtnZoomReset,
                AutoScrollOverlayCanvas,
                BdrAutoScrollAnchor);

            _virtualizer = new PdfViewportVirtualizer(
                PdfPagesCanvas,
                _layout,
                _renderPipeline,
                () => _selection?.ShouldSuppressLinkTap ?? false,
                HandlePdfLinkActivated,
                pageIndex => _selection?.GetPageSelectionRects(pageIndex));

            _selection = new PdfTextSelectionController(
                ScrlPdf,
                PdfPagesCanvas,
                _layout,
                _virtualizer,
                () => _viewMode,
                () => _currentPageIndex,
                () => _viewport.IsAutoScrolling,
                () => _viewport.StopAutoScroll());

            _sidebar = new PdfSidebarController(
                DispatcherQueue,
                BdrSidebar,
                BtnToggleSidebar,
                PnlSidebarTabs,
                BtnTabPages,
                BtnTabOutlines,
                LstThumbnails,
                LstOutlines,
                _renderPipeline);

            _renderPipeline.MainPageReady += (pageIndex, bucket, bmp, links) =>
            {
                if (_pdfDoc is not null)
                {
                    _virtualizer.OnMainPageReady(_pdfDoc, _viewMode, pageIndex, bucket, bmp, links);
                }
            };
            _renderPipeline.MainRenderQueueDrained += () => _sidebar.ScheduleVisibleThumbnails();
            _renderPipeline.ThumbnailRendered += (pageIndex, bmp) =>
            {
                _sidebar.OnThumbnailRendered(pageIndex, bmp);
                _virtualizer.OnThumbnailRendered(pageIndex, bmp);
            };
            _renderPipeline.ThumbnailEvicted += pageIndex => _sidebar.OnThumbnailEvicted(pageIndex);

            _viewport.PdfZoomChanged += OnPdfZoomChanged;
            _viewport.PdfZoomSettled += OnZoomSettled;

            _sidebar.PageSelected += pageIdx => ScrollToPosition(pageIdx, 0f, showHighlight: false);
            _sidebar.OutlineSelected += (pageIdx, ny) => JumpToTargetWithHistory(pageIdx, ny, showHighlight: true);

            if (DispatcherQueue is not null)
            {
                _renderDebounceTimer = DispatcherQueue.CreateTimer();
                _renderDebounceTimer.Interval = TimeSpan.FromMilliseconds(25);
                _renderDebounceTimer.IsRepeating = false;
                _renderDebounceTimer.Tick += (_, _) => ScheduleMainViewportRender();
            }
        }

        public void Initialize(TuSyncCoordinator coordinator)
        {
            _coordinator = coordinator;
        }

        public void SetViewMode(PdfViewMode mode)
        {
            if (_viewMode == mode)
            {
                return;
            }

            PdfScrollPosition savedPos = _pdfDoc is not null
                ? GetCurrentScrollPosition()
                : new PdfScrollPosition(0, 0f);

            _viewMode = mode;

            if (_pdfDoc is null || _layout.PageCount == 0)
            {
                return;
            }

            _virtualizer.RecycleAll();
            uint targetPage = Math.Min(savedPos.PageIndex, (uint)_layout.PageCount - 1);
            ApplyCanvasSizeForMode(targetPage);
            ScrollToPosition(targetPage, savedPos.NormalizedY, showHighlight: false, disableAnimation: true);
            UpdateViewportVirtualization(requestRender: true);
        }

        public async Task OpenDocumentAsync(DocumentItem doc, bool forceRedownload = false)
        {
            if (_coordinator is null) return;
            int openGen = Interlocked.Increment(ref _releaseGeneration);
            CancelAllBackgroundWork();
            ClearPdfState();

            _currentDoc = doc;
            TxtViewerTitle.Text = doc.Title;
            SetLoading(true, "Dokument wird geladen…");

            try
            {
                bool hasLocal = !forceRedownload && !string.IsNullOrWhiteSpace(doc.LocalPath) && File.Exists(doc.LocalPath);
                string path = hasLocal
                    ? doc.LocalPath
                    : await _coordinator.DownloadDocumentAsync(doc);

                if (openGen != Volatile.Read(ref _releaseGeneration)) return;

                DocumentUpdated?.Invoke();

                string ext = Path.GetExtension(path).ToLowerInvariant();
                if (ext == ".pdf")
                {
                    await LoadPdfAsync(path, openGen);
                }
                else if (ext is ".txt" or ".md" or ".csv" or ".json" or ".xml" or ".py" or ".cs" or ".java" or ".c" or ".h")
                {
                    ShowTextPreview(await File.ReadAllTextAsync(path));
                }
                else if (ext is ".png" or ".jpg" or ".jpeg" or ".bmp")
                {
                    _viewport.InitializeImageView();
                    ImgSinglePreview.Source = new BitmapImage(new Uri(path));
                    ShowSingleImageViewer();
                    ScrlImage.ChangeView(0, 0, null, disableAnimation: true);
                }
                else
                {
                    HideViewerControls();
                    BtnOpenExternal.Visibility = Visibility.Visible;
                    SetLoading(false, $"Dateityp \"{ext}\" wurde gespeichert unter:\n{path}\nNutze „Im Programm öffnen“, um sie anzuzeigen.");
                }
            }
            catch (OperationCanceledException)
            {
                // Superseded by another open/close
            }
            catch (Exception ex)
            {
                if (openGen != Volatile.Read(ref _releaseGeneration)) return;
                HideViewerControls();
                SetLoading(false, $"Fehler beim Laden: {ex.Message}");
            }
        }

        public void ReleaseCurrentDocument()
        {
            int gen = Interlocked.Increment(ref _releaseGeneration);
            CancelAllBackgroundWork();
            ClearPdfState();

            ImgSinglePreview.Source = null;
            _viewport.ResetImageView();
            TxtFilePreview.Text = string.Empty;
            _currentDoc = null;

            ScrlPdf.Visibility = Visibility.Collapsed;
            ScrlImage.Visibility = Visibility.Collapsed;
            ScrlText.Visibility = Visibility.Collapsed;
            HideViewerControls();

            // Deferred background GC so WriteableBitmap / WIC surfaces release promptly
            _ = Task.Run(async () =>
            {
                await Task.Delay(300).ConfigureAwait(false);
                if (gen != Volatile.Read(ref _releaseGeneration)) return;
                GC.Collect(2, GCCollectionMode.Forced, blocking: false, compacting: true);
                GC.WaitForPendingFinalizers();
                if (gen != Volatile.Read(ref _releaseGeneration)) return;
                GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
            });
        }

        public bool TryJumpHistoryBack()
        {
            if (_pdfDoc is null || !_jumpHistory.TryPopBack(GetCurrentScrollPosition(), out PdfScrollPosition target))
            {
                return false;
            }

            UpdateJumpBackButton();
            ScrollToPosition(target.PageIndex, target.NormalizedY, showHighlight: false);
            return true;
        }

        public bool TryJumpHistoryForward()
        {
            if (_pdfDoc is null || !_jumpHistory.TryPopForward(GetCurrentScrollPosition(), out PdfScrollPosition target))
            {
                return false;
            }

            UpdateJumpBackButton();
            ScrollToPosition(target.PageIndex, target.NormalizedY, showHighlight: false);
            return true;
        }

        private void CancelAllBackgroundWork()
        {
            _viewport.StopAutoScroll();
            _renderDebounceTimer?.Stop();
            _viewport.StopZoomSettleTimer();
            _sidebar.StopTimer();
            _renderPipeline.CancelWork();
        }

        private void ClearPdfState()
        {
            _viewport.StopAutoScroll();
            _selection.Reset();
            _virtualizer.Reset();
            _renderPipeline.Clear();
            _sidebar.Reset();
            _layout.Clear();
            _jumpHistory.Clear();
            _viewport.ResetPdfZoom();
            _currentPageIndex = 0;
            UpdateJumpBackButton();

            PdfiumDocument? oldDoc = _pdfDoc;
            _pdfDoc = null;
            if (oldDoc is not null)
            {
                _ = Task.Run(() =>
                {
                    try { oldDoc.Dispose(); } catch { }
                });
            }
        }

        private async Task LoadPdfAsync(string path, int openGen)
        {
            PdfiumDocument pdfDoc = await Task.Run(() => PdfiumDocument.Open(path));
            if (openGen != Volatile.Read(ref _releaseGeneration))
            {
                pdfDoc.Dispose();
                return;
            }

            if (pdfDoc.PageCount == 0)
            {
                pdfDoc.Dispose();
                HideViewerControls();
                SetLoading(false, "Diese PDF-Datei enthält keine Seiten.");
                return;
            }

            _pdfDoc = pdfDoc;
            _currentPageIndex = 0;
            _viewport.InitializePdfView();
            _renderPipeline.AttachDocument(pdfDoc, _layout);
            _selection.AttachDocument(pdfDoc);

            List<PdfThumbnailItem> thumbnails = _layout.Build(pdfDoc.PageSizes);
            _sidebar.BindDocument(pdfDoc, thumbnails);
            ApplyCanvasSizeForMode(0);

            TxtTotalPages.Text = $"von {pdfDoc.PageCount}";
            TxtPageInput.Text = "1";
            ShowPdfViewer();
            _sidebar.ApplyVisibility(ActualWidth, hasValidPdf: true, forceAuto: true);

            _suppressViewChanged = true;
            ScrlPdf.ChangeView(0, 0, null, disableAnimation: true);
            _suppressViewChanged = false;

            UpdateViewportVirtualization(requestRender: true);
            _sidebar.ScheduleVisibleThumbnails();
        }

        private void ApplyCanvasSizeForMode(uint activePageIndex)
        {
            var (baseW, baseH) = _layout.GetCanvasSize(_viewMode, activePageIndex);
            _viewport.ApplyPdfCanvasSize(baseW, baseH);
        }

        private void UpdateViewportVirtualization(bool requestRender)
        {
            uint? detectedPage = _virtualizer.UpdateVirtualization(
                _pdfDoc,
                _viewMode,
                _currentPageIndex,
                _viewport.PdfZoom,
                ScrlPdf.VerticalOffset,
                ScrlPdf.ViewportHeight);

            if (detectedPage.HasValue)
            {
                SetCurrentPageIndex(detectedPage.Value);
            }

            if (requestRender)
            {
                ScheduleMainViewportRender();
            }
        }

        private void ScheduleMainViewportRender()
        {
            _renderPipeline.ScheduleMainRender(_virtualizer.RealizedPageIndices, _currentPageIndex, _viewMode);
        }

        private void OnPdfZoomChanged()
        {
            if (_pdfDoc is null) return;

            if (PdfRenderPipeline.GetDesiredBucket(_viewport.PdfZoom) != _renderPipeline.ActiveRasterBucket)
            {
                _viewport.ScheduleZoomSettle();
            }

            UpdateViewportVirtualization(requestRender: false);
            _renderDebounceTimer?.Stop();
            _renderDebounceTimer?.Start();
        }

        private void OnZoomSettled()
        {
            if (_pdfDoc is null) return;
            if (_renderPipeline.TryUpdateActiveBucket(_viewport.PdfZoom))
            {
                ScheduleMainViewportRender();
            }
        }

        private void HandlePdfLinkActivated(PdfPageLink link)
        {
            if (link.Kind == PdfLinkKind.ExternalUri)
            {
                if (!string.IsNullOrWhiteSpace(link.Uri))
                {
                    OpenExternalUriRequested?.Invoke(link.Uri, link.Uri);
                }
                return;
            }

            if (link.TargetPageIndex < 0 || link.TargetPageIndex >= _layout.PageCount)
            {
                return;
            }

            JumpToTargetWithHistory((uint)link.TargetPageIndex, link.TargetNormalizedY, showHighlight: true);
        }

        private void JumpToTargetWithHistory(uint targetPageIndex, float targetNormalizedY, bool showHighlight)
        {
            _jumpHistory.RecordJump(GetCurrentScrollPosition(), targetPageIndex, targetNormalizedY);
            UpdateJumpBackButton();
            ScrollToPosition(targetPageIndex, targetNormalizedY, showHighlight);
        }

        private PdfScrollPosition GetCurrentScrollPosition()
        {
            if (_layout.PageCount == 0)
            {
                return new PdfScrollPosition(0, 0f);
            }

            uint idx = Math.Min(_currentPageIndex, (uint)_layout.PageCount - 1);
            PageSlot slot = _layout.GetEffectiveSlot(idx, _viewMode);
            double zoom = Math.Max(0.1, _viewport.PdfZoom);
            double topY = ScrlPdf.VerticalOffset / zoom;
            float ny = (float)Math.Clamp((topY - slot.TopY) / Math.Max(1.0, slot.LogicalHeight), 0.0, 1.0);
            return new PdfScrollPosition(idx, ny);
        }

        private void ScrollToPosition(
            uint targetPageIndex,
            float normalizedY,
            bool showHighlight,
            bool disableAnimation = false)
        {
            if (_layout.PageCount == 0) return;
            _viewport.StopAutoScroll();
            targetPageIndex = Math.Min(targetPageIndex, (uint)_layout.PageCount - 1);
            normalizedY = Math.Clamp(normalizedY, 0f, 0.98f);

            if (_viewMode == PdfViewMode.SinglePage)
            {
                bool pageChanged = targetPageIndex != _currentPageIndex;
                SetCurrentPageIndex(targetPageIndex);
                ApplyCanvasSizeForMode(targetPageIndex);

                PageSlot slot = _layout.GetEffectiveSlot(targetPageIndex, _viewMode);
                double targetOffset = normalizedY > 0.01f
                    ? Math.Max(0.0, (slot.TopY + normalizedY * slot.LogicalHeight) * _viewport.PdfZoom - 28.0)
                    : 0.0;

                if (showHighlight)
                {
                    _virtualizer.QueueDeferredHighlight(targetPageIndex, normalizedY);
                }

                if (pageChanged)
                {
                    UpdateViewportVirtualization(requestRender: true);
                }
                else if (showHighlight)
                {
                    _virtualizer.RequestJumpHighlight(targetPageIndex, normalizedY, _viewMode);
                }

                ScrlPdf.ChangeView(null, targetOffset, null, disableAnimation: disableAnimation || pageChanged);
                return;
            }

            PageSlot contSlot = _layout.GetEffectiveSlot(targetPageIndex, _viewMode);
            double targetCanvasY = contSlot.TopY + normalizedY * contSlot.LogicalHeight;
            double offset = Math.Max(0.0, targetCanvasY * _viewport.PdfZoom - 28.0);

            if (showHighlight)
            {
                _virtualizer.RequestJumpHighlight(targetPageIndex, normalizedY, _viewMode);
            }

            SetCurrentPageIndex(targetPageIndex);
            ScrlPdf.ChangeView(null, offset, null, disableAnimation: disableAnimation);
        }

        private void UpdateJumpBackButton()
        {
            PdfScrollPosition? top = _jumpHistory.PeekBack();
            if (top is null)
            {
                BtnJumpBack.Visibility = Visibility.Collapsed;
                return;
            }

            TxtJumpBack.Text = $"Zurück zu S. {top.Value.PageIndex + 1}";
            BtnJumpBack.Visibility = Visibility.Visible;
        }

        private void SetCurrentPageIndex(uint pageIndex)
        {
            if (pageIndex >= (uint)_sidebar.PageCount) return;

            bool changed = pageIndex != _currentPageIndex;
            uint oldIdx = _currentPageIndex;
            _currentPageIndex = pageIndex;

            if (TxtPageInput.FocusState == FocusState.Unfocused)
            {
                string pageText = (pageIndex + 1).ToString();
                if (TxtPageInput.Text != pageText)
                {
                    TxtPageInput.Text = pageText;
                }
            }

            if (changed)
            {
                _sidebar.UpdateCurrentPage(oldIdx, pageIndex);
            }
        }

        private void TryJumpFromPageInput()
        {
            if (_pdfDoc is null || _pdfDoc.PageCount == 0) return;

            if (int.TryParse(TxtPageInput.Text.Trim(), out int requested))
            {
                uint clamped = (uint)Math.Clamp(requested, 1, _pdfDoc.PageCount) - 1;
                if (clamped != _currentPageIndex)
                {
                    ScrollToPosition(clamped, 0f, showHighlight: false);
                }
                else
                {
                    TxtPageInput.Text = (_currentPageIndex + 1).ToString();
                }
            }
            else
            {
                TxtPageInput.Text = (_currentPageIndex + 1).ToString();
            }
        }

        private void ImageCard_SizeChanged(object sender, SizeChangedEventArgs e) =>
            _viewport.UpdateImageHostSize(e.NewSize);

        private void ScrlPdf_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_pdfDoc is null) return;
            if (!_sidebar.HasUserOverride)
            {
                _sidebar.ApplyVisibility(ActualWidth, hasValidPdf: true);
            }
            UpdateViewportVirtualization(requestRender: true);
        }

        private void ScrlPdf_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
        {
            if (_suppressViewChanged || _viewport.SuppressPdfViewChanged) return;

            UpdateViewportVirtualization(requestRender: false);

            _renderDebounceTimer?.Stop();
            _renderDebounceTimer?.Start();
        }

        private void ScrlPdf_ContextRequested(UIElement sender, ContextRequestedEventArgs args) =>
            _selection.HandleContextRequested(args, _currentPageIndex);

        private void LstThumbnails_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args) =>
            _sidebar.HandleContainerContentChanging(sender, args);

        private void LstThumbnails_ItemClick(object sender, ItemClickEventArgs e) =>
            _sidebar.HandleThumbnailItemClick(e);

        private void LstOutlines_ItemClick(object sender, ItemClickEventArgs e) =>
            _sidebar.HandleOutlineItemClick(e, _layout.PageCount);

        private void BtnToggleSidebar_Click(object sender, RoutedEventArgs e) =>
            _sidebar.OnToggleClicked(ActualWidth, _pdfDoc is not null && _pdfDoc.PageCount > 0);

        private void BtnTabPages_Click(object sender, RoutedEventArgs e) => _sidebar.SwitchToPagesTab();
        private void BtnTabOutlines_Click(object sender, RoutedEventArgs e) => _sidebar.SwitchToOutlinesTab();
        private void BtnJumpBack_Click(object sender, RoutedEventArgs e) => TryJumpHistoryBack();

        private void TxtPageInput_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                e.Handled = true;
                TryJumpFromPageInput();
            }
            else if (e.Key == Windows.System.VirtualKey.Escape)
            {
                e.Handled = true;
                TxtPageInput.Text = (_currentPageIndex + 1).ToString();
                BtnBack.Focus(FocusState.Programmatic);
            }
        }

        private void TxtPageInput_LostFocus(object sender, RoutedEventArgs e) => TryJumpFromPageInput();

        private void DocumentsView_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (Visibility != Visibility.Visible) return;

            bool ctrlDown = InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
                .HasFlag(CoreVirtualKeyStates.Down);

            if (ctrlDown && (int)e.Key == 187) // OEM Plus
            {
                e.Handled = true;
                _viewport.AdjustZoom(0.25f);
                return;
            }
            if (ctrlDown && (int)e.Key == 189) // OEM Minus
            {
                e.Handled = true;
                _viewport.AdjustZoom(-0.25f);
                return;
            }

            if (e.Key == Windows.System.VirtualKey.PageUp && _pdfDoc is not null && _currentPageIndex > 0)
            {
                e.Handled = true;
                ScrollToPosition(_currentPageIndex - 1, 0f, showHighlight: false);
            }
            else if (e.Key == Windows.System.VirtualKey.PageDown && _pdfDoc is not null && _currentPageIndex + 1 < (uint)_pdfDoc.PageCount)
            {
                e.Handled = true;
                ScrollToPosition(_currentPageIndex + 1, 0f, showHighlight: false);
            }
        }

        private void EscapeAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
        {
            if (Visibility != Visibility.Visible) return;
            if (_viewport.IsAutoScrolling)
            {
                _viewport.StopAutoScroll();
                args.Handled = true;
                return;
            }
            CloseRequested?.Invoke();
            args.Handled = true;
        }

        private void PageUpAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
        {
            if (Visibility != Visibility.Visible || _pdfDoc is null || _currentPageIndex == 0) return;
            args.Handled = true;
            ScrollToPosition(_currentPageIndex - 1, 0f, showHighlight: false);
        }

        private void PageDownAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
        {
            if (Visibility != Visibility.Visible || _pdfDoc is null || _currentPageIndex + 1 >= (uint)_pdfDoc.PageCount) return;
            args.Handled = true;
            ScrollToPosition(_currentPageIndex + 1, 0f, showHighlight: false);
        }

        private void ZoomInAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
        {
            if (Visibility != Visibility.Visible || (_pdfDoc is null && !_viewport.IsImageMode)) return;
            args.Handled = true;
            _viewport.AdjustZoom(0.25f);
        }

        private void ZoomOutAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
        {
            if (Visibility != Visibility.Visible || (_pdfDoc is null && !_viewport.IsImageMode)) return;
            args.Handled = true;
            _viewport.AdjustZoom(-0.25f);
        }

        private void ZoomResetAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
        {
            if (Visibility != Visibility.Visible || (_pdfDoc is null && !_viewport.IsImageMode)) return;
            args.Handled = true;
            _viewport.ResetActiveZoom();
        }

        private void CopyAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
        {
            if (Visibility != Visibility.Visible || _pdfDoc is null || !_selection.HasSelection) return;
            if (TxtPageInput.FocusState != FocusState.Unfocused) return;

            args.Handled = true;
            _ = _selection.CopySelectedTextToClipboardAsync(deferForFlyoutClose: false);
        }

        private void ShowPdfViewer()
        {
            PnlPlaceholder.Visibility = Visibility.Collapsed;
            ScrlText.Visibility = Visibility.Collapsed;
            ScrlImage.Visibility = Visibility.Collapsed;
            ScrlPdf.Visibility = Visibility.Visible;
            PnlPageNav.Visibility = Visibility.Visible;
            SepToolbar.Visibility = Visibility.Visible;
            PnlZoom.Visibility = Visibility.Visible;
            BtnOpenExternal.Visibility = Visibility.Visible;
            BtnToggleSidebar.Visibility = Visibility.Visible;
        }

        private void ShowSingleImageViewer()
        {
            PnlPlaceholder.Visibility = Visibility.Collapsed;
            ScrlText.Visibility = Visibility.Collapsed;
            ScrlPdf.Visibility = Visibility.Collapsed;
            ScrlImage.Visibility = Visibility.Visible;
            PnlPageNav.Visibility = Visibility.Collapsed;
            SepToolbar.Visibility = Visibility.Collapsed;
            PnlZoom.Visibility = Visibility.Visible;
            BtnOpenExternal.Visibility = Visibility.Visible;
            BtnToggleSidebar.Visibility = Visibility.Collapsed;
            BdrSidebar.Visibility = Visibility.Collapsed;
        }

        private void ShowTextPreview(string content)
        {
            PnlPlaceholder.Visibility = Visibility.Collapsed;
            ScrlPdf.Visibility = Visibility.Collapsed;
            ScrlImage.Visibility = Visibility.Collapsed;
            ScrlText.Visibility = Visibility.Visible;
            HideViewerControls();
            BtnOpenExternal.Visibility = Visibility.Visible;
            TxtFilePreview.Text = content;
        }

        private void HideViewerControls()
        {
            PnlPageNav.Visibility = Visibility.Collapsed;
            SepToolbar.Visibility = Visibility.Collapsed;
            PnlZoom.Visibility = Visibility.Collapsed;
            BtnToggleSidebar.Visibility = Visibility.Collapsed;
            BdrSidebar.Visibility = Visibility.Collapsed;
            BtnJumpBack.Visibility = Visibility.Collapsed;
            BtnOpenExternal.Visibility = Visibility.Collapsed;
        }

        private void SetLoading(bool loading, string message)
        {
            ScrlPdf.Visibility = Visibility.Collapsed;
            ScrlImage.Visibility = Visibility.Collapsed;
            ScrlText.Visibility = Visibility.Collapsed;
            PnlPlaceholder.Visibility = Visibility.Visible;
            PrgLoading.IsActive = loading;
            PrgLoading.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
            TxtPlaceholder.Text = message;
        }

        private void BtnBack_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();

        private void BtnPrevPage_Click(object sender, RoutedEventArgs e)
        {
            if (_pdfDoc is not null && _currentPageIndex > 0)
            {
                ScrollToPosition(_currentPageIndex - 1, 0f, showHighlight: false);
            }
        }

        private void BtnNextPage_Click(object sender, RoutedEventArgs e)
        {
            if (_pdfDoc is not null && _currentPageIndex + 1 < (uint)_pdfDoc.PageCount)
            {
                ScrollToPosition(_currentPageIndex + 1, 0f, showHighlight: false);
            }
        }

        private void BtnZoomIn_Click(object sender, RoutedEventArgs e) => _viewport.AdjustZoom(0.25f);
        private void BtnZoomOut_Click(object sender, RoutedEventArgs e) => _viewport.AdjustZoom(-0.25f);
        private void BtnZoomReset_Click(object sender, RoutedEventArgs e) => _viewport.ResetActiveZoom();

        private async void BtnOpenExternal_Click(object sender, RoutedEventArgs e)
        {
            if (_currentDoc is null || string.IsNullOrWhiteSpace(_currentDoc.LocalPath) || !File.Exists(_currentDoc.LocalPath))
            {
                return;
            }

            try
            {
                StorageFile file = await StorageFile.GetFileFromPathAsync(_currentDoc.LocalPath);
                await Windows.System.Launcher.LaunchFileAsync(file);
            }
            catch (Exception ex)
            {
                SetLoading(false, $"Externes Öffnen fehlgeschlagen: {ex.Message}");
            }
        }

        private async void MenuShowInFolder_Click(object sender, RoutedEventArgs e)
        {
            if (_coordinator is null) return;
            try
            {
                if (_currentDoc is not null && !string.IsNullOrWhiteSpace(_currentDoc.LocalPath) && File.Exists(_currentDoc.LocalPath))
                {
                    Process.Start("explorer.exe", $"/select,\"{_currentDoc.LocalPath}\"");
                }
                else
                {
                    Directory.CreateDirectory(_coordinator.DownloadsDirectory);
                    await Windows.System.Launcher.LaunchFolderPathAsync(_coordinator.DownloadsDirectory);
                }
            }
            catch
            {
                // Best-effort folder reveal
            }
        }

        private async void MenuReload_Click(object sender, RoutedEventArgs e)
        {
            if (_currentDoc is not null)
            {
                await OpenDocumentAsync(_currentDoc, forceRedownload: true);
            }
        }
    }
}
