using System;
using System.Collections.Generic;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using StudyCompanion.Helpers;
using StudyCompanion.Helpers.Pdf;
using StudyCompanion.Models;

namespace StudyCompanion.Views.Pdf
{
    internal sealed class PdfSidebarController
    {
        private const double SidebarAutoOpenWidth = 760.0;

        private readonly Border _bdrSidebar;
        private readonly ToggleButton _btnToggleSidebar;
        private readonly Grid _pnlSidebarTabs;
        private readonly Button _btnTabPages;
        private readonly Button _btnTabOutlines;
        private readonly ListView _lstThumbnails;
        private readonly ListView _lstOutlines;
        private readonly PdfRenderPipeline _renderPipeline;
        private readonly DispatcherQueueTimer? _thumbDebounceTimer;

        private readonly List<PdfThumbnailItem> _thumbnailItems = new();
        private ScrollViewer? _thumbScrollViewer;
        private bool _thumbScrollHooked;
        private bool _sidebarUserOverride;
        private bool _sidebarRequestedOpen;
        private bool _isOutlinesTabActive;
        private bool _suppressThumbSelectionEvent;

        public int PageCount => _thumbnailItems.Count;
        public bool HasUserOverride => _sidebarUserOverride;
        public bool IsThumbnailsVisible => _bdrSidebar.Visibility == Visibility.Visible && !_isOutlinesTabActive;

        public event Action<uint>? PageSelected;
        public event Action<uint, float>? OutlineSelected;

        public PdfSidebarController(
            DispatcherQueue? dispatcherQueue,
            Border bdrSidebar,
            ToggleButton btnToggleSidebar,
            Grid pnlSidebarTabs,
            Button btnTabPages,
            Button btnTabOutlines,
            ListView lstThumbnails,
            ListView lstOutlines,
            PdfRenderPipeline renderPipeline)
        {
            _bdrSidebar = bdrSidebar;
            _btnToggleSidebar = btnToggleSidebar;
            _pnlSidebarTabs = pnlSidebarTabs;
            _btnTabPages = btnTabPages;
            _btnTabOutlines = btnTabOutlines;
            _lstThumbnails = lstThumbnails;
            _lstOutlines = lstOutlines;
            _renderPipeline = renderPipeline;

            if (dispatcherQueue is not null)
            {
                _thumbDebounceTimer = dispatcherQueue.CreateTimer();
                _thumbDebounceTimer.Interval = TimeSpan.FromMilliseconds(60);
                _thumbDebounceTimer.IsRepeating = false;
                _thumbDebounceTimer.Tick += (_, _) => ScheduleVisibleThumbnails();
            }

            _lstThumbnails.Loaded += LstThumbnails_Loaded;
        }

        public void BindDocument(PdfiumDocument doc, List<PdfThumbnailItem> thumbnails)
        {
            _thumbnailItems.Clear();
            _thumbnailItems.AddRange(thumbnails);

            _sidebarUserOverride = false;
            _sidebarRequestedOpen = doc.PageCount > 1;
            _isOutlinesTabActive = false;

            _suppressThumbSelectionEvent = true;
            _lstThumbnails.ItemsSource = _thumbnailItems;
            if (_thumbnailItems.Count > 0)
            {
                _lstThumbnails.SelectedIndex = 0;
            }
            _suppressThumbSelectionEvent = false;

            if (doc.Outlines.Count > 0)
            {
                _lstOutlines.ItemsSource = doc.Outlines;
                _pnlSidebarTabs.Visibility = Visibility.Visible;
                UpdateSidebarTabVisuals();
            }
            else
            {
                _lstOutlines.ItemsSource = null;
                _pnlSidebarTabs.Visibility = Visibility.Collapsed;
                _lstOutlines.Visibility = Visibility.Collapsed;
                _lstThumbnails.Visibility = Visibility.Visible;
            }
        }

        public void StopTimer()
        {
            _thumbDebounceTimer?.Stop();
        }

        public void Reset()
        {
            _thumbDebounceTimer?.Stop();

            foreach (PdfThumbnailItem item in _thumbnailItems)
            {
                item.Thumbnail = null;
            }
            _thumbnailItems.Clear();
            _lstThumbnails.ItemsSource = null;
            _lstOutlines.ItemsSource = null;

            _isOutlinesTabActive = false;
            _pnlSidebarTabs.Visibility = Visibility.Collapsed;
            _lstOutlines.Visibility = Visibility.Collapsed;
            _lstThumbnails.Visibility = Visibility.Visible;
            _bdrSidebar.Visibility = Visibility.Collapsed;
            _btnToggleSidebar.Visibility = Visibility.Collapsed;
            _btnToggleSidebar.IsChecked = false;
        }

        public void ApplyVisibility(double hostActualWidth, bool hasValidPdf, bool forceAuto = false)
        {
            if (!hasValidPdf)
            {
                _bdrSidebar.Visibility = Visibility.Collapsed;
                _btnToggleSidebar.Visibility = Visibility.Collapsed;
                return;
            }

            _btnToggleSidebar.Visibility = Visibility.Visible;

            bool shouldShow;
            if (_sidebarUserOverride && !forceAuto)
            {
                shouldShow = _sidebarRequestedOpen;
            }
            else if (hostActualWidth > 0 && hostActualWidth < SidebarAutoOpenWidth)
            {
                shouldShow = false;
            }
            else
            {
                shouldShow = _sidebarRequestedOpen;
            }

            _bdrSidebar.Visibility = shouldShow ? Visibility.Visible : Visibility.Collapsed;
            _btnToggleSidebar.IsChecked = shouldShow;

            if (shouldShow && !_isOutlinesTabActive)
            {
                _thumbDebounceTimer?.Stop();
                _thumbDebounceTimer?.Start();
            }
        }

        public void OnToggleClicked(double hostActualWidth, bool hasValidPdf)
        {
            _sidebarUserOverride = true;
            _sidebarRequestedOpen = _btnToggleSidebar.IsChecked == true;
            ApplyVisibility(hostActualWidth, hasValidPdf);
        }

        public void SwitchToPagesTab()
        {
            _isOutlinesTabActive = false;
            UpdateSidebarTabVisuals();
        }

        public void SwitchToOutlinesTab()
        {
            _isOutlinesTabActive = true;
            UpdateSidebarTabVisuals();
        }

        public void UpdateCurrentPage(uint oldIdx, uint newIdx)
        {
            if (newIdx >= (uint)_thumbnailItems.Count) return;

            if (oldIdx < (uint)_thumbnailItems.Count)
            {
                _thumbnailItems[(int)oldIdx].IsCurrentPage = false;
                UpdateRealizedThumbnailBorder(oldIdx);
            }

            _thumbnailItems[(int)newIdx].IsCurrentPage = true;
            UpdateRealizedThumbnailBorder(newIdx);

            _suppressThumbSelectionEvent = true;
            _lstThumbnails.SelectedIndex = (int)newIdx;
            _suppressThumbSelectionEvent = false;

            if (IsThumbnailsVisible)
            {
                _lstThumbnails.ScrollIntoView(_thumbnailItems[(int)newIdx]);
            }
        }

        public void HandleContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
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

            if (_renderPipeline.TryGetThumbnail(item.PageIndex, touchLru: false, out WriteableBitmap? cached) &&
                cached is not null)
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

        public void HandleThumbnailItemClick(ItemClickEventArgs e)
        {
            if (_suppressThumbSelectionEvent) return;
            if (e.ClickedItem is PdfThumbnailItem item)
            {
                PageSelected?.Invoke(item.PageIndex);
            }
        }

        public void HandleOutlineItemClick(ItemClickEventArgs e, int totalPageSlots)
        {
            if (e.ClickedItem is PdfOutlineEntry entry &&
                entry.TargetPageIndex >= 0 &&
                entry.TargetPageIndex < totalPageSlots)
            {
                OutlineSelected?.Invoke((uint)entry.TargetPageIndex, entry.TargetNormalizedY);
            }
        }

        public void OnThumbnailRendered(uint pageIndex, WriteableBitmap bmp)
        {
            if (pageIndex < (uint)_thumbnailItems.Count)
            {
                _thumbnailItems[(int)pageIndex].Thumbnail = bmp;
                UpdateRealizedThumbnailImage(pageIndex, bmp);
            }
        }

        public void OnThumbnailEvicted(uint pageIndex)
        {
            if (pageIndex < (uint)_thumbnailItems.Count)
            {
                _thumbnailItems[(int)pageIndex].Thumbnail = null;
                UpdateRealizedThumbnailImage(pageIndex, null);
            }
        }

        public void ScheduleVisibleThumbnails()
        {
            if (!IsThumbnailsVisible || _thumbnailItems.Count == 0)
            {
                return;
            }

            int first = 0;
            int last = Math.Min(_thumbnailItems.Count - 1, 12);
            if (_lstThumbnails.ItemsPanelRoot is ItemsStackPanel panel && panel.FirstVisibleIndex >= 0)
            {
                first = Math.Max(0, panel.FirstVisibleIndex - 2);
                last = Math.Min(_thumbnailItems.Count - 1, panel.LastVisibleIndex + 2);
            }

            _renderPipeline.ScheduleThumbnailRenders(first, last);
        }

        private void UpdateSidebarTabVisuals()
        {
            Style? accentStyle = UiFactory.GetStyle("AccentButtonStyle");
            Style? subtleStyle = UiFactory.GetStyle("SubtleButtonStyle");

            _btnTabPages.Style = !_isOutlinesTabActive ? accentStyle : subtleStyle;
            _btnTabOutlines.Style = _isOutlinesTabActive ? accentStyle : subtleStyle;
            _lstThumbnails.Visibility = !_isOutlinesTabActive ? Visibility.Visible : Visibility.Collapsed;
            _lstOutlines.Visibility = _isOutlinesTabActive ? Visibility.Visible : Visibility.Collapsed;

            if (!_isOutlinesTabActive)
            {
                ScheduleVisibleThumbnails();
            }
        }

        private void LstThumbnails_Loaded(object sender, RoutedEventArgs e)
        {
            if (_thumbScrollHooked) return;
            _thumbScrollViewer = UiFactory.FindDescendantScrollViewer(_lstThumbnails);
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

        private void UpdateRealizedThumbnailImage(uint pageIndex, ImageSource? imgSource)
        {
            if (_lstThumbnails.ContainerFromIndex((int)pageIndex) is ListViewItem lvi &&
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
            if (_lstThumbnails.ContainerFromIndex((int)pageIndex) is ListViewItem lvi &&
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
                frame.BorderBrush = new SolidColorBrush(UiFactory.ResolveAccentColor());
                frame.BorderThickness = new Thickness(2);
                label.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                label.Foreground = UiFactory.GetThemeBrush("TextFillColorPrimaryBrush");
            }
            else
            {
                frame.BorderBrush = UiFactory.GetThemeBrush("CardStrokeColorDefaultBrush");
                frame.BorderThickness = new Thickness(1);
                label.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
                label.Foreground = UiFactory.GetThemeBrush("TextFillColorSecondaryBrush");
            }
        }
    }
}

