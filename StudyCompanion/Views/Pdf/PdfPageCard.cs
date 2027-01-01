using System;
using System.Collections.Generic;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using StudyCompanion.Helpers;
using StudyCompanion.Models;
using Windows.UI;

namespace StudyCompanion.Views.Pdf
{
    // Derived Grid so we can switch between Arrow and IBeam cursor over PDF text.
    internal sealed partial class PdfPageSurfaceGrid : Grid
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

    // Border is sealed in WinUI 3; derive from Grid so ProtectedCursor can be set.
    internal sealed partial class PdfLinkHitTarget : Grid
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

    internal sealed class PdfPageCard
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

        public PdfPageCard()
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

        public void BindSlotGeometry(PageSlot slot)
        {
            BoundPageIndex = slot.PageIndex;
            BoundHighResBucket = 0;
            LinksBound = false;

            RootCard.Width = slot.LogicalWidth;
            RootCard.Height = slot.LogicalHeight;
            PageGrid.Width = slot.LogicalWidth;
            PageGrid.Height = slot.LogicalHeight;
            SelectionOverlay.Width = slot.LogicalWidth;
            SelectionOverlay.Height = slot.LogicalHeight;
            LinkOverlay.Width = slot.LogicalWidth;
            LinkOverlay.Height = slot.LogicalHeight;

            Canvas.SetLeft(RootCard, slot.LeftX);
            Canvas.SetTop(RootCard, slot.TopY);
        }

        public void SetHighResImage(WriteableBitmap image, uint bucket)
        {
            HighResImg.Source = image;
            PreviewImg.Source = null;
            BoundHighResBucket = bucket;
        }

        public void SetPreviewFallback(WriteableBitmap? thumb)
        {
            HighResImg.Source = null;
            BoundHighResBucket = 0;
            PreviewImg.Source = thumb;
        }

        public void PopulateLinkOverlay(
            PageSlot slot,
            IReadOnlyList<PdfPageLink> links,
            Func<bool> suppressClick,
            Action<PdfPageLink> onActivated)
        {
            LinkOverlay.Children.Clear();
            LinksBound = true;

            if (links.Count == 0)
            {
                return;
            }

            Color accent = UiFactory.ResolveAccentColor();
            foreach (PdfPageLink link in links)
            {
                double x = link.Bounds.Left * slot.LogicalWidth;
                double y = link.Bounds.Top * slot.LogicalHeight;
                double w = Math.Max(8.0, link.Bounds.Width * slot.LogicalWidth);
                double h = Math.Max(8.0, link.Bounds.Height * slot.LogicalHeight);

                PdfLinkHitTarget hit = new(link, accent, suppressClick, onActivated)
                {
                    Width = w,
                    Height = h
                };
                Canvas.SetLeft(hit, x);
                Canvas.SetTop(hit, y);
                LinkOverlay.Children.Add(hit);
            }
        }

        public void ApplySelectionOverlay(PageSlot slot, IReadOnlyList<PdfNormalizedRect>? rects)
        {
            SelectionOverlay.Children.Clear();
            if (rects is null || rects.Count == 0)
            {
                return;
            }

            Color accent = UiFactory.ResolveAccentColor();
            SolidColorBrush fill = new(Color.FromArgb(84, accent.R, accent.G, accent.B));

            foreach (PdfNormalizedRect r in rects)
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
                SelectionOverlay.Children.Add(box);
            }
        }

        public void TriggerHighlightAnimation(PageSlot slot, float normalizedY)
        {
            HighlightStoryboard?.Stop();

            Color accent = UiFactory.ResolveAccentColor();
            JumpHighlightBar.Background = new SolidColorBrush(Color.FromArgb(62, accent.R, accent.G, accent.B));
            JumpHighlightBar.BorderBrush = new SolidColorBrush(Color.FromArgb(148, accent.R, accent.G, accent.B));

            double barY = Math.Clamp(normalizedY * slot.LogicalHeight - 6.0, 0.0, Math.Max(0.0, slot.LogicalHeight - 30.0));
            JumpHighlightBar.Margin = new Thickness(8, barY, 8, 0);
            JumpHighlightBar.Opacity = 1.0;

            DoubleAnimation fade = new()
            {
                From = 1.0,
                To = 0.0,
                BeginTime = TimeSpan.FromMilliseconds(350),
                Duration = new Duration(TimeSpan.FromMilliseconds(950)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(fade, JumpHighlightBar);
            Storyboard.SetTargetProperty(fade, "Opacity");

            Storyboard sb = new();
            sb.Children.Add(fade);
            HighlightStoryboard = sb;
            sb.Begin();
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
}

