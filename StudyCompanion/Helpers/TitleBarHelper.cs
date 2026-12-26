using Microsoft.UI;
using Microsoft.UI.Xaml;
using Windows.UI;

namespace StudyCompanion.Helpers
{
    internal static class TitleBarHelper
    {
        // Mirrors WinUI-Gallery's TitleBarHelper.cs workaround so caption button colors
        // stay in sync when toggling Light / Dark / System themes at runtime.
        public static void ApplySystemThemeToCaptionButtons(Window window, ElementTheme currentTheme)
        {
            if (window.AppWindow is null)
            {
                return;
            }

            Color foreground = currentTheme == ElementTheme.Dark ? Colors.White : Colors.Black;
            Color hoverBackground = currentTheme == ElementTheme.Dark
                ? Color.FromArgb(24, 255, 255, 255)
                : Color.FromArgb(24, 0, 0, 0);

            window.AppWindow.TitleBar.ButtonForegroundColor = foreground;
            window.AppWindow.TitleBar.ButtonHoverForegroundColor = foreground;
            window.AppWindow.TitleBar.ButtonHoverBackgroundColor = hoverBackground;
        }
    }
}
