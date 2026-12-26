using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using StudyCompanion.Helpers;
using StudyCompanion.Models;
using StudyCompanion.Services;

namespace StudyCompanion.Views
{
    public sealed partial class TimetableView : UserControl
    {
        private const int StartHour = 8;
        private const int EndHour = 20;
        private const double PixelsPerHour = 48.0;

        public event Action<string, string>? OpenUrlRequested;

        private bool _weekMode = true;
        private TimetableEntry? _selectedEntry;
        private List<TimetableEntry> _entries = new();

        public TimetableView()
        {
            InitializeComponent();
        }

        public void Render(TuDashboardData data, string searchQuery)
        {
            TxtHeader.Text = data.CurrentSemester.DisplayName;
            _entries = data.Timetable
                .Where(t => string.IsNullOrWhiteSpace(searchQuery) ||
                            HtmlParsingHelper.ContainsAny($"{t.Title} {t.Room} {t.EventType} {t.Lecturer}", searchQuery))
                .ToList();

            RenderWeekGrid();
            RenderList();
            ApplyMode();
        }

        private void RenderWeekGrid()
        {
            WeekGrid.Children.Clear();
            WeekGrid.RowDefinitions.Clear();
            WeekGrid.ColumnDefinitions.Clear();

            WeekGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
            DayOfWeek[] days = { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday };
            string[] dayNames = { "Montag", "Dienstag", "Mittwoch", "Donnerstag", "Freitag" };

            for (int d = 0; d < days.Length; d++)
            {
                WeekGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 140 });
            }

            WeekGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) });
            WeekGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength((EndHour - StartHour) * PixelsPerHour) });

            Brush cardBg = UiFactory.GetThemeBrush("CardBackgroundFillColorDefaultBrush");
            Brush cardBorder = UiFactory.GetThemeBrush("CardStrokeColorDefaultBrush");
            Brush subtleBg = UiFactory.GetThemeBrush("CardBackgroundFillColorSecondaryBrush");
            Brush divider = UiFactory.GetThemeBrush("DividerStrokeColorDefaultBrush");
            Brush accent = UiFactory.GetThemeBrush("AccentFillColorDefaultBrush");

            for (int d = 0; d < dayNames.Length; d++)
            {
                Border hdr = new()
                {
                    Background = cardBg,
                    BorderBrush = cardBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4),
                    Margin = new Thickness(1, 0, 1, 2),
                    Child = new TextBlock
                    {
                        Text = dayNames[d],
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        FontWeight = FontWeights.SemiBold,
                        FontSize = 12
                    }
                };
                Grid.SetRow(hdr, 0);
                Grid.SetColumn(hdr, d + 1);
                WeekGrid.Children.Add(hdr);
            }

            Canvas timeAxis = new();
            for (int h = StartHour; h < EndHour; h++)
            {
                TextBlock lbl = new()
                {
                    Text = $"{h:D2}:00",
                    FontSize = 11,
                    Foreground = UiFactory.GetThemeBrush("TextFillColorSecondaryBrush")
                };
                Canvas.SetTop(lbl, (h - StartHour) * PixelsPerHour);
                Canvas.SetLeft(lbl, 6);
                timeAxis.Children.Add(lbl);
            }
            Grid.SetRow(timeAxis, 1);
            Grid.SetColumn(timeAxis, 0);
            WeekGrid.Children.Add(timeAxis);

            for (int d = 0; d < days.Length; d++)
            {
                Canvas colCanvas = new()
                {
                    Background = subtleBg,
                    Margin = new Thickness(1, 0, 1, 0)
                };

                for (int h = StartHour; h < EndHour; h++)
                {
                    Border line = new()
                    {
                        Height = 1,
                        Width = 220,
                        Background = divider
                    };
                    Canvas.SetTop(line, (h - StartHour) * PixelsPerHour);
                    colCanvas.Children.Add(line);
                }

                var dayEntries = _entries.Where(e => e.DayOfWeek == days[d]).ToList();
                foreach (TimetableEntry entry in dayEntries)
                {
                    double startMin = entry.StartMinutes > 0 ? entry.StartMinutes : StartHour * 60;
                    double endMin = entry.EndMinutes > startMin ? entry.EndMinutes : startMin + 90;
                    double top = Math.Max(0, (startMin - (StartHour * 60)) / 60.0 * PixelsPerHour);
                    double height = Math.Max(36, (endMin - startMin) / 60.0 * PixelsPerHour);

                    Button block = new()
                    {
                        Width = 136,
                        Height = height,
                        Padding = new Thickness(6, 4, 6, 4),
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                        VerticalContentAlignment = VerticalAlignment.Top,
                        Background = cardBg,
                        BorderBrush = entry.Source == "ISIS" ? accent : UiFactory.GetThemeBrush("TuBrandBrush", "#C50E1F"),
                        BorderThickness = new Thickness(3, 1, 1, 1),
                        CornerRadius = new CornerRadius(5),
                        Content = new StackPanel
                        {
                            Spacing = 1,
                            Children =
                            {
                                new TextBlock { Text = entry.Title, FontSize = 11, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                                new TextBlock
                                {
                                    Text = $"{entry.StartTimeText}–{entry.EndTimeText} {entry.Room}",
                                    FontSize = 10,
                                    Foreground = UiFactory.GetThemeBrush("TextFillColorSecondaryBrush"),
                                    TextTrimming = TextTrimming.CharacterEllipsis
                                }
                            }
                        }
                    };
                    block.Click += (_, _) => ShowDetail(entry);
                    Canvas.SetTop(block, top);
                    Canvas.SetLeft(block, 3);
                    colCanvas.Children.Add(block);
                }

                Grid.SetRow(colCanvas, 1);
                Grid.SetColumn(colCanvas, d + 1);
                WeekGrid.Children.Add(colCanvas);
            }
        }

        private void RenderList()
        {
            PnlList.Children.Clear();
            if (_entries.Count == 0)
            {
                PnlList.Children.Add(UiFactory.CreateEmptyText("Keine Stundenplan-Einträge gefunden."));
                return;
            }

            foreach (TimetableEntry entry in _entries)
            {
                Button btn = new()
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Background = UiFactory.GetThemeBrush("CardBackgroundFillColorDefaultBrush"),
                    BorderBrush = UiFactory.GetThemeBrush("CardStrokeColorDefaultBrush"),
                    Padding = new Thickness(14, 10, 14, 10),
                    Content = new StackPanel
                    {
                        Spacing = 2,
                        Children =
                        {
                            UiFactory.CreateBoldText($"{entry.DayLabel} • {entry.StartTimeText}–{entry.EndTimeText} • {entry.Title}"),
                            UiFactory.CreateCaptionText($"{entry.EventType} • {entry.Room} • {entry.Lecturer} • {entry.Source}")
                        }
                    }
                };
                btn.Click += (_, _) => ShowDetail(entry);
                PnlList.Children.Add(btn);
            }
        }

        private void ShowDetail(TimetableEntry entry)
        {
            _selectedEntry = entry;
            TxtDetailTitle.Text = entry.Title;
            TxtDetailMeta.Text = $"{entry.DayLabel} • {entry.StartTimeText}–{entry.EndTimeText} • Typ: {entry.EventType}" +
                                 (string.IsNullOrWhiteSpace(entry.Room) ? "" : $" • Raum: {entry.Room}") +
                                 (string.IsNullOrWhiteSpace(entry.Lecturer) ? "" : $" • {entry.Lecturer}") +
                                 $" • Quelle: {entry.Source}";
            BtnDetailOpen.Visibility = string.IsNullOrWhiteSpace(entry.CourseUrl) ? Visibility.Collapsed : Visibility.Visible;
            BdrDetail.Visibility = Visibility.Visible;
        }

        private void ApplyMode()
        {
            ScrlWeek.Visibility = _weekMode ? Visibility.Visible : Visibility.Collapsed;
            ScrlList.Visibility = _weekMode ? Visibility.Collapsed : Visibility.Visible;
        }

        private void ModeSelectorBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
        {
            _weekMode = sender.SelectedItem == SelWeek;
            ApplyMode();
        }

        private void BtnOpenMoses_Click(object sender, RoutedEventArgs e) =>
            OpenUrlRequested?.Invoke(ShibbolethAuthService.MosesEntryUrl, "MOSES – TU Berlin");

        private void BtnDetailOpen_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedEntry is not null && !string.IsNullOrWhiteSpace(_selectedEntry.CourseUrl))
            {
                OpenUrlRequested?.Invoke(_selectedEntry.CourseUrl, _selectedEntry.Title);
            }
        }
    }
}
