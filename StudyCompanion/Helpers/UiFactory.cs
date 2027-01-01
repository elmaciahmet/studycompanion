using System;
using System.Collections.Generic;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using StudyCompanion.Models;
using Windows.UI;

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

        public static Border CreateListCard(IReadOnlyList<UIElement> rows)
        {
            StackPanel stack = new() { Spacing = 0 };
            for (int i = 0; i < rows.Count; i++)
            {
                if (i > 0)
                {
                    stack.Children.Add(new Border
                    {
                        Style = GetStyle("ListRowDividerStyle")
                    });
                }

                stack.Children.Add(rows[i]);
            }

            return new Border
            {
                Style = GetStyle("ListCardBorderStyle"),
                Child = stack
            };
        }

        public static Grid CreatePageHeader(string title, string subtitle, params UIElement[] rightControls)
        {
            Grid header = new() { ColumnSpacing = 16 };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel titles = new() { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            titles.Children.Add(new TextBlock
            {
                Text = title,
                Style = GetStyle("TitleTextBlockStyle"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (!string.IsNullOrWhiteSpace(subtitle))
            {
                titles.Children.Add(new TextBlock
                {
                    Text = subtitle,
                    Style = GetStyle("SecondaryCaptionTextBlockStyle"),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }

            Grid.SetColumn(titles, 0);
            header.Children.Add(titles);

            if (rightControls.Length > 0)
            {
                StackPanel actions = new()
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    VerticalAlignment = VerticalAlignment.Center
                };
                foreach (UIElement control in rightControls)
                {
                    actions.Children.Add(control);
                }

                Grid.SetColumn(actions, 1);
                header.Children.Add(actions);
            }

            return header;
        }

        public static Button CreateGroupHeaderButton(string text, Action onClick)
        {
            Button btn = new()
            {
                Style = GetStyle("GroupHeaderButtonStyle"),
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = text,
                            Style = GetStyle("BodyStrongTextBlockStyle"),
                            VerticalAlignment = VerticalAlignment.Center
                        },
                        CreateFontIcon("\uE76C", 12)
                    }
                }
            };
            AutomationProperties.SetName(btn, text);
            btn.Click += (_, _) => onClick();
            return btn;
        }

        public static SplitButton CreateExternalLinkSplitButton(
            string label,
            string url,
            string title,
            Action<string, string, ExternalLinkMode?> onOpen)
        {
            MenuFlyout flyout = CreateLinkContextMenu(url, title, onOpen);
            SplitButton split = new()
            {
                Content = label,
                Flyout = flyout,
                MinHeight = 32,
                CornerRadius = new CornerRadius(4)
            };
            AutomationProperties.SetName(split, label);
            split.Click += (_, _) => onOpen(url, title, null);
            return split;
        }

        public static MenuFlyout CreateLinkContextMenu(
            string url,
            string title,
            Action<string, string, ExternalLinkMode?> onOpen,
            params MenuFlyoutItemBase[] extraItems)
        {
            MenuFlyout flyout = new()
            {
                Placement = FlyoutPlacementMode.BottomEdgeAlignedRight
            };

            if (!string.IsNullOrWhiteSpace(url))
            {
                MenuFlyoutItem openWebView = new()
                {
                    Text = "Im internen Browser öffnen",
                    Icon = CreateFontIcon("\uF6FA", 14)
                };
                openWebView.Click += (_, _) => onOpen(url, title, ExternalLinkMode.WebView);
                flyout.Items.Add(openWebView);

                MenuFlyoutItem openExternal = new()
                {
                    Text = "Im Standardbrowser öffnen",
                    Icon = CreateFontIcon("\uE8A7", 14)
                };
                openExternal.Click += (_, _) => onOpen(url, title, ExternalLinkMode.SystemBrowser);
                flyout.Items.Add(openExternal);

                if (extraItems.Length > 0)
                {
                    flyout.Items.Add(new MenuFlyoutSeparator());
                }
            }

            foreach (MenuFlyoutItemBase item in extraItems)
            {
                flyout.Items.Add(item);
            }

            return flyout;
        }

        public static Button CreateMoreActionsButton(MenuFlyout flyout, string accessibleName = "Weitere Aktionen")
        {
            Button btn = new()
            {
                Style = GetStyle("CompactIconButtonStyle"),
                Content = CreateFontIcon("\uE712", 14),
                Flyout = flyout,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(btn, accessibleName);
            AutomationProperties.SetName(btn, accessibleName);
            return btn;
        }

        public static TextBlock CreateBoldText(string text, double fontSize = 14)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = Math.Max(12, fontSize),
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis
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
                Margin = new Thickness(14, 14, 14, 14)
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

        public static Color ResolveAccentColor()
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

        public static Brush? GetThemeBrush(string key)
        {
            if (Application.Current?.Resources is ResourceDictionary dict &&
                dict.TryGetValue(key, out object val) &&
                val is Brush brush)
            {
                return brush;
            }
            return null;
        }

        public static ScrollViewer? FindDescendantScrollViewer(DependencyObject root)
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
