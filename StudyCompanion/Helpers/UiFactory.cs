using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace StudyCompanion.Helpers
{
    public static class UiFactory
    {
        public static Style? GetStyle(string key)
        {
            return Application.Current?.Resources is ResourceDictionary dict &&
                   dict.TryGetValue(key, out object value) &&
                   value is Style style
                ? style
                : null;
        }

        public static FontIcon CreateFontIcon(string glyph, double fontSize = 16)
        {
            return new FontIcon
            {
                Glyph = glyph,
                FontSize = fontSize
            };
        }

        public static StackPanel CreateCardPanel()
        {
            return new StackPanel
            {
                Style = GetStyle("CardPanelStyle")
            };
        }

        public static StackPanel CreateInnerCard()
        {
            return new StackPanel
            {
                Style = GetStyle("SubtleCardPanelStyle")
            };
        }

        public static Button CreateListCardButton(UIElement content, string styleKey = "ListCardButtonStyle")
        {
            return new Button
            {
                Style = GetStyle(styleKey),
                Content = content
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
                Style = GetStyle("SettingsRowCardStyle"),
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
                Style = GetStyle("SecondaryCaptionTextBlockStyle"),
                TextWrapping = TextWrapping.Wrap
            };
        }

        public static TextBlock CreateEmptyText(string text)
        {
            return new TextBlock
            {
                Text = text,
                Style = GetStyle("SecondaryCaptionTextBlockStyle"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 4)
            };
        }

        public static Border CreateBadge(string text, string variant = "Default")
        {
            (string borderStyle, string textStyle) = variant switch
            {
                "Success" => ("SuccessBadgeBorderStyle", "SuccessBadgeTextStyle"),
                "Caution" => ("CautionBadgeBorderStyle", "CautionBadgeTextStyle"),
                _ => ("BadgeBorderStyle", "BadgeTextStyle")
            };

            return new Border
            {
                Style = GetStyle(borderStyle),
                Child = new TextBlock
                {
                    Text = text,
                    Style = GetStyle(textStyle)
                }
            };
        }
    }
}
