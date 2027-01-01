using System;
using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI.Core;

namespace StudyCompanion.Views.Pdf
{
    internal sealed class ViewportInteractionController
    {
        private const float MinZoom = 0.5f;
        private const float MaxZoom = 4.0f;

        private readonly Grid _viewportHostGrid;
        private readonly ScrollViewer _scrlPdf;
        private readonly Canvas _pdfZoomHost;
        private readonly Canvas _pdfPagesCanvas;
        private readonly ScaleTransform _pdfCanvasScale;
        private readonly ScrollViewer _scrlImage;
        private readonly Canvas _imageZoomHost;
        private readonly Border _imageCard;
        private readonly ScaleTransform _imageCanvasScale;
        private readonly Button _btnZoomReset;
        private readonly Canvas _autoScrollOverlayCanvas;
        private readonly Border _bdrAutoScrollAnchor;
        private readonly DispatcherQueueTimer? _zoomSettleTimer;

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

        public float PdfZoom { get; private set; } = 1.0f;
        public float ImageZoom { get; private set; } = 1.0f;
        public bool IsImageMode { get; set; }
        public bool IsAutoScrolling => _isAutoScrolling;
        public bool SuppressPdfViewChanged { get; private set; }

        public ScrollViewer ActiveZoomScrollViewer => IsImageMode ? _scrlImage : _scrlPdf;
        public float ActiveZoom => IsImageMode ? ImageZoom : PdfZoom;

        public event Action? PdfZoomChanged;
        public event Action? PdfZoomSettled;

        public ViewportInteractionController(
            DispatcherQueue? dispatcherQueue,
            Grid viewportHostGrid,
            ScrollViewer scrlPdf,
            Canvas pdfZoomHost,
            Canvas pdfPagesCanvas,
            ScaleTransform pdfCanvasScale,
            ScrollViewer scrlImage,
            Canvas imageZoomHost,
            Border imageCard,
            ScaleTransform imageCanvasScale,
            Button btnZoomReset,
            Canvas autoScrollOverlayCanvas,
            Border bdrAutoScrollAnchor)
        {
            _viewportHostGrid = viewportHostGrid;
            _scrlPdf = scrlPdf;
            _pdfZoomHost = pdfZoomHost;
            _pdfPagesCanvas = pdfPagesCanvas;
            _pdfCanvasScale = pdfCanvasScale;
            _scrlImage = scrlImage;
            _imageZoomHost = imageZoomHost;
            _imageCard = imageCard;
            _imageCanvasScale = imageCanvasScale;
            _btnZoomReset = btnZoomReset;
            _autoScrollOverlayCanvas = autoScrollOverlayCanvas;
            _bdrAutoScrollAnchor = bdrAutoScrollAnchor;

            _scrlPdf.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(ActiveViewer_PointerWheelChanged), handledEventsToo: true);
            _scrlImage.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(ActiveViewer_PointerWheelChanged), handledEventsToo: true);

            _viewportHostGrid.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(ViewportHostGrid_PointerPressed), handledEventsToo: true);
            _viewportHostGrid.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(ViewportHostGrid_PointerMoved), handledEventsToo: true);
            _viewportHostGrid.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(ViewportHostGrid_PointerReleased), handledEventsToo: true);
            _viewportHostGrid.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(ViewportHostGrid_PointerCaptureLost), handledEventsToo: true);

            if (dispatcherQueue is not null)
            {
                _zoomSettleTimer = dispatcherQueue.CreateTimer();
                _zoomSettleTimer.Interval = TimeSpan.FromMilliseconds(180);
                _zoomSettleTimer.IsRepeating = false;
                _zoomSettleTimer.Tick += (_, _) => PdfZoomSettled?.Invoke();
            }
        }

        public void ApplyPdfCanvasSize(double baseW, double baseH)
        {
            _pdfPagesCanvas.Width = baseW;
            _pdfPagesCanvas.Height = baseH;
            _pdfZoomHost.Width = baseW * PdfZoom;
            _pdfZoomHost.Height = baseH * PdfZoom;
        }

        public void UpdateImageHostSize(Size cardSize)
        {
            _imageZoomHost.Width = cardSize.Width * ImageZoom;
            _imageZoomHost.Height = cardSize.Height * ImageZoom;
        }

        public void ResetPdfZoom()
        {
            _zoomSettleTimer?.Stop();
            PdfZoom = 1.0f;
            _pdfCanvasScale.ScaleX = 1.0;
            _pdfCanvasScale.ScaleY = 1.0;
            _pdfZoomHost.Width = 0;
            _pdfZoomHost.Height = 0;
        }

        public void InitializePdfView()
        {
            IsImageMode = false;
            PdfZoom = 1.0f;
            _pdfCanvasScale.ScaleX = 1.0;
            _pdfCanvasScale.ScaleY = 1.0;
            _btnZoomReset.Content = "100%";
        }

        public void InitializeImageView()
        {
            IsImageMode = true;
            ImageZoom = 1.0f;
            _imageCanvasScale.ScaleX = 1.0;
            _imageCanvasScale.ScaleY = 1.0;
            _btnZoomReset.Content = "100%";
        }

        public void ResetImageView()
        {
            ImageZoom = 1.0f;
            _imageCanvasScale.ScaleX = 1.0;
            _imageCanvasScale.ScaleY = 1.0;
            _imageZoomHost.Width = double.NaN;
            _imageZoomHost.Height = double.NaN;
            IsImageMode = false;
        }

        public void ScheduleZoomSettle()
        {
            _zoomSettleTimer?.Stop();
            _zoomSettleTimer?.Start();
        }

        public void StopZoomSettleTimer()
        {
            _zoomSettleTimer?.Stop();
        }

        public void AdjustZoom(float delta)
        {
            ScrollViewer active = ActiveZoomScrollViewer;
            ZoomAtViewportPoint(active, ActiveZoom + delta, active.ViewportWidth * 0.5, active.ViewportHeight * 0.5);
        }

        public void ResetActiveZoom()
        {
            ScrollViewer active = ActiveZoomScrollViewer;
            ZoomAtViewportPoint(active, 1.0f, active.ViewportWidth * 0.5, active.ViewportHeight * 0.5);
        }

        public void ZoomAtViewportPoint(ScrollViewer sv, float targetZoom, double anchorX, double anchorY)
        {
            bool isPdf = sv == _scrlPdf;
            float oldZoom = Math.Max(0.1f, isPdf ? PdfZoom : ImageZoom);
            float nextZoom = Math.Clamp(targetZoom, MinZoom, MaxZoom);
            if (Math.Abs(nextZoom - oldZoom) < 0.0001f)
            {
                return;
            }

            double baseW = isPdf ? _pdfPagesCanvas.Width : _imageCard.ActualWidth;
            double baseH = isPdf ? _pdfPagesCanvas.Height : _imageCard.ActualHeight;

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
                PdfZoom = nextZoom;
                _pdfCanvasScale.ScaleX = nextZoom;
                _pdfCanvasScale.ScaleY = nextZoom;
                _pdfZoomHost.Width = baseW * nextZoom;
                _pdfZoomHost.Height = baseH * nextZoom;
            }
            else
            {
                ImageZoom = nextZoom;
                _imageCanvasScale.ScaleX = nextZoom;
                _imageCanvasScale.ScaleY = nextZoom;
                _imageZoomHost.Width = baseW * nextZoom;
                _imageZoomHost.Height = baseH * nextZoom;
            }

            _btnZoomReset.Content = $"{Math.Round(nextZoom * 100)}%";

            // Update layout immediately so ScrollViewer knows the new ScrollableWidth/Height before ChangeView
            SuppressPdfViewChanged = true;
            sv.UpdateLayout();
            SuppressPdfViewChanged = false;

            sv.ChangeView(nextH, nextV, null, disableAnimation: true);

            if (isPdf)
            {
                PdfZoomChanged?.Invoke();
            }
        }

        private void ActiveViewer_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
        {
            if (_isAutoScrolling)
            {
                StopAutoScroll();
            }

            ScrollViewer active = ActiveZoomScrollViewer;
            if (active.Visibility != Visibility.Visible) return;

            bool ctrlDown = InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
                .HasFlag(CoreVirtualKeyStates.Down);
            if (!ctrlDown) return;

            PointerPoint pt = e.GetCurrentPoint(active);
            int delta = pt.Properties.MouseWheelDelta;
            if (delta == 0) return;

            float factor = (float)Math.Pow(1.12, delta / 120.0);
            ZoomAtViewportPoint(active, ActiveZoom * factor, pt.Position.X, pt.Position.Y);
            e.Handled = true;
        }

        private void ViewportHostGrid_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            if (_scrlPdf.Visibility != Visibility.Visible && _scrlImage.Visibility != Visibility.Visible)
            {
                return;
            }

            PointerPoint pt = e.GetCurrentPoint(_viewportHostGrid);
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

            Point pos = e.GetCurrentPoint(_viewportHostGrid).Position;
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

            PointerPoint pt = e.GetCurrentPoint(_viewportHostGrid);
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

            Canvas.SetLeft(_bdrAutoScrollAnchor, origin.X - 15.0);
            Canvas.SetTop(_bdrAutoScrollAnchor, origin.Y - 15.0);
            _autoScrollOverlayCanvas.Visibility = Visibility.Visible;

            _autoScrollStopwatch.Restart();
            _lastAutoScrollTicks = _autoScrollStopwatch.ElapsedTicks;

            if (!_autoScrollHooked)
            {
                _autoScrollHooked = true;
                CompositionTarget.Rendering += OnAutoScrollRendering;
            }
        }

        public void StopAutoScroll()
        {
            if (!_isAutoScrolling && !_autoScrollHooked)
            {
                return;
            }

            _isAutoScrolling = false;
            _middleButtonHeld = false;
            _autoScrollDragged = false;
            _autoScrollOverlayCanvas.Visibility = Visibility.Collapsed;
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

            ScrollViewer active = ActiveZoomScrollViewer;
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
    }
}

