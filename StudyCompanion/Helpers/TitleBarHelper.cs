using System;
using System.Collections.Generic;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;
using Windows.Graphics;

namespace StudyCompanion.Helpers
{
    public static class TitleBarHelper
    {
        public static void ConfigureTitleBar(Window window, UIElement titleBar)
        {
            window.ExtendsContentIntoTitleBar = true;
            window.SetTitleBar(titleBar);
        }

        public static void UpdatePassthroughRegions(
            Window window,
            FrameworkElement titleBar,
            ColumnDefinition rightInsetColumn,
            params FrameworkElement[] interactiveControls)
        {
            if (window.AppWindow is null || titleBar.XamlRoot is null)
            {
                return;
            }

            double scale = titleBar.XamlRoot.RasterizationScale;
            if (scale <= 0)
            {
                scale = 1.0;
            }

            double rightInsetDip = Math.Max(138.0, window.AppWindow.TitleBar.RightInset / scale);
            rightInsetColumn.Width = new GridLength(rightInsetDip);

            List<RectInt32> rects = new();
            foreach (FrameworkElement control in interactiveControls)
            {
                if (control.Visibility != Visibility.Visible || control.ActualWidth <= 0 || control.ActualHeight <= 0)
                {
                    continue;
                }

                try
                {
                    Rect bounds = control.TransformToVisual(null)
                        .TransformBounds(new Rect(0, 0, control.ActualWidth, control.ActualHeight));

                    rects.Add(new RectInt32(
                        (int)Math.Floor(bounds.X * scale),
                        (int)Math.Floor(bounds.Y * scale),
                        (int)Math.Ceiling(bounds.Width * scale),
                        (int)Math.Ceiling(bounds.Height * scale)));
                }
                catch
                {
                    // Control not yet attached to visual tree
                }
            }

            try
            {
                InputNonClientPointerSource nonClient = InputNonClientPointerSource.GetForWindowId(window.AppWindow.Id);
                nonClient.SetRegionRects(NonClientRegionKind.Passthrough, rects.ToArray());
            }
            catch
            {
                // Ignore on unsupported hosts
            }
        }
    }
}
