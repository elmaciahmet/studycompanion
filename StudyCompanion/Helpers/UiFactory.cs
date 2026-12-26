using System;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace StudyCompanion.Helpers
{
    public static class UiFactory
    {
        public static Brush GetThemeBrush(string resourceKey, string fallbackHex = "#808080")
        {
            if (Application.Current?.Resources is ResourceDictionary dict &&
                dict.TryGetValue(resourceKey, out object value) &&
                value is Brush brush)
            {
                return brush;
            }

            return CreateBrush(fallbackHex);
        }

        public static SolidColorBrush CreateBrush(string hex)
        {
            string clean = hex.TrimStart('#');
            if (clean.Length == 8)
            {
                byte a = Convert.ToByte(clean[0..2], 16);
                byte r = Convert.ToByte(clean[2..4], 16);
                byte g = Convert.ToByte(clean[4..6], 16);
                byte b = Convert.ToByte(clean[6..8], 16);
                return new SolidColorBrush(Color.FromArgb(a, r, g, b));
            }
            else
            {
                byte r = Convert.ToByte(clean[0..2], 16);
                byte g = Convert.ToByte(clean[2..4], 16);
                byte b = Convert.ToByte(clean[4..6], 16);
                return new SolidColorBrush(Color.FromArgb(255, r, g, b));
            }
        }

        public static FontIcon CreateFontIcon(string glyph, double fontSize = 16, Brush? foreground = null)
        {
            FontIcon icon = new()
            {
                Glyph = glyph,
                FontSize = fontSize
            };
            if (foreground is not null)
            {
                icon.Foreground = foreground;
            }
            return icon;
        }

        public static StackPanel CreateCardPanel()
        {
            return new StackPanel
            {
                Background = GetThemeBrush("CardBackgroundFillColorDefaultBrush"),
                BorderBrush = GetThemeBrush("CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(16, 14, 16, 14),
                Spacing = 8
            };
        }

        public static StackPanel CreateInnerCard(string? backgroundResourceKey = null, string? borderResourceKey = null)
        {
            return new StackPanel
            {
                Background = GetThemeBrush(backgroundResourceKey ?? "CardBackgroundFillColorSecondaryBrush"),
                BorderBrush = GetThemeBrush(borderResourceKey ?? "CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 10, 12, 10),
                Spacing = 4
            };
        }

        public static Border CreateSettingsCard(string iconGlyph, string header, string description, FrameworkElement rightContent)
        {
            Grid layout = new() { ColumnSpacing = 16 };
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            FontIcon icon = CreateFontIcon(iconGlyph, 18);
            icon.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(icon, 0);
            layout.Children.Add(icon);

            StackPanel text = new() { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            text.Children.Add(new TextBlock
            {
                Text = header,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            });
            if (!string.IsNullOrWhiteSpace(description))
            {
                text.Children.Add(CreateCaptionText(description));
            }
            Grid.SetColumn(text, 1);
            layout.Children.Add(text);

            rightContent.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(rightContent, 2);
            layout.Children.Add(rightContent);

            return new Border
            {
                Background = GetThemeBrush("CardBackgroundFillColorDefaultBrush"),
                BorderBrush = GetThemeBrush("CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(16, 12, 16, 12),
                MinHeight = 64,
                Child = layout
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
                Foreground = GetThemeBrush("TextFillColorSecondaryBrush"),
                TextWrapping = TextWrapping.Wrap
            };
        }

        public static TextBlock CreateEmptyText(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 12,
                Foreground = GetThemeBrush("TextFillColorSecondaryBrush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 4)
            };
        }

        public static Border CreateBadge(string text, string bgResourceKey = "SubtleFillColorSecondaryBrush", string? fgResourceKey = null)
        {
            Brush bg = bgResourceKey.StartsWith('#') ? CreateBrush(bgResourceKey) : GetThemeBrush(bgResourceKey);
            Brush fg = fgResourceKey is null
                ? GetThemeBrush("TextFillColorPrimaryBrush")
                : fgResourceKey.StartsWith('#') ? CreateBrush(fgResourceKey) : GetThemeBrush(fgResourceKey);

            return new Border
            {
                Background = bg,
                BorderBrush = GetThemeBrush("CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 2, 8, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = text,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = fg
                }
            };
        }
    }
}
