using System;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace StudyCompanion.Helpers
{
    public static class UiFactory
    {
        public static SolidColorBrush CreateBrush(string hex)
        {
            string clean = hex.TrimStart('#');
            byte r = Convert.ToByte(clean[0..2], 16);
            byte g = Convert.ToByte(clean[2..4], 16);
            byte b = Convert.ToByte(clean[4..6], 16);
            return new SolidColorBrush(Color.FromArgb(255, r, g, b));
        }

        public static StackPanel CreateCardPanel()
        {
            return new StackPanel
            {
                Background = CreateBrush("#22252E"),
                BorderBrush = CreateBrush("#303440"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 12, 14, 12),
                Spacing = 8
            };
        }

        public static StackPanel CreateInnerCard(string backgroundHex = "#2A2E39", string borderHex = "#303440")
        {
            return new StackPanel
            {
                Background = CreateBrush(backgroundHex),
                BorderBrush = CreateBrush(borderHex),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 8),
                Spacing = 4
            };
        }

        public static UIElement CreateCardWrapper(UIElement child)
        {
            StackPanel panel = CreateCardPanel();
            panel.Children.Add(child);
            return panel;
        }

        public static TextBlock CreateBoldText(string text, double fontSize = 14)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = fontSize,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            };
        }

        public static TextBlock CreateCaptionText(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 12,
                Opacity = 0.78,
                TextWrapping = TextWrapping.Wrap
            };
        }

        public static TextBlock CreateEmptyText(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 12,
                Opacity = 0.68,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 4)
            };
        }

        public static Border CreateBadge(string text, string bgHex = "#C50E1F")
        {
            return new Border
            {
                Background = CreateBrush(bgHex),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 2, 8, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = text,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold
                }
            };
        }
    }
}

