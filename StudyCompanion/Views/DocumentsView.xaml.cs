using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using StudyCompanion.Helpers;
using StudyCompanion.Models;
using StudyCompanion.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;
using Windows.UI;
using Windows.UI.Core;

namespace StudyCompanion.Views
{
    public sealed partial class DocumentsView : UserControl
    {
        private const long MaxMainCacheBytes = 48L * 1024L * 1024L;
        private const int MaxThumbnailCacheCount = 48;
        private const int ThumbnailRasterWidth = 200;
        private const double PageGap = 16.0;
        private const double CanvasPadding = 24.0;
        private const double SidebarAutoOpenWidth = 760.0;
        private const double HighResZoomThreshold = 1.6;
        private const float MinZoom = 0.5f;
        private const float MaxZoom = 4.0f;

        public event Action? CloseRequested;
        public event Action? DocumentUpdated;
        public event Action<string, string>? OpenExternalUriRequested;

        private readonly record struct PageSlot(
            uint PageIndex,
            double TopY,
            double LeftX,
            double LogicalWidth,
            double LogicalHeight,
            double RawWidthDip,
            double RawHeightDip);

        private readonly record struct MainCacheKey(uint PageIndex, uint RasterBucket);
        private readonly record struct PdfScrollPosition(uint PageIndex, float NormalizedY);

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

        // Derived Grid so we can switch between Arrow and IBeam cursor over PDF text.
        private sealed partial class PdfPageSurfaceGrid : Grid
        {
            private static readonly InputSystemCursor ArrowCursor = InputSystemCursor.Create(InputSystemCursorShape.Arrow);
            private static readonly InputSystemCursor IBeamCursor = InputSystemCursor.Create(InputSystemCursorShape.IBeam);
            private InputSystemCursorShape _currentShape = InputSystemCursorShape.Arrow;

            public void SetCursor(InputSystemCursorShape shape)
            {
                if (_currentShape == shape) return;
                _currentShape = shape;
                ProtectedCursor = shape == InputSystemCursorShape.IBeam ? IBeamCursor : ArrowCursor;
            }
        }

        private sealed class RealizedPageControl
        {
            public Border RootCard { get; }
            public PdfPageSurfaceGrid PageGrid { get; }
            public Image PreviewImg { get; }
            public Image HighResImg { get; }
            public Canvas SelectionOverlay { get; }
            public Canvas LinkOverlay { get; }
            public Border JumpHighlightBar { get; }
            public uint BoundPageIndex { get; set; } = uint.MaxValue;
            public uint BoundHighResBucket { get; set; }
            public bool LinksBound { get; set; }
            public Storyboard? HighlightStoryboard { get; set; }

            public RealizedPageControl()
            {
                PreviewImg = new Image { Stretch = Stretch.Fill };
                HighResImg = new Image { Stretch = Stretch.Fill };
                SelectionOverlay = new Canvas { IsHitTestVisible = false };
                LinkOverlay = new Canvas { Background = null };

                JumpHighlightBar = new Border
                {
                    VerticalAlignment = VerticalAlignment.Top,
                    Height = 30,
                    CornerRadius = new CornerRadius(3),
                    IsHitTestVisible = false,
                    Opacity = 0,
                    Background = new SolidColorBrush(Color.FromArgb(64, 0, 120, 212)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(140, 0, 120, 212)),
                    BorderThickness = new Thickness(0, 1.5, 0, 1.5)
                };

                PageGrid = new PdfPageSurfaceGrid();
                PageGrid.Children.Add(PreviewImg);
                PageGrid.Children.Add(HighResImg);
                PageGrid.Children.Add(SelectionOverlay);
                PageGrid.Children.Add(JumpHighlightBar);
                PageGrid.Children.Add(LinkOverlay);

                RootCard = new Border
                {
                    Background = new SolidColorBrush(Colors.White),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(40, 0, 0, 0)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(2),
                    Child = PageGrid
                };
            }

            public void ClearForRecycle()
            {
                HighlightStoryboard?.Stop();
                JumpHighlightBar.Opacity = 0;
                PreviewImg.Source = null;
                HighResImg.Source = null;
                SelectionOverlay.Children.Clear();
                LinkOverlay.Children.Clear();
                PageGrid.SetCursor(InputSystemCursorShape.Arrow);
                BoundPageIndex = uint.MaxValue;
                BoundHighResBucket = 0;
                LinksBound = false;
            }
        }

        // Border is sealed in WinUI 3; derive from Grid so ProtectedCursor can be set.
        private sealed partial class PdfLinkHitTarget : Grid
        {
            private static readonly SolidColorBrush TransparentBrush = new(Colors.Transparent);
            private readonly SolidColorBrush _hoverBrush;
            private readonly PdfPageLink _link;
            private readonly Func<bool> _suppressClick;
            private readonly Action<PdfPageLink> _onActivated;

            public PdfLinkHitTarget(
                PdfPageLink link,
                Color accentColor,
                Func<bool> suppressClick,
                Action<PdfPageLink> onActivated)
            {
                _link = link;
                _suppressClick = suppressClick;
                _onActivated = onActivated;
                _hoverBrush = new SolidColorBrush(Color.FromArgb(36, accentColor.R, accentColor.G, accentColor.B));

                Background = TransparentBrush;
                CornerRadius = new CornerRadius(2);
                ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Hand);

                if (!string.IsNullOrWhiteSpace(link.Tooltip))
                {
                    ToolTipService.SetToolTip(this, link.Tooltip);
                }

                PointerEntered += (_, _) => Background = _hoverBrush;
                PointerExited += (_, _) => Background = TransparentBrush;
                Tapped += (_, e) =>
                {
                    if (_suppressClick())
                    {
                        return;
                    }
                    e.Handled = true;
                    _onActivated(_link);
                };
            }
        }

        private TuSyncCoordinator? _coordinator;
        private DocumentItem? _currentDoc;
        private PdfiumDocument? _pdfDoc;
        private PdfViewMode _viewMode = PdfViewMode.Continuous;
        private uint _currentPageIndex;
        private int _releaseGeneration;
        private bool _isImageMode;
        private float _pdfZoom = 1.0f;
        private float _imageZoom = 1.0f;
        private bool _sidebarUserOverride;
        private bool _sidebarRequestedOpen;
        private bool _isOutlinesTabActive;
        private bool _suppressThumbSelectionEvent;
        private bool _suppressViewChanged;
        private double _continuousCanvasWidth;
        private double _continuousCanvasHeight;

        private readonly List<PageSlot> _pageSlots = new();
        private readonly List<PdfThumbnailItem> _thumbnailItems = new();
        private readonly Dictionary<uint, RealizedPageControl> _realizedPages = new();
        private readonly Stack<RealizedPageControl> _pagePool = new();

        private readonly Dictionary<MainCacheKey, MainCacheEntry> _mainCache = new();
        private readonly LinkedList<MainCacheKey> _mainLru = new();
        private long _mainCacheBytes;

        private readonly Dictionary<uint, WriteableBitmap> _thumbCache = new();
        private readonly LinkedList<uint> _thumbLru = new();

        private readonly Stack<PdfScrollPosition> _jumpBackStack = new();
        private readonly Stack<PdfScrollPosition> _jumpForwardStack = new();

        private CancellationTokenSource? _docCts;
        private CancellationTokenSource? _mainRenderCts;
        private CancellationTokenSource? _thumbRenderCts;
        private int _pendingMainRenderCount;

        private ScrollViewer? _thumbScrollViewer;
        private bool _thumbScrollHooked;
        private uint _pendingHighlightPage = uint.MaxValue;
        private float _pendingHighlightNy;

        private readonly DispatcherQueueTimer? _renderDebounceTimer;
        private readonly DispatcherQueueTimer? _zoomSettleTimer;
        private readonly DispatcherQueueTimer? _thumbDebounceTimer;
        private uint _activeRasterBucket = 1;

        // Browser-style middle-click auto-scroll state
        private bool _isAutoScrolling;
        private bool _middleButtonHeld;
        private bool _autoScrollDragged;
        private bool _autoScrollHooked;
        private Point _autoScrollOrigin;
        private Point _autoScrollCurrentPt;
        private double _autoScrollAccumX;
        private double _autoScrollAccumY;
        private long _lastAutoScrollTicks;
        private readonly Stopwatch _autoScrollStopwatch = new();

        // Native PDFium text selection state
        private bool _selPointerDown;
        private bool _selDragging;
        private bool _selSuppressNextLinkTap;
        private uint _selAnchorPage;
        private int _selAnchorChar;
        private Point _selPressCanvasPt;
        private long _lastLeftClickTick;
        private Point _lastLeftClickCanvasPt;
        private readonly Dictionary<uint, (int StartChar, int Count, List<PdfNormalizedRect> Rects)> _pageSelections = new();

        private bool HasTextSelection => _pageSelections.Count > 0;

        public DocumentsView()
        {
            InitializeComponent();
            ScrlPdf.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(ActiveViewer_PointerWheelChanged), handledEventsToo: true);
            ScrlImage.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(ActiveViewer_PointerWheelChanged), handledEventsToo: true);

            ViewportHostGrid.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(ViewportHostGrid_PointerPressed), handledEventsToo: true);
            ViewportHostGrid.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(ViewportHostGrid_PointerMoved), handledEventsToo: true);
            ViewportHostGrid.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(ViewportHostGrid_PointerReleased), handledEventsToo: true);
            ViewportHostGrid.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(ViewportHostGrid_PointerCaptureLost), handledEventsToo: true);

            PdfPagesCanvas.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(PdfPagesCanvas_PointerPressed), handledEventsToo: true);
            PdfPagesCanvas.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(PdfPagesCanvas_PointerMoved), handledEventsToo: true);
            PdfPagesCanvas.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(PdfPagesCanvas_PointerReleased), handledEventsToo: true);
            PdfPagesCanvas.PointerCanceled += PdfPagesCanvas_PointerCanceled;

            if (DispatcherQueue is not null)
            {
                _renderDebounceTimer = DispatcherQueue.CreateTimer();
                _renderDebounceTimer.Interval = TimeSpan.FromMilliseconds(25);
                _renderDebounceTimer.IsRepeating = false;
                _renderDebounceTimer.Tick += (_, _) => ScheduleMainViewportRender();

                _zoomSettleTimer = DispatcherQueue.CreateTimer();
                _zoomSettleTimer.Interval = TimeSpan.FromMilliseconds(180);
                _zoomSettleTimer.IsRepeating = false;
                _zoomSettleTimer.Tick += (_, _) => OnZoomSettled();

                _thumbDebounceTimer = DispatcherQueue.CreateTimer();
                _thumbDebounceTimer.Interval = TimeSpan.FromMilliseconds(60);
                _thumbDebounceTimer.IsRepeating = false;
                _thumbDebounceTimer.Tick += (_, _) => ScheduleVisibleThumbnailRenders();
            }

            LstThumbnails.Loaded += LstThumbnails_Loaded;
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

            if (_pdfDoc is null || _pageSlots.Count == 0)
            {
                return;
            }

            RecycleAllRealizedPages();
            uint targetPage = Math.Min(savedPos.PageIndex, (uint)_pageSlots.Count - 1);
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
                    _isImageMode = true;
                    _imageZoom = 1.0f;
                    ImageCanvasScale.ScaleX = 1.0;
                    ImageCanvasScale.ScaleY = 1.0;
                    BtnZoomReset.Content = "100%";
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
            _imageZoom = 1.0f;
            ImageCanvasScale.ScaleX = 1.0;
            ImageCanvasScale.ScaleY = 1.0;
            ImageZoomHost.Width = double.NaN;
            ImageZoomHost.Height = double.NaN;
            TxtFilePreview.Text = string.Empty;
            _currentDoc = null;
            _isImageMode = false;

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
            if (_pdfDoc is null || _jumpBackStack.Count == 0)
            {
                return false;
            }

            _jumpForwardStack.Push(GetCurrentScrollPosition());
            PdfScrollPosition target = _jumpBackStack.Pop();
            UpdateJumpBackButton();
            ScrollToPosition(target.PageIndex, target.NormalizedY, showHighlight: false);
            return true;
        }

        public bool TryJumpHistoryForward()
        {
            if (_pdfDoc is null || _jumpForwardStack.Count == 0)
            {
                return false;
            }

            _jumpBackStack.Push(GetCurrentScrollPosition());
            PdfScrollPosition target = _jumpForwardStack.Pop();
            UpdateJumpBackButton();
            ScrollToPosition(target.PageIndex, target.NormalizedY, showHighlight: false);
            return true;
        }

        private void CancelAllBackgroundWork()
        {
            StopAutoScroll();
            _renderDebounceTimer?.Stop();
            _zoomSettleTimer?.Stop();
            _thumbDebounceTimer?.Stop();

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

        private void RecycleAllRealizedPages()
        {
            foreach (RealizedPageControl ctrl in _realizedPages.Values)
            {
                ctrl.ClearForRecycle();
                PdfPagesCanvas.Children.Remove(ctrl.RootCard);
                _pagePool.Push(ctrl);
            }
            _realizedPages.Clear();
        }

        private void ClearPdfState()
        {
            StopAutoScroll();
            ClearTextSelection();
            _selPointerDown = false;
            _selDragging = false;
            _selSuppressNextLinkTap = false;

            RecycleAllRealizedPages();

            _mainCache.Clear();
            _mainLru.Clear();
            _mainCacheBytes = 0;

            _thumbCache.Clear();
            _thumbLru.Clear();

            foreach (PdfThumbnailItem item in _thumbnailItems)
            {
                item.Thumbnail = null;
            }
            _thumbnailItems.Clear();
            LstThumbnails.ItemsSource = null;
            LstOutlines.ItemsSource = null;

            _pageSlots.Clear();
            _currentPageIndex = 0;
            _pdfZoom = 1.0f;
            PdfCanvasScale.ScaleX = 1.0;
            PdfCanvasScale.ScaleY = 1.0;
            PdfZoomHost.Width = 0;
            PdfZoomHost.Height = 0;
            _activeRasterBucket = 1;
            _pendingHighlightPage = uint.MaxValue;
            _jumpBackStack.Clear();
            _jumpForwardStack.Clear();
            UpdateJumpBackButton();

            _isOutlinesTabActive = false;
            PnlSidebarTabs.Visibility = Visibility.Collapsed;
            LstOutlines.Visibility = Visibility.Collapsed;
            LstThumbnails.Visibility = Visibility.Visible;
            BdrSidebar.Visibility = Visibility.Collapsed;
            BtnToggleSidebar.Visibility = Visibility.Collapsed;
            BtnToggleSidebar.IsChecked = false;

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
            _isImageMode = false;
            _docCts = new CancellationTokenSource();

            _currentPageIndex = 0;
            _pdfZoom = 1.0f;
            PdfCanvasScale.ScaleX = 1.0;
            PdfCanvasScale.ScaleY = 1.0;
            BtnZoomReset.Content = "100%";
            _activeRasterBucket = 1;
            _sidebarUserOverride = false;
            _sidebarRequestedOpen = pdfDoc.PageCount > 1;

            BuildPageLayoutAndThumbnails(pdfDoc);
            ApplyCanvasSizeForMode(0);

            if (pdfDoc.Outlines.Count > 0)
            {
                LstOutlines.ItemsSource = pdfDoc.Outlines;
                PnlSidebarTabs.Visibility = Visibility.Visible;
                UpdateSidebarTabVisuals();
            }

            TxtTotalPages.Text = $"von {pdfDoc.PageCount}";
            TxtPageInput.Text = "1";
            ShowPdfViewer();
            ApplySidebarVisibility(forceAuto: true);

            _suppressViewChanged = true;
            ScrlPdf.ChangeView(0, 0, null, disableAnimation: true);
            _suppressViewChanged = false;

            UpdateViewportVirtualization(requestRender: true);
            ScheduleVisibleThumbnailRenders();
        }

        private void BuildPageLayoutAndThumbnails(PdfiumDocument pdfDoc)
        {
            _pageSlots.Clear();
            _thumbnailItems.Clear();

            int count = pdfDoc.PageCount;
            double maxWidth = 0;
            double y = CanvasPadding;

            List<(double LogicalW, double LogicalH, double RawW, double RawH)> dims = new(count);
            for (int i = 0; i < count; i++)
            {
                var (rawW, rawH) = pdfDoc.PageSizes[i];
                rawW = Math.Max(1.0, rawW);
                rawH = Math.Max(1.0, rawH);
                double logicalW = Math.Clamp(rawW * 1.08, 520.0, 920.0);
                double logicalH = Math.Round(logicalW * (rawH / rawW));
                dims.Add((logicalW, logicalH, rawW, rawH));
                if (logicalW > maxWidth) maxWidth = logicalW;
            }

            _continuousCanvasWidth = maxWidth + CanvasPadding * 2.0;

            for (int i = 0; i < count; i++)
            {
                var (lw, lh, rw, rh) = dims[i];
                double leftX = (_continuousCanvasWidth - lw) / 2.0;
                _pageSlots.Add(new PageSlot((uint)i, y, leftX, lw, lh, rw, rh));
                y += lh + PageGap;

                double scale = Math.Min(124.0 / lw, 172.0 / lh);
                double tw = Math.Max(48.0, Math.Round(lw * scale));
                double th = Math.Max(48.0, Math.Round(lh * scale));
                _thumbnailItems.Add(new PdfThumbnailItem((uint)i, tw, th)
                {
                    IsCurrentPage = i == 0
                });
            }

            _continuousCanvasHeight = count > 0 ? y - PageGap + CanvasPadding : 0;

            _suppressThumbSelectionEvent = true;
            LstThumbnails.ItemsSource = _thumbnailItems;
            if (_thumbnailItems.Count > 0)
            {
                LstThumbnails.SelectedIndex = 0;
            }
            _suppressThumbSelectionEvent = false;
        }

        private PageSlot GetEffectiveSlot(uint pageIndex)
        {
            PageSlot baseSlot = _pageSlots[(int)pageIndex];
            if (_viewMode == PdfViewMode.SinglePage)
            {
                return baseSlot with
                {
                    LeftX = CanvasPadding,
                    TopY = CanvasPadding
                };
            }

            return baseSlot;
        }

        private void ApplyCanvasSizeForMode(uint activePageIndex)
        {
            if (_pageSlots.Count == 0)
            {
                PdfPagesCanvas.Width = 0;
                PdfPagesCanvas.Height = 0;
                PdfZoomHost.Width = 0;
                PdfZoomHost.Height = 0;
                return;
            }

            double baseW;
            double baseH;
            if (_viewMode == PdfViewMode.SinglePage)
            {
                PageSlot s = _pageSlots[(int)Math.Min(activePageIndex, (uint)_pageSlots.Count - 1)];
                baseW = s.LogicalWidth + CanvasPadding * 2.0;
                baseH = s.LogicalHeight + CanvasPadding * 2.0;
            }
            else
            {
                baseW = _continuousCanvasWidth;
                baseH = _continuousCanvasHeight;
            }

            PdfPagesCanvas.Width = baseW;
            PdfPagesCanvas.Height = baseH;
            PdfZoomHost.Width = baseW * _pdfZoom;
            PdfZoomHost.Height = baseH * _pdfZoom;
        }

        private void ImageCard_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            ImageZoomHost.Width = e.NewSize.Width * _imageZoom;
            ImageZoomHost.Height = e.NewSize.Height * _imageZoom;
        }

        private void ApplySidebarVisibility(bool forceAuto = false)
        {
            if (_pdfDoc is null || _pdfDoc.PageCount == 0)
            {
                BdrSidebar.Visibility = Visibility.Collapsed;
                BtnToggleSidebar.Visibility = Visibility.Collapsed;
                return;
            }

            BtnToggleSidebar.Visibility = Visibility.Visible;

            bool shouldShow;
            if (_sidebarUserOverride && !forceAuto)
            {
                shouldShow = _sidebarRequestedOpen;
            }
            else if (ActualWidth > 0 && ActualWidth < SidebarAutoOpenWidth)
            {
                shouldShow = false;
            }
            else
            {
                shouldShow = _sidebarRequestedOpen;
            }

            BdrSidebar.Visibility = shouldShow ? Visibility.Visible : Visibility.Collapsed;
            BtnToggleSidebar.IsChecked = shouldShow;

            if (shouldShow && !_isOutlinesTabActive)
            {
                _thumbDebounceTimer?.Stop();
                _thumbDebounceTimer?.Start();
            }
        }

        private void UpdateSidebarTabVisuals()
        {
            Style? accentStyle = UiFactory.GetStyle("AccentButtonStyle");
            Style? subtleStyle = UiFactory.GetStyle("SubtleButtonStyle");

            BtnTabPages.Style = !_isOutlinesTabActive ? accentStyle : subtleStyle;
            BtnTabOutlines.Style = _isOutlinesTabActive ? accentStyle : subtleStyle;
            LstThumbnails.Visibility = !_isOutlinesTabActive ? Visibility.Visible : Visibility.Collapsed;
            LstOutlines.Visibility = _isOutlinesTabActive ? Visibility.Visible : Visibility.Collapsed;

            if (!_isOutlinesTabActive)
            {
                ScheduleVisibleThumbnailRenders();
            }
        }

        private void ScrlPdf_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_pdfDoc is null) return;
            if (!_sidebarUserOverride)
            {
                ApplySidebarVisibility();
            }
            UpdateViewportVirtualization(requestRender: true);
        }

        private void ScrlPdf_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
        {
            if (_suppressViewChanged) return;

            UpdateViewportVirtualization(requestRender: false);

            _renderDebounceTimer?.Stop();
            _renderDebounceTimer?.Start();
        }

        private void OnZoomSettled()
        {
            if (_pdfDoc is null) return;
            uint desiredBucket = _pdfZoom >= HighResZoomThreshold ? 2u : 1u;
            if (desiredBucket == _activeRasterBucket) return;

            _activeRasterBucket = desiredBucket;
            ScheduleMainViewportRender();
        }

        private void UpdateViewportVirtualization(bool requestRender)
        {
            if (_pdfDoc is null || _pageSlots.Count == 0)
            {
                return;
            }

            int realizeStart;
            int realizeEnd;

            if (_viewMode == PdfViewMode.SinglePage)
            {
                int current = (int)Math.Min(_currentPageIndex, (uint)_pageSlots.Count - 1);
                realizeStart = current;
                realizeEnd = current;
            }
            else
            {
                double zoom = Math.Max(0.1, _pdfZoom);
                double viewportHeight = ScrlPdf.ViewportHeight > 0 ? ScrlPdf.ViewportHeight : 700.0;
                double visibleTop = ScrlPdf.VerticalOffset / zoom;
                double visibleBottom = (ScrlPdf.VerticalOffset + viewportHeight) / zoom;

                int firstVisible = FindFirstPageAtOrAfter(visibleTop);
                int lastVisible = FindLastPageAtOrBefore(visibleBottom);
                if (lastVisible < firstVisible) lastVisible = firstVisible;

                double focusY = visibleTop + Math.Min(160.0, (visibleBottom - visibleTop) * 0.35);
                int activeIdx = FindPageContainingY(focusY);
                SetCurrentPageIndex((uint)Math.Clamp(activeIdx, 0, _pageSlots.Count - 1));

                realizeStart = Math.Max(0, firstVisible - 1);
                realizeEnd = Math.Min(_pageSlots.Count - 1, lastVisible + 1);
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
                    RealizedPageControl ctrl = _realizedPages[idx];
                    _realizedPages.Remove(idx);
                    ctrl.ClearForRecycle();
                    PdfPagesCanvas.Children.Remove(ctrl.RootCard);
                    _pagePool.Push(ctrl);
                }
            }

            for (int i = realizeStart; i <= realizeEnd; i++)
            {
                uint pageIdx = (uint)i;
                PageSlot slot = GetEffectiveSlot(pageIdx);
                if (!_realizedPages.TryGetValue(pageIdx, out RealizedPageControl? ctrl))
                {
                    ctrl = _pagePool.Count > 0 ? _pagePool.Pop() : new RealizedPageControl();
                    BindPageControl(ctrl, slot);
                    _realizedPages[pageIdx] = ctrl;
                    PdfPagesCanvas.Children.Add(ctrl.RootCard);
                }
                else
                {
                    TryApplyCachedImages(ctrl, pageIdx);
                    if (!ctrl.LinksBound)
                    {
                        EnsureLinksBound(ctrl, slot);
                    }
                }

                if (pageIdx == _pendingHighlightPage)
                {
                    TriggerHighlightAnimation(ctrl, slot, _pendingHighlightNy);
                    _pendingHighlightPage = uint.MaxValue;
                }
            }

            if (requestRender)
            {
                ScheduleMainViewportRender();
            }
        }

        private void BindPageControl(RealizedPageControl ctrl, PageSlot slot)
        {
            ctrl.BoundPageIndex = slot.PageIndex;
            ctrl.BoundHighResBucket = 0;
            ctrl.LinksBound = false;

            ctrl.RootCard.Width = slot.LogicalWidth;
            ctrl.RootCard.Height = slot.LogicalHeight;
            ctrl.PageGrid.Width = slot.LogicalWidth;
            ctrl.PageGrid.Height = slot.LogicalHeight;
            ctrl.SelectionOverlay.Width = slot.LogicalWidth;
            ctrl.SelectionOverlay.Height = slot.LogicalHeight;
            ctrl.LinkOverlay.Width = slot.LogicalWidth;
            ctrl.LinkOverlay.Height = slot.LogicalHeight;

            Canvas.SetLeft(ctrl.RootCard, slot.LeftX);
            Canvas.SetTop(ctrl.RootCard, slot.TopY);

            TryApplyCachedImages(ctrl, slot.PageIndex);
            ApplySelectionOverlayToControl(ctrl, slot);
            EnsureLinksBound(ctrl, slot);
        }

        private void TryApplyCachedImages(RealizedPageControl ctrl, uint pageIndex)
        {
            MainCacheKey preferredKey = new(pageIndex, _activeRasterBucket);
            if (_mainCache.TryGetValue(preferredKey, out MainCacheEntry? preferred))
            {
                TouchMainLru(preferredKey);
                ctrl.HighResImg.Source = preferred.Image;
                ctrl.PreviewImg.Source = null;
                ctrl.BoundHighResBucket = _activeRasterBucket;
                return;
            }

            uint altBucket = _activeRasterBucket == 1u ? 2u : 1u;
            MainCacheKey altKey = new(pageIndex, altBucket);
            if (_mainCache.TryGetValue(altKey, out MainCacheEntry? alt))
            {
                TouchMainLru(altKey);
                ctrl.HighResImg.Source = alt.Image;
                ctrl.PreviewImg.Source = null;
                ctrl.BoundHighResBucket = altBucket;
                return;
            }

            ctrl.HighResImg.Source = null;
            ctrl.BoundHighResBucket = 0;
            if (_thumbCache.TryGetValue(pageIndex, out WriteableBitmap? thumb))
            {
                TouchThumbLru(pageIndex);
                ctrl.PreviewImg.Source = thumb;
            }
            else
            {
                ctrl.PreviewImg.Source = null;
            }
        }

        private void EnsureLinksBound(RealizedPageControl ctrl, PageSlot slot)
        {
            if (_pdfDoc is null || ctrl.LinksBound)
            {
                return;
            }

            if (ctrl.HighResImg.Source is not null)
            {
                IReadOnlyList<PdfPageLink> links = _pdfDoc.GetPageLinks((int)slot.PageIndex);
                PopulateLinkOverlay(ctrl, slot, links);
            }
        }

        private void PopulateLinkOverlay(RealizedPageControl ctrl, PageSlot slot, IReadOnlyList<PdfPageLink> links)
        {
            ctrl.LinkOverlay.Children.Clear();
            ctrl.LinksBound = true;

            if (links.Count == 0)
            {
                return;
            }

            Color accent = ResolveAccentColor();
            foreach (PdfPageLink link in links)
            {
                double x = link.Bounds.Left * slot.LogicalWidth;
                double y = link.Bounds.Top * slot.LogicalHeight;
                double w = Math.Max(8.0, link.Bounds.Width * slot.LogicalWidth);
                double h = Math.Max(8.0, link.Bounds.Height * slot.LogicalHeight);

                PdfLinkHitTarget hit = new(link, accent, () => _selDragging || _selSuppressNextLinkTap, HandlePdfLinkActivated)
                {
                    Width = w,
                    Height = h
                };
                Canvas.SetLeft(hit, x);
                Canvas.SetTop(hit, y);
                ctrl.LinkOverlay.Children.Add(hit);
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

            if (link.TargetPageIndex < 0 || link.TargetPageIndex >= _pageSlots.Count)
            {
                return;
            }

            JumpToTargetWithHistory((uint)link.TargetPageIndex, link.TargetNormalizedY, showHighlight: true);
        }

        private void JumpToTargetWithHistory(uint targetPageIndex, float targetNormalizedY, bool showHighlight)
        {
            PdfScrollPosition current = GetCurrentScrollPosition();
            if (current.PageIndex != targetPageIndex || Math.Abs(current.NormalizedY - targetNormalizedY) > 0.08f)
            {
                _jumpBackStack.Push(current);
                _jumpForwardStack.Clear();
                UpdateJumpBackButton();
            }

            ScrollToPosition(targetPageIndex, targetNormalizedY, showHighlight);
        }

        private PdfScrollPosition GetCurrentScrollPosition()
        {
            if (_pageSlots.Count == 0)
            {
                return new PdfScrollPosition(0, 0f);
            }

            uint idx = Math.Min(_currentPageIndex, (uint)_pageSlots.Count - 1);
            PageSlot slot = GetEffectiveSlot(idx);
            double zoom = Math.Max(0.1, _pdfZoom);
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
            if (_pageSlots.Count == 0) return;
            StopAutoScroll();
            targetPageIndex = Math.Min(targetPageIndex, (uint)_pageSlots.Count - 1);
            normalizedY = Math.Clamp(normalizedY, 0f, 0.98f);

            if (_viewMode == PdfViewMode.SinglePage)
            {
                bool pageChanged = targetPageIndex != _currentPageIndex;
                SetCurrentPageIndex(targetPageIndex);
                ApplyCanvasSizeForMode(targetPageIndex);

                PageSlot slot = GetEffectiveSlot(targetPageIndex);
                double targetOffset = normalizedY > 0.01f
                    ? Math.Max(0.0, (slot.TopY + normalizedY * slot.LogicalHeight) * _pdfZoom - 28.0)
                    : 0.0;

                if (showHighlight)
                {
                    _pendingHighlightPage = targetPageIndex;
                    _pendingHighlightNy = normalizedY;
                }

                if (pageChanged)
                {
                    UpdateViewportVirtualization(requestRender: true);
                }
                else if (showHighlight && _realizedPages.TryGetValue(targetPageIndex, out RealizedPageControl? ctrl))
                {
                    TriggerHighlightAnimation(ctrl, slot, normalizedY);
                    _pendingHighlightPage = uint.MaxValue;
                }

                ScrlPdf.ChangeView(null, targetOffset, null, disableAnimation: disableAnimation || pageChanged);
                return;
            }

            PageSlot contSlot = GetEffectiveSlot(targetPageIndex);
            double targetCanvasY = contSlot.TopY + normalizedY * contSlot.LogicalHeight;
            double offset = Math.Max(0.0, targetCanvasY * _pdfZoom - 28.0);

            if (showHighlight)
            {
                if (_realizedPages.TryGetValue(targetPageIndex, out RealizedPageControl? ctrl))
                {
                    TriggerHighlightAnimation(ctrl, contSlot, normalizedY);
                    _pendingHighlightPage = uint.MaxValue;
                }
                else
                {
                    _pendingHighlightPage = targetPageIndex;
                    _pendingHighlightNy = normalizedY;
                }
            }

            SetCurrentPageIndex(targetPageIndex);
            ScrlPdf.ChangeView(null, offset, null, disableAnimation: disableAnimation);
        }

        private static void TriggerHighlightAnimation(RealizedPageControl ctrl, PageSlot slot, float normalizedY)
        {
            ctrl.HighlightStoryboard?.Stop();

            Color accent = ResolveAccentColor();
            ctrl.JumpHighlightBar.Background = new SolidColorBrush(Color.FromArgb(62, accent.R, accent.G, accent.B));
            ctrl.JumpHighlightBar.BorderBrush = new SolidColorBrush(Color.FromArgb(148, accent.R, accent.G, accent.B));

            double barY = Math.Clamp(normalizedY * slot.LogicalHeight - 6.0, 0.0, Math.Max(0.0, slot.LogicalHeight - 30.0));
            ctrl.JumpHighlightBar.Margin = new Thickness(8, barY, 8, 0);
            ctrl.JumpHighlightBar.Opacity = 1.0;

            DoubleAnimation fade = new()
            {
                From = 1.0,
                To = 0.0,
                BeginTime = TimeSpan.FromMilliseconds(350),
                Duration = new Duration(TimeSpan.FromMilliseconds(950)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(fade, ctrl.JumpHighlightBar);
            Storyboard.SetTargetProperty(fade, "Opacity");

            Storyboard sb = new();
            sb.Children.Add(fade);
            ctrl.HighlightStoryboard = sb;
            sb.Begin();
        }

        private void UpdateJumpBackButton()
        {
            if (_jumpBackStack.Count == 0)
            {
                BtnJumpBack.Visibility = Visibility.Collapsed;
                return;
            }

            PdfScrollPosition top = _jumpBackStack.Peek();
            TxtJumpBack.Text = $"Zurück zu S. {top.PageIndex + 1}";
            BtnJumpBack.Visibility = Visibility.Visible;
        }

        private void SetCurrentPageIndex(uint pageIndex)
        {
            if (pageIndex >= (uint)_thumbnailItems.Count) return;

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
                if (oldIdx < (uint)_thumbnailItems.Count)
                {
                    _thumbnailItems[(int)oldIdx].IsCurrentPage = false;
                    UpdateRealizedThumbnailBorder(oldIdx);
                }

                _thumbnailItems[(int)pageIndex].IsCurrentPage = true;
                UpdateRealizedThumbnailBorder(pageIndex);

                _suppressThumbSelectionEvent = true;
                LstThumbnails.SelectedIndex = (int)pageIndex;
                _suppressThumbSelectionEvent = false;

                if (BdrSidebar.Visibility == Visibility.Visible && !_isOutlinesTabActive)
                {
                    LstThumbnails.ScrollIntoView(_thumbnailItems[(int)pageIndex]);
                }
            }
        }

        private void ScheduleMainViewportRender()
        {
            if (_pdfDoc is null || _docCts is null || _docCts.IsCancellationRequested)
            {
                return;
            }

            _mainRenderCts?.Cancel();
            _mainRenderCts?.Dispose();
            _mainRenderCts = CancellationTokenSource.CreateLinkedTokenSource(_docCts.Token);

            CancellationToken ct = _mainRenderCts.Token;
            PdfiumDocument activeDoc = _pdfDoc;
            uint bucket = _activeRasterBucket;

            List<uint> renderOrder = new(_realizedPages.Keys);
            renderOrder.Sort((a, b) =>
            {
                int da = Math.Abs((int)a - (int)_currentPageIndex);
                int db = Math.Abs((int)b - (int)_currentPageIndex);
                return da.CompareTo(db);
            });

            if (_viewMode == PdfViewMode.SinglePage && _currentPageIndex + 1 < (uint)_pageSlots.Count)
            {
                uint nextPage = _currentPageIndex + 1;
                if (!renderOrder.Contains(nextPage))
                {
                    renderOrder.Add(nextPage);
                }
            }

            _ = RunMainRenderQueueAsync(activeDoc, renderOrder, bucket, ct);
        }

        private async Task RunMainRenderQueueAsync(
            PdfiumDocument doc,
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
                        if (_realizedPages.TryGetValue(pageIndex, out RealizedPageControl? ctrlReady))
                        {
                            if (ctrlReady.BoundHighResBucket != bucket)
                            {
                                ctrlReady.HighResImg.Source = existing.Image;
                                ctrlReady.PreviewImg.Source = null;
                                ctrlReady.BoundHighResBucket = bucket;
                            }
                            if (!ctrlReady.LinksBound)
                            {
                                PopulateLinkOverlay(ctrlReady, GetEffectiveSlot(pageIndex), doc.GetPageLinks((int)pageIndex));
                            }
                        }
                        continue;
                    }

                    if (pageIndex >= (uint)_pageSlots.Count) continue;
                    PageSlot slot = _pageSlots[(int)pageIndex];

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

                        if (_realizedPages.TryGetValue(pageIndex, out RealizedPageControl? ctrl))
                        {
                            ctrl.HighResImg.Source = bmp;
                            ctrl.PreviewImg.Source = null;
                            ctrl.BoundHighResBucket = bucket;
                            PopulateLinkOverlay(ctrl, GetEffectiveSlot(pageIndex), links);
                        }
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
                    _pdfDoc == doc &&
                    BdrSidebar.Visibility == Visibility.Visible &&
                    !_isOutlinesTabActive)
                {
                    ScheduleVisibleThumbnailRenders();
                }
            }
        }

        private void ScheduleVisibleThumbnailRenders()
        {
            if (_pdfDoc is null || _docCts is null || _docCts.IsCancellationRequested ||
                BdrSidebar.Visibility != Visibility.Visible || _isOutlinesTabActive)
            {
                return;
            }

            _thumbRenderCts?.Cancel();
            _thumbRenderCts?.Dispose();
            _thumbRenderCts = CancellationTokenSource.CreateLinkedTokenSource(_docCts.Token);

            CancellationToken ct = _thumbRenderCts.Token;
            PdfiumDocument activeDoc = _pdfDoc;

            int first = 0;
            int last = Math.Min(_thumbnailItems.Count - 1, 12);
            if (LstThumbnails.ItemsPanelRoot is ItemsStackPanel panel && panel.FirstVisibleIndex >= 0)
            {
                first = Math.Max(0, panel.FirstVisibleIndex - 2);
                last = Math.Min(_thumbnailItems.Count - 1, panel.LastVisibleIndex + 2);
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
            _ = RunThumbnailRenderQueueAsync(activeDoc, indices, ct);
        }

        private async Task RunThumbnailRenderQueueAsync(PdfiumDocument doc, List<uint> indices, CancellationToken ct)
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

                    if (_thumbCache.ContainsKey(pageIndex) || pageIndex >= (uint)_pageSlots.Count)
                    {
                        continue;
                    }

                    PageSlot slot = _pageSlots[(int)pageIndex];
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

                        if (pageIndex < (uint)_thumbnailItems.Count)
                        {
                            _thumbnailItems[(int)pageIndex].Thumbnail = bmp;
                            UpdateRealizedThumbnailImage(pageIndex, bmp);
                        }

                        if (_realizedPages.TryGetValue(pageIndex, out RealizedPageControl? ctrl) &&
                            ctrl.HighResImg.Source is null)
                        {
                            ctrl.PreviewImg.Source = bmp;
                        }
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
                if (evictIdx < (uint)_thumbnailItems.Count)
                {
                    _thumbnailItems[(int)evictIdx].Thumbnail = null;
                    UpdateRealizedThumbnailImage(evictIdx, null);
                }
            }

            _thumbCache[pageIndex] = image;
            _thumbLru.AddLast(pageIndex);
        }

        private void LstThumbnails_Loaded(object sender, RoutedEventArgs e)
        {
            if (_thumbScrollHooked) return;
            _thumbScrollViewer = FindDescendantScrollViewer(LstThumbnails);
            if (_thumbScrollViewer is not null)
            {
                _thumbScrollHooked = true;
                _thumbScrollViewer.ViewChanged += (_, _) =>
                {
                    _thumbDebounceTimer?.Stop();
                    _thumbDebounceTimer?.Start();
                };
            }
        }

        private void LstThumbnails_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
        {
            if (args.InRecycleQueue)
            {
                if (args.ItemContainer.ContentTemplateRoot is StackPanel recycledRoot &&
                    recycledRoot.Children.Count >= 1 &&
                    recycledRoot.Children[0] is Border recycledFrame &&
                    recycledFrame.Child is Image recycledImg)
                {
                    recycledImg.Source = null;
                }
                return;
            }

            if (args.Item is not PdfThumbnailItem item ||
                args.ItemContainer.ContentTemplateRoot is not StackPanel root ||
                root.Children.Count < 2 ||
                root.Children[0] is not Border frame ||
                frame.Child is not Image img ||
                root.Children[1] is not TextBlock label)
            {
                return;
            }

            frame.Width = item.PreviewWidth;
            frame.Height = item.PreviewHeight;
            label.Text = item.PageNumber.ToString();
            ApplyThumbnailFrameStyle(frame, label, item.IsCurrentPage);

            if (_thumbCache.TryGetValue(item.PageIndex, out WriteableBitmap? cached))
            {
                img.Source = cached;
            }
            else
            {
                img.Source = null;
                _thumbDebounceTimer?.Stop();
                _thumbDebounceTimer?.Start();
            }
        }

        private void UpdateRealizedThumbnailImage(uint pageIndex, ImageSource? imgSource)
        {
            if (LstThumbnails.ContainerFromIndex((int)pageIndex) is ListViewItem lvi &&
                lvi.ContentTemplateRoot is StackPanel root &&
                root.Children.Count >= 1 &&
                root.Children[0] is Border frame &&
                frame.Child is Image img)
            {
                img.Source = imgSource;
            }
        }

        private void UpdateRealizedThumbnailBorder(uint pageIndex)
        {
            if (pageIndex >= (uint)_thumbnailItems.Count) return;
            if (LstThumbnails.ContainerFromIndex((int)pageIndex) is ListViewItem lvi &&
                lvi.ContentTemplateRoot is StackPanel root &&
                root.Children.Count >= 2 &&
                root.Children[0] is Border frame &&
                root.Children[1] is TextBlock label)
            {
                ApplyThumbnailFrameStyle(frame, label, _thumbnailItems[(int)pageIndex].IsCurrentPage);
            }
        }

        private static void ApplyThumbnailFrameStyle(Border frame, TextBlock label, bool isCurrent)
        {
            if (isCurrent)
            {
                frame.BorderBrush = new SolidColorBrush(ResolveAccentColor());
                frame.BorderThickness = new Thickness(2);
                label.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                label.Foreground = GetThemeBrush("TextFillColorPrimaryBrush");
            }
            else
            {
                frame.BorderBrush = GetThemeBrush("CardStrokeColorDefaultBrush");
                frame.BorderThickness = new Thickness(1);
                label.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
                label.Foreground = GetThemeBrush("TextFillColorSecondaryBrush");
            }
        }

        private void LstThumbnails_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (_suppressThumbSelectionEvent) return;
            if (e.ClickedItem is PdfThumbnailItem item)
            {
                ScrollToPosition(item.PageIndex, 0f, showHighlight: false);
            }
        }

        private void LstOutlines_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is PdfOutlineEntry entry &&
                entry.TargetPageIndex >= 0 &&
                entry.TargetPageIndex < _pageSlots.Count)
            {
                JumpToTargetWithHistory((uint)entry.TargetPageIndex, entry.TargetNormalizedY, showHighlight: true);
            }
        }

        private void BtnToggleSidebar_Click(object sender, RoutedEventArgs e)
        {
            _sidebarUserOverride = true;
            _sidebarRequestedOpen = BtnToggleSidebar.IsChecked == true;
            ApplySidebarVisibility();
        }

        private void BtnTabPages_Click(object sender, RoutedEventArgs e)
        {
            _isOutlinesTabActive = false;
            UpdateSidebarTabVisuals();
        }

        private void BtnTabOutlines_Click(object sender, RoutedEventArgs e)
        {
            _isOutlinesTabActive = true;
            UpdateSidebarTabVisuals();
        }

        private void BtnJumpBack_Click(object sender, RoutedEventArgs e) => TryJumpHistoryBack();

        private int FindFirstPageAtOrAfter(double y)
        {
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

        private int FindLastPageAtOrBefore(double y)
        {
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

        private int FindPageContainingY(double y)
        {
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

        private ScrollViewer GetActiveZoomScrollViewer() => _isImageMode ? ScrlImage : ScrlPdf;

        private float GetActiveZoom() => _isImageMode ? _imageZoom : _pdfZoom;

        private void ZoomAtViewportPoint(ScrollViewer sv, float targetZoom, double anchorX, double anchorY)
        {
            bool isPdf = sv == ScrlPdf;
            float oldZoom = Math.Max(0.1f, isPdf ? _pdfZoom : _imageZoom);
            float nextZoom = Math.Clamp(targetZoom, MinZoom, MaxZoom);
            if (Math.Abs(nextZoom - oldZoom) < 0.0001f)
            {
                return;
            }

            double baseW = isPdf ? PdfPagesCanvas.Width : ImageCard.ActualWidth;
            double baseH = isPdf ? PdfPagesCanvas.Height : ImageCard.ActualHeight;

            double viewportW = sv.ViewportWidth > 0 ? sv.ViewportWidth : 800.0;
            double viewportH = sv.ViewportHeight > 0 ? sv.ViewportHeight : 600.0;

            double oldPadX = Math.Max(0.0, (viewportW - baseW * oldZoom) * 0.5);
            double newPadX = Math.Max(0.0, (viewportW - baseW * nextZoom) * 0.5);

            double contentX = (sv.HorizontalOffset + anchorX - oldPadX) / oldZoom;
            double contentY = (sv.VerticalOffset + anchorY) / oldZoom;

            double maxH = Math.Max(0.0, baseW * nextZoom - viewportW);
            double maxV = Math.Max(0.0, baseH * nextZoom - viewportH);

            double nextH = Math.Clamp(contentX * nextZoom + newPadX - anchorX, 0.0, maxH);
            double nextV = Math.Clamp(contentY * nextZoom - anchorY, 0.0, maxV);

            if (isPdf)
            {
                _pdfZoom = nextZoom;
                PdfCanvasScale.ScaleX = nextZoom;
                PdfCanvasScale.ScaleY = nextZoom;
                PdfZoomHost.Width = baseW * nextZoom;
                PdfZoomHost.Height = baseH * nextZoom;
            }
            else
            {
                _imageZoom = nextZoom;
                ImageCanvasScale.ScaleX = nextZoom;
                ImageCanvasScale.ScaleY = nextZoom;
                ImageZoomHost.Width = baseW * nextZoom;
                ImageZoomHost.Height = baseH * nextZoom;
            }

            BtnZoomReset.Content = $"{Math.Round(nextZoom * 100)}%";

            // Update layout immediately so ScrollViewer knows the new ScrollableWidth/Height before ChangeView
            _suppressViewChanged = true;
            sv.UpdateLayout();
            _suppressViewChanged = false;

            sv.ChangeView(nextH, nextV, null, disableAnimation: true);

            if (isPdf && _pdfDoc is not null)
            {
                uint desiredBucket = _pdfZoom >= HighResZoomThreshold ? 2u : 1u;
                if (desiredBucket != _activeRasterBucket)
                {
                    _zoomSettleTimer?.Stop();
                    _zoomSettleTimer?.Start();
                }

                UpdateViewportVirtualization(requestRender: false);
                _renderDebounceTimer?.Stop();
                _renderDebounceTimer?.Start();
            }
        }

        private void ActiveViewer_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
        {
            if (_isAutoScrolling)
            {
                StopAutoScroll();
            }

            ScrollViewer active = GetActiveZoomScrollViewer();
            if (active.Visibility != Visibility.Visible) return;

            bool ctrlDown = InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
                .HasFlag(CoreVirtualKeyStates.Down);
            if (!ctrlDown) return;

            PointerPoint pt = e.GetCurrentPoint(active);
            int delta = pt.Properties.MouseWheelDelta;
            if (delta == 0) return;

            float factor = (float)Math.Pow(1.12, delta / 120.0);
            ZoomAtViewportPoint(active, GetActiveZoom() * factor, pt.Position.X, pt.Position.Y);
            e.Handled = true;
        }

        // ── Browser-style Middle-Click Auto-Scroll ───────────────────────────

        private void ViewportHostGrid_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            if (ScrlPdf.Visibility != Visibility.Visible && ScrlImage.Visibility != Visibility.Visible)
            {
                return;
            }

            PointerPoint pt = e.GetCurrentPoint(ViewportHostGrid);
            if (pt.Properties.IsMiddleButtonPressed)
            {
                e.Handled = true;
                if (_isAutoScrolling)
                {
                    StopAutoScroll();
                }
                else
                {
                    StartAutoScroll(pt.Position);
                }
                return;
            }

            if (_isAutoScrolling)
            {
                StopAutoScroll();
                e.Handled = true;
            }
        }

        private void ViewportHostGrid_PointerMoved(object sender, PointerRoutedEventArgs e)
        {
            if (!_isAutoScrolling)
            {
                return;
            }

            Point pos = e.GetCurrentPoint(ViewportHostGrid).Position;
            _autoScrollCurrentPt = pos;

            if (_middleButtonHeld && !_autoScrollDragged)
            {
                double dx = pos.X - _autoScrollOrigin.X;
                double dy = pos.Y - _autoScrollOrigin.Y;
                if (dx * dx + dy * dy >= 36.0)
                {
                    _autoScrollDragged = true;
                }
            }
        }

        private void ViewportHostGrid_PointerReleased(object sender, PointerRoutedEventArgs e)
        {
            if (!_isAutoScrolling || !_middleButtonHeld)
            {
                return;
            }

            PointerPoint pt = e.GetCurrentPoint(ViewportHostGrid);
            if (pt.Properties.PointerUpdateKind == PointerUpdateKind.MiddleButtonReleased)
            {
                _middleButtonHeld = false;
                if (_autoScrollDragged)
                {
                    StopAutoScroll();
                }
                e.Handled = true;
            }
        }

        private void ViewportHostGrid_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
        {
            if (_middleButtonHeld)
            {
                _middleButtonHeld = false;
            }
        }

        private void StartAutoScroll(Point origin)
        {
            _isAutoScrolling = true;
            _middleButtonHeld = true;
            _autoScrollDragged = false;
            _autoScrollOrigin = origin;
            _autoScrollCurrentPt = origin;
            _autoScrollAccumX = 0.0;
            _autoScrollAccumY = 0.0;

            Canvas.SetLeft(BdrAutoScrollAnchor, origin.X - 15.0);
            Canvas.SetTop(BdrAutoScrollAnchor, origin.Y - 15.0);
            AutoScrollOverlayCanvas.Visibility = Visibility.Visible;

            _autoScrollStopwatch.Restart();
            _lastAutoScrollTicks = _autoScrollStopwatch.ElapsedTicks;

            if (!_autoScrollHooked)
            {
                _autoScrollHooked = true;
                CompositionTarget.Rendering += OnAutoScrollRendering;
            }
        }

        private void StopAutoScroll()
        {
            if (!_isAutoScrolling && !_autoScrollHooked)
            {
                return;
            }

            _isAutoScrolling = false;
            _middleButtonHeld = false;
            _autoScrollDragged = false;
            AutoScrollOverlayCanvas.Visibility = Visibility.Collapsed;
            _autoScrollStopwatch.Stop();

            if (_autoScrollHooked)
            {
                _autoScrollHooked = false;
                CompositionTarget.Rendering -= OnAutoScrollRendering;
            }
        }

        private void OnAutoScrollRendering(object? sender, object e)
        {
            if (!_isAutoScrolling)
            {
                StopAutoScroll();
                return;
            }

            ScrollViewer active = GetActiveZoomScrollViewer();
            if (active.Visibility != Visibility.Visible)
            {
                StopAutoScroll();
                return;
            }

            long nowTicks = _autoScrollStopwatch.ElapsedTicks;
            double dt = Math.Clamp((nowTicks - _lastAutoScrollTicks) / (double)Stopwatch.Frequency, 0.0, 0.05);
            _lastAutoScrollTicks = nowTicks;

            const double deadzone = 12.0;
            double vx = ComputeAutoScrollVelocity(_autoScrollCurrentPt.X - _autoScrollOrigin.X, deadzone);
            double vy = ComputeAutoScrollVelocity(_autoScrollCurrentPt.Y - _autoScrollOrigin.Y, deadzone);

            if (vx == 0.0 && vy == 0.0)
            {
                return;
            }

            _autoScrollAccumX += vx * dt;
            _autoScrollAccumY += vy * dt;

            double moveX = Math.Truncate(_autoScrollAccumX);
            double moveY = Math.Truncate(_autoScrollAccumY);
            if (moveX == 0.0 && moveY == 0.0)
            {
                return;
            }

            _autoScrollAccumX -= moveX;
            _autoScrollAccumY -= moveY;

            double? nextH = active.ScrollableWidth > 0 && moveX != 0.0
                ? Math.Clamp(active.HorizontalOffset + moveX, 0.0, active.ScrollableWidth)
                : null;
            double? nextV = active.ScrollableHeight > 0 && moveY != 0.0
                ? Math.Clamp(active.VerticalOffset + moveY, 0.0, active.ScrollableHeight)
                : null;

            if (nextH.HasValue || nextV.HasValue)
            {
                active.ChangeView(nextH, nextV, null, disableAnimation: true);
            }
        }

        private static double ComputeAutoScrollVelocity(double delta, double deadzone)
        {
            double abs = Math.Abs(delta);
            if (abs <= deadzone)
            {
                return 0.0;
            }

            double excess = abs - deadzone;
            double speed = Math.Min(9000.0, excess * 4.5 + excess * excess * 0.14);
            return delta < 0.0 ? -speed : speed;
        }

        // ── Native PDFium Text Selection & Copy ──────────────────────────────

        private void PdfPagesCanvas_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            if (_pdfDoc is null || _isAutoScrolling)
            {
                return;
            }

            PointerPoint pt = e.GetCurrentPoint(PdfPagesCanvas);
            if (!pt.Properties.IsLeftButtonPressed)
            {
                return;
            }

            _selSuppressNextLinkTap = false;
            ScrlPdf.Focus(FocusState.Pointer);

            Point canvasPt = pt.Position;
            long now = Environment.TickCount64;
            bool isDoubleClick = now - _lastLeftClickTick < 420 &&
                                 Math.Abs(canvasPt.X - _lastLeftClickCanvasPt.X) < 6.0 &&
                                 Math.Abs(canvasPt.Y - _lastLeftClickCanvasPt.Y) < 6.0;
            _lastLeftClickTick = now;
            _lastLeftClickCanvasPt = canvasPt;

            if (!ResolvePageAndNormalizedPoint(canvasPt, out uint pageIdx, out float nx, out float ny, out bool insidePage) ||
                !insidePage)
            {
                _selPointerDown = false;
                _selDragging = false;
                ClearTextSelection();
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
                ClearTextSelection();
            }
        }

        private void PdfPagesCanvas_PointerMoved(object sender, PointerRoutedEventArgs e)
        {
            if (_pdfDoc is null || _isAutoScrolling)
            {
                return;
            }

            Point canvasPt = e.GetCurrentPoint(PdfPagesCanvas).Position;

            if (!_selPointerDown)
            {
                if (ResolvePageAndNormalizedPoint(canvasPt, out uint hoverPage, out float hnx, out float hny, out bool inside))
                {
                    if (_realizedPages.TryGetValue(hoverPage, out RealizedPageControl? hoverCtrl))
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
                PdfPagesCanvas.CapturePointer(e.Pointer);
            }

            if (ResolvePageAndNormalizedPoint(canvasPt, out uint targetPage, out float tnx, out float tny, out _))
            {
                int targetChar;
                if (!_pdfDoc.TryGetCharIndexAtNormalizedPoint((int)targetPage, tnx, tny, 24.0, out targetChar))
                {
                    int total = _pdfDoc.GetPageCharCount((int)targetPage);
                    targetChar = total > 0 ? (tny > 0.5f ? total - 1 : 0) : 0;
                }

                UpdateDragSelection(_selAnchorPage, _selAnchorChar, targetPage, targetChar);
            }

            double vpY = e.GetCurrentPoint(ScrlPdf).Position.Y;
            if (vpY < 28.0 && ScrlPdf.VerticalOffset > 0.0)
            {
                ScrlPdf.ChangeView(null, Math.Max(0.0, ScrlPdf.VerticalOffset - 16.0), null, disableAnimation: true);
            }
            else if (ScrlPdf.ViewportHeight > 0 && vpY > ScrlPdf.ViewportHeight - 28.0 && ScrlPdf.VerticalOffset < ScrlPdf.ScrollableHeight)
            {
                ScrlPdf.ChangeView(null, Math.Min(ScrlPdf.ScrollableHeight, ScrlPdf.VerticalOffset + 16.0), null, disableAnimation: true);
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
            PdfPagesCanvas.ReleasePointerCapture(e.Pointer);

            if (!wasDragging)
            {
                ClearTextSelection();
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

        private bool ResolvePageAndNormalizedPoint(
            Point canvasPt,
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

            if (_viewMode == PdfViewMode.SinglePage)
            {
                pageIndex = Math.Min(_currentPageIndex, (uint)_pageSlots.Count - 1);
                PageSlot slot = GetEffectiveSlot(pageIndex);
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

        private void SetSinglePageSelection(uint pageIndex, int startChar, int charCount)
        {
            if (_pdfDoc is null || charCount <= 0)
            {
                ClearTextSelection();
                return;
            }

            _pageSelections.Clear();
            List<PdfNormalizedRect> rects = _pdfDoc.GetSelectionRects((int)pageIndex, startChar, charCount);
            if (rects.Count > 0)
            {
                _pageSelections[pageIndex] = (startChar, charCount, rects);
            }

            RefreshAllRealizedSelectionOverlays();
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

            RefreshAllRealizedSelectionOverlays();
        }

        private void ClearTextSelection()
        {
            if (_pageSelections.Count == 0)
            {
                return;
            }

            _pageSelections.Clear();
            foreach (RealizedPageControl ctrl in _realizedPages.Values)
            {
                ctrl.SelectionOverlay.Children.Clear();
            }
        }

        private void RefreshAllRealizedSelectionOverlays()
        {
            foreach (RealizedPageControl ctrl in _realizedPages.Values)
            {
                if (ctrl.BoundPageIndex < (uint)_pageSlots.Count)
                {
                    ApplySelectionOverlayToControl(ctrl, GetEffectiveSlot(ctrl.BoundPageIndex));
                }
            }
        }

        private void ApplySelectionOverlayToControl(RealizedPageControl ctrl, PageSlot slot)
        {
            ctrl.SelectionOverlay.Children.Clear();
            if (!_pageSelections.TryGetValue(slot.PageIndex, out var sel) || sel.Rects.Count == 0)
            {
                return;
            }

            Color accent = ResolveAccentColor();
            SolidColorBrush fill = new(Color.FromArgb(84, accent.R, accent.G, accent.B));

            foreach (PdfNormalizedRect r in sel.Rects)
            {
                Border box = new()
                {
                    Background = fill,
                    CornerRadius = new CornerRadius(1.5),
                    Width = Math.Max(2.0, r.Width * slot.LogicalWidth),
                    Height = Math.Max(2.0, r.Height * slot.LogicalHeight),
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(box, r.Left * slot.LogicalWidth);
                Canvas.SetTop(box, r.Top * slot.LogicalHeight);
                ctrl.SelectionOverlay.Children.Add(box);
            }
        }

        private async Task CopySelectedTextToClipboardAsync(bool deferForFlyoutClose)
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

        private void CopyAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
        {
            if (Visibility != Visibility.Visible || _pdfDoc is null || !HasTextSelection)
            {
                return;
            }

            if (TxtPageInput.FocusState != FocusState.Unfocused)
            {
                return;
            }

            args.Handled = true;
            _ = CopySelectedTextToClipboardAsync(deferForFlyoutClose: false);
        }

        private void ScrlPdf_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
        {
            if (_pdfDoc is null) return;

            if (_isAutoScrolling)
            {
                StopAutoScroll();
                args.Handled = true;
                return;
            }

            MenuFlyout menu = new();

            MenuFlyoutItem copyItem = new()
            {
                Text = "Kopieren",
                Icon = UiFactory.CreateFontIcon("\uE8C8", 14),
                IsEnabled = HasTextSelection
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
                int total = _pdfDoc.GetPageCharCount((int)_currentPageIndex);
                if (total > 0)
                {
                    SetSinglePageSelection(_currentPageIndex, 0, total);
                }
            };
            menu.Items.Add(selectAllItem);

            if (HasTextSelection)
            {
                MenuFlyoutItem clearItem = new()
                {
                    Text = "Auswahl aufheben",
                    Icon = UiFactory.CreateFontIcon("\uE711", 14)
                };
                clearItem.Click += (_, _) => ClearTextSelection();
                menu.Items.Add(clearItem);
            }

            if (args.TryGetPosition(ScrlPdf, out Point pt))
            {
                menu.ShowAt(ScrlPdf, new FlyoutShowOptions { Position = pt });
            }
            else
            {
                menu.ShowAt(ScrlPdf);
            }

            args.Handled = true;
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
                AdjustZoom(0.25f);
                return;
            }
            if (ctrlDown && (int)e.Key == 189) // OEM Minus
            {
                e.Handled = true;
                AdjustZoom(-0.25f);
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
            if (_isAutoScrolling)
            {
                StopAutoScroll();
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
            if (Visibility != Visibility.Visible || (_pdfDoc is null && !_isImageMode)) return;
            args.Handled = true;
            AdjustZoom(0.25f);
        }

        private void ZoomOutAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
        {
            if (Visibility != Visibility.Visible || (_pdfDoc is null && !_isImageMode)) return;
            args.Handled = true;
            AdjustZoom(-0.25f);
        }

        private void ZoomResetAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
        {
            if (Visibility != Visibility.Visible || (_pdfDoc is null && !_isImageMode)) return;
            args.Handled = true;
            ScrollViewer active = GetActiveZoomScrollViewer();
            ZoomAtViewportPoint(active, 1.0f, active.ViewportWidth * 0.5, active.ViewportHeight * 0.5);
        }

        private void AdjustZoom(float delta)
        {
            ScrollViewer active = GetActiveZoomScrollViewer();
            ZoomAtViewportPoint(active, GetActiveZoom() + delta, active.ViewportWidth * 0.5, active.ViewportHeight * 0.5);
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

        private void BtnZoomIn_Click(object sender, RoutedEventArgs e) => AdjustZoom(0.25f);
        private void BtnZoomOut_Click(object sender, RoutedEventArgs e) => AdjustZoom(-0.25f);

        private void BtnZoomReset_Click(object sender, RoutedEventArgs e)
        {
            ScrollViewer active = GetActiveZoomScrollViewer();
            ZoomAtViewportPoint(active, 1.0f, active.ViewportWidth * 0.5, active.ViewportHeight * 0.5);
        }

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

        private static Color ResolveAccentColor()
        {
            if (Application.Current?.Resources is ResourceDictionary dict)
            {
                if (dict.TryGetValue("SystemAccentColor", out object accentObj) && accentObj is Color c)
                {
                    return c;
                }
                if (dict.TryGetValue("AccentFillColorDefaultBrush", out object brushObj) && brushObj is SolidColorBrush sb)
                {
                    return sb.Color;
                }
            }
            return Color.FromArgb(255, 0, 120, 212);
        }

        private static Brush? GetThemeBrush(string key)
        {
            if (Application.Current?.Resources is ResourceDictionary dict &&
                dict.TryGetValue(key, out object val) &&
                val is Brush brush)
            {
                return brush;
            }
            return null;
        }

        private static ScrollViewer? FindDescendantScrollViewer(DependencyObject root)
        {
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                if (child is ScrollViewer sv) return sv;
                ScrollViewer? nested = FindDescendantScrollViewer(child);
                if (nested is not null) return nested;
            }
            return null;
        }
    }
}
