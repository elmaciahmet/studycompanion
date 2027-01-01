using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using StudyCompanion.Helpers;
using StudyCompanion.Models;
using StudyCompanion.Services;

namespace StudyCompanion.Views
{
    public sealed partial class TimetableView : UserControl
    {
        private static readonly CultureInfo GermanCulture = CultureInfo.GetCultureInfo("de-DE");
        private const double PixelsPerHour = 54.0;

        public event Action<string, string, ExternalLinkMode?>? OpenExternalLinkRequested;
        public event Action? TimetableChanged;

        private TuSyncCoordinator? _coordinator;
        private bool _weekMode = true;
        private int _weekOffset;
        private TuDashboardData _data = new();
        private string _searchQuery = string.Empty;
        private Canvas? _todayCanvas;
        private int _activeStartHour = 8;
        private int _activeEndHour = 20;
        private Border? _nowLine;
        private Border? _nowDot;

        public TimetableView()
        {
            InitializeComponent();
            SplitButton mosesBtn = UiFactory.CreateExternalLinkSplitButton(
                "In MOSES öffnen",
                ShibbolethAuthService.MosesEntryUrl,
                "MOSES – TU Berlin",
                (u, t, m) => OpenExternalLinkRequested?.Invoke(u, t, m));

            if (mosesBtn.Flyout is MenuFlyout flyout)
            {
                flyout.Items.Add(new MenuFlyoutSeparator());
                MenuFlyoutItem icsItem = new()
                {
                    Text = "ICS-Link eintragen…",
                    Icon = UiFactory.CreateFontIcon("\uE71B", 14)
                };
                icsItem.Click += async (_, _) => await OpenIcsDialogAsync();
                flyout.Items.Add(icsItem);
            }

            MosesSplitHost.Content = mosesBtn;
        }

        public void Initialize(TuSyncCoordinator coordinator) => _coordinator = coordinator;

        public static async System.Threading.Tasks.Task ShowIcsDialogAsync(
            XamlRoot xamlRoot,
            TuSyncCoordinator coordinator,
            Action? onUpdated)
        {
            string existing = coordinator.GetMosesIcsUrl();
            TextBox txtUrl = new()
            {
                PlaceholderText = "https://moseskonto.tu-berlin.de/...",
                Text = existing,
                Header = "MOSES-ICS-Link"
            };
            TextBlock statusTxt = UiFactory.CreateCaptionText(
                "Öffne in MOSES deinen Stundenplan, kopiere dort den ICS-Kalenderlink und füge ihn hier ein.");
            ProgressRing busyRing = new() { Width = 20, Height = 20, IsActive = false, Visibility = Visibility.Collapsed };

            StackPanel body = new() { Spacing = 10, MinWidth = 380 };
            body.Children.Add(statusTxt);
            body.Children.Add(txtUrl);
            body.Children.Add(busyRing);

            ContentDialog dialog = new()
            {
                XamlRoot = xamlRoot,
                Title = "MOSES-Stundenplan (ICS-Link)",
                Content = body,
                PrimaryButtonText = "Speichern & laden",
                CloseButtonText = "Abbrechen",
                DefaultButton = ContentDialogButton.Primary
            };

            if (!string.IsNullOrWhiteSpace(existing))
            {
                dialog.SecondaryButtonText = "Entfernen";
            }

            dialog.PrimaryButtonClick += async (_, args) =>
            {
                ContentDialogButtonClickDeferral deferral = args.GetDeferral();
                busyRing.IsActive = true;
                busyRing.Visibility = Visibility.Visible;
                try
                {
                    var result = await coordinator.SaveAndLoadMosesIcsUrlAsync(txtUrl.Text);
                    if (!result.Success)
                    {
                        statusTxt.Text = result.Message;
                        args.Cancel = true;
                    }
                    else
                    {
                        onUpdated?.Invoke();
                    }
                }
                finally
                {
                    busyRing.IsActive = false;
                    busyRing.Visibility = Visibility.Collapsed;
                    deferral.Complete();
                }
            };

            dialog.SecondaryButtonClick += async (_, args) =>
            {
                ContentDialogButtonClickDeferral deferral = args.GetDeferral();
                try
                {
                    await coordinator.SaveAndLoadMosesIcsUrlAsync(string.Empty);
                    onUpdated?.Invoke();
                }
                finally
                {
                    deferral.Complete();
                }
            };

            await dialog.ShowAsync();
        }

        private async System.Threading.Tasks.Task OpenIcsDialogAsync()
        {
            if (_coordinator is null) return;
            await ShowIcsDialogAsync(XamlRoot, _coordinator, () => TimetableChanged?.Invoke());
        }

        private UIElement CreateEmptyTimetablePrompt()
        {
            Button btnIcs = new()
            {
                Content = "ICS-Link eintragen…",
                MinHeight = 32,
                CornerRadius = new CornerRadius(4),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            btnIcs.Click += async (_, _) => await OpenIcsDialogAsync();

            return new StackPanel
            {
                Spacing = 10,
                Margin = new Thickness(14, 14, 14, 14),
                Children =
                {
                    UiFactory.CreateCaptionText("Kein Stundenplan geladen. Kopiere in MOSES deinen persönlichen ICS-Link und füge ihn hier ein."),
                    btnIcs
                }
            };
        }

        public void Render(TuDashboardData data, string searchQuery)
        {
            _data = data;
            _searchQuery = searchQuery;
            RenderCurrentWeek();
        }

        public void RefreshCurrentTimeLine()
        {
            if (_todayCanvas is null || _nowLine is null || _nowDot is null)
            {
                return;
            }

            DateTime now = DateTime.Now;
            int nowMinutes = (now.Hour * 60) + now.Minute;
            int startMin = _activeStartHour * 60;
            int endMin = _activeEndHour * 60;

            if (_weekOffset != 0 || nowMinutes < startMin || nowMinutes > endMin)
            {
                _nowLine.Visibility = Visibility.Collapsed;
                _nowDot.Visibility = Visibility.Collapsed;
                return;
            }

            double top = (nowMinutes - startMin) / 60.0 * PixelsPerHour;
            _nowLine.Visibility = Visibility.Visible;
            _nowDot.Visibility = Visibility.Visible;
            _nowLine.Width = Math.Max(40, _todayCanvas.ActualWidth);
            Canvas.SetTop(_nowLine, top);
            Canvas.SetLeft(_nowLine, 0);
            Canvas.SetTop(_nowDot, top - 3);
            Canvas.SetLeft(_nowDot, -3);
        }

        private void RenderCurrentWeek()
        {
            DateTimeOffset weekMonday = SemesterHelper.GetMonday(DateTimeOffset.Now).AddDays(_weekOffset * 7);
            DateTime mondayDate = weekMonday.ToLocalTime().Date;
            DateTime sundayDate = mondayDate.AddDays(6);

            BtnThisWeek.IsEnabled = _weekOffset != 0;

            var visibleEntries = _data.Timetable
                .Where(t => Match(t, _searchQuery))
                .Where(t => t.IsRecurringWeekly ||
                            (t.NextStart.HasValue &&
                             t.NextStart.Value.ToLocalTime().Date >= mondayDate &&
                             t.NextStart.Value.ToLocalTime().Date <= sundayDate))
                .ToList();

            bool hasSat = visibleEntries.Any(e => GetEntryDayOfWeek(e) == DayOfWeek.Saturday);
            bool hasSun = visibleEntries.Any(e => GetEntryDayOfWeek(e) == DayOfWeek.Sunday);

            List<(DateTime Date, DayOfWeek Day)> columns = new();
            for (int d = 0; d < 5; d++)
            {
                DateTime date = mondayDate.AddDays(d);
                columns.Add((date, date.DayOfWeek));
            }
            if (hasSat) columns.Add((mondayDate.AddDays(5), DayOfWeek.Saturday));
            if (hasSun) columns.Add((mondayDate.AddDays(6), DayOfWeek.Sunday));

            DateTime lastShown = columns[^1].Date;
            string rangeText = mondayDate.Month == lastShown.Month
                ? $"{mondayDate.Day}. bis {lastShown.ToString("d. MMMM", GermanCulture)}"
                : $"{mondayDate.ToString("d. MMM", GermanCulture)} bis {lastShown.ToString("d. MMM", GermanCulture)}";
            int? lectureWeek = SemesterHelper.GetLectureWeekForDate(_data.CurrentSemester, weekMonday);
            TxtSubtitle.Text = lectureWeek.HasValue
                ? $"{rangeText}, Vorlesungswoche {lectureWeek.Value}"
                : $"{rangeText}, {_data.CurrentSemester.DisplayName}";

            // Dynamic hour bounds (08:00-20:00 minimum, expands automatically)
            _activeStartHour = 8;
            _activeEndHour = 20;
            foreach (TimetableEntry e in visibleEntries)
            {
                int s = EffectiveStartMinutes(e);
                int end = EffectiveEndMinutes(e, s);
                if (s < _activeStartHour * 60) _activeStartHour = Math.Max(0, s / 60);
                if (end > _activeEndHour * 60) _activeEndHour = Math.Min(24, (int)Math.Ceiling(end / 60.0));
            }

            RenderWeekGrid(columns, visibleEntries, _activeStartHour, _activeEndHour);
            RenderList(columns, visibleEntries);
            ApplyMode();
        }

        private void RenderWeekGrid(
            List<(DateTime Date, DayOfWeek Day)> columns,
            List<TimetableEntry> visibleEntries,
            int startHour,
            int endHour)
        {
            WeekGrid.Children.Clear();
            WeekGrid.RowDefinitions.Clear();
            WeekGrid.ColumnDefinitions.Clear();
            _todayCanvas = null;
            _nowLine = null;
            _nowDot = null;

            if (_data.Timetable.Count == 0 && visibleEntries.Count == 0)
            {
                WeekGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                WeekGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                WeekGrid.Children.Add(CreateEmptyTimetablePrompt());
                return;
            }

            WeekGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
            for (int c = 0; c < columns.Count; c++)
            {
                WeekGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 110 });
            }

            double gridHeight = (endHour - startHour) * PixelsPerHour;
            WeekGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            WeekGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(gridHeight) });

            Style? captionStyle = UiFactory.GetStyle("SecondaryCaptionTextBlockStyle");
            Style? dividerStyle = UiFactory.GetStyle("ListRowDividerStyle");
            Style? vDividerStyle = UiFactory.GetStyle("VerticalDividerStyle");
            DateTime today = DateTime.Today;

            // Day column headers
            for (int c = 0; c < columns.Count; c++)
            {
                var (date, _) = columns[c];
                bool isToday = _weekOffset == 0 && date == today;
                string dayShort = date.ToString("ddd", GermanCulture).TrimEnd('.');
                if (dayShort.Length > 2) dayShort = dayShort[..2];

                StackPanel hdr = new()
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Padding = new Thickness(4, 6, 4, 10)
                };
                hdr.Children.Add(new TextBlock
                {
                    Text = dayShort,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Style = isToday ? null : captionStyle,
                    VerticalAlignment = VerticalAlignment.Center
                });

                if (isToday)
                {
                    hdr.Children.Add(new Border
                    {
                        Style = UiFactory.GetStyle("TodayBadgeBorderStyle"),
                        Child = new TextBlock
                        {
                            Text = $"{date.Day}.",
                            Style = UiFactory.GetStyle("TodayBadgeTextStyle")
                        }
                    });
                }
                else
                {
                    hdr.Children.Add(new TextBlock
                    {
                        Text = $"{date.Day}.",
                        FontSize = 12,
                        FontWeight = FontWeights.SemiBold,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }

                Grid.SetRow(hdr, 0);
                Grid.SetColumn(hdr, c + 1);
                WeekGrid.Children.Add(hdr);
            }

            // Time axis labels (all >= 12 px)
            Canvas timeAxis = new();
            for (int h = startHour; h < endHour; h++)
            {
                TextBlock lbl = new()
                {
                    Text = $"{h:D2}:00",
                    Style = captionStyle
                };
                Canvas.SetTop(lbl, ((h - startHour) * PixelsPerHour) - 8);
                Canvas.SetLeft(lbl, 6);
                timeAxis.Children.Add(lbl);
            }
            Grid.SetRow(timeAxis, 1);
            Grid.SetColumn(timeAxis, 0);
            WeekGrid.Children.Add(timeAxis);

            // Day columns with horizontal hour lines, vertical separators & side-by-side blocks
            for (int c = 0; c < columns.Count; c++)
            {
                var (date, day) = columns[c];
                bool isToday = _weekOffset == 0 && date == today;

                Grid colHost = new();
                Border leftBorder = new()
                {
                    Style = vDividerStyle,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    IsHitTestVisible = false
                };
                colHost.Children.Add(leftBorder);

                Canvas colCanvas = new()
                {
                    Background = null
                };
                colHost.Children.Add(colCanvas);

                List<Border> hourLines = new();
                for (int h = startHour; h <= endHour; h++)
                {
                    Border line = new()
                    {
                        Style = dividerStyle,
                        IsHitTestVisible = false
                    };
                    Canvas.SetTop(line, (h - startHour) * PixelsPerHour);
                    Canvas.SetLeft(line, 0);
                    colCanvas.Children.Add(line);
                    hourLines.Add(line);
                }

                var dayEntries = visibleEntries
                    .Where(e => GetEntryDayOfWeek(e) == day)
                    .OrderBy(EffectiveStartMinutes)
                    .ToList();

                var tuples = dayEntries
                    .Select(e =>
                    {
                        int s = EffectiveStartMinutes(e);
                        return (Start: s, Ende: EffectiveEndMinutes(e, s));
                    })
                    .ToList();

                List<SpurPlatz> placements = StundenplanLayout.Berechne(tuples);
                List<(Button Block, SpurPlatz Platz)> placedBlocks = new();

                foreach (SpurPlatz platz in placements)
                {
                    TimetableEntry entry = dayEntries[platz.Index];
                    int startMin = tuples[platz.Index].Start;
                    int endMin = tuples[platz.Index].Ende;

                    double top = Math.Max(0, (startMin - (startHour * 60)) / 60.0 * PixelsPerHour) + 1;
                    double height = Math.Max(34, ((endMin - startMin) / 60.0 * PixelsPerHour) - 2);
                    int colorIdx = CourseColorHelper.GetColorIndex(entry.Title, _data);

                    StackPanel content = new() { Spacing = 1 };
                    content.Children.Add(new TextBlock
                    {
                        Text = entry.Title,
                        FontSize = 12,
                        FontWeight = FontWeights.SemiBold,
                        MaxLines = height >= 68 ? 2 : 1,
                        TextWrapping = TextWrapping.Wrap,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });

                    if (height >= 44 && !string.IsNullOrWhiteSpace(entry.EventType))
                    {
                        content.Children.Add(new TextBlock
                        {
                            Text = entry.EventType,
                            Style = captionStyle,
                            TextTrimming = TextTrimming.CharacterEllipsis
                        });
                    }

                    if (height >= 64 && !string.IsNullOrWhiteSpace(entry.Room))
                    {
                        content.Children.Add(new TextBlock
                        {
                            Text = entry.Room,
                            Style = captionStyle,
                            TextTrimming = TextTrimming.CharacterEllipsis
                        });
                    }

                    Button block = new()
                    {
                        Style = CourseColorHelper.GetTimetableBlockStyle(colorIdx),
                        Height = height,
                        Content = content,
                        Flyout = BuildEntryFlyout(entry)
                    };

                    ToolTipService.SetToolTip(
                        block,
                        $"{entry.Title}\n{entry.StartTimeText}–{entry.EndTimeText} • {entry.EventType}" +
                        (string.IsNullOrWhiteSpace(entry.Room) ? "" : $" • {entry.Room}"));

                    Canvas.SetTop(block, top);
                    Canvas.SetLeft(block, 3);
                    colCanvas.Children.Add(block);
                    placedBlocks.Add((block, platz));
                }

                if (isToday)
                {
                    _todayCanvas = colCanvas;
                    _nowLine = new Border { Style = UiFactory.GetStyle("NowLineBorderStyle"), IsHitTestVisible = false };
                    _nowDot = new Border { Style = UiFactory.GetStyle("NowDotBorderStyle"), IsHitTestVisible = false };
                    colCanvas.Children.Add(_nowLine);
                    colCanvas.Children.Add(_nowDot);
                }

                void LayoutBlocks(double colWidth)
                {
                    double w = Math.Max(60, colWidth);
                    foreach (Border line in hourLines)
                    {
                        line.Width = w;
                    }

                    double availW = Math.Max(48, w - 6);
                    foreach (var (block, platz) in placedBlocks)
                    {
                        int lanes = Math.Max(1, platz.Spuren);
                        double slotW = availW / lanes;
                        block.Width = Math.Max(36, slotW - 2);
                        Canvas.SetLeft(block, 3 + (platz.Spur * slotW));
                    }

                    if (isToday)
                    {
                        RefreshCurrentTimeLine();
                    }
                }

                colCanvas.SizeChanged += (_, args) => LayoutBlocks(args.NewSize.Width);
                LayoutBlocks(140);

                Grid.SetRow(colHost, 1);
                Grid.SetColumn(colHost, c + 1);
                WeekGrid.Children.Add(colHost);
            }
        }

        private void RenderList(List<(DateTime Date, DayOfWeek Day)> columns, List<TimetableEntry> visibleEntries)
        {
            PnlList.Children.Clear();
            if (visibleEntries.Count == 0)
            {
                UIElement empty = _data.Timetable.Count == 0
                    ? CreateEmptyTimetablePrompt()
                    : UiFactory.CreateEmptyText("Keine Termine in dieser Woche.");
                PnlList.Children.Add(UiFactory.CreateListCard(new UIElement[] { empty }));
                return;
            }

            bool anyAdded = false;
            foreach (var (date, day) in columns)
            {
                var dayEntries = visibleEntries
                    .Where(e => GetEntryDayOfWeek(e) == day)
                    .OrderBy(EffectiveStartMinutes)
                    .ToList();
                if (dayEntries.Count == 0) continue;

                anyAdded = true;
                StackPanel group = new() { Spacing = 8 };
                string heading = date.ToString("dddd, d. MMMM", GermanCulture);
                if (heading.Length > 0) heading = char.ToUpper(heading[0], GermanCulture) + heading[1..];
                group.Children.Add(new TextBlock
                {
                    Text = heading,
                    Style = UiFactory.GetStyle("BodyStrongTextBlockStyle")
                });

                List<UIElement> rows = new();
                foreach (TimetableEntry entry in dayEntries)
                {
                    int colorIdx = CourseColorHelper.GetColorIndex(entry.Title, _data);
                    Grid rowGrid = new() { ColumnSpacing = 12 };
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                    TextBlock time = new()
                    {
                        Text = $"{entry.StartTimeText}–{entry.EndTimeText}",
                        FontSize = 13,
                        FontWeight = FontWeights.SemiBold,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    Grid.SetColumn(time, 0);
                    rowGrid.Children.Add(time);

                    Border bar = CourseColorHelper.CreateCourseBar(colorIdx, 32);
                    Grid.SetColumn(bar, 1);
                    rowGrid.Children.Add(bar);

                    StackPanel info = new() { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                    info.Children.Add(UiFactory.CreateBoldText(entry.Title, 14));
                    string meta = string.Join(", ", new[] { entry.EventType, entry.Room, entry.Lecturer }.Where(s => !string.IsNullOrWhiteSpace(s)));
                    info.Children.Add(UiFactory.CreateCaptionText(meta));
                    Grid.SetColumn(info, 2);
                    rowGrid.Children.Add(info);

                    Button btn = new()
                    {
                        Style = UiFactory.GetStyle("ListRowButtonStyle"),
                        Content = rowGrid,
                        Flyout = BuildEntryFlyout(entry)
                    };
                    rows.Add(btn);
                }

                group.Children.Add(UiFactory.CreateListCard(rows));
                PnlList.Children.Add(group);
            }

            if (!anyAdded)
            {
                PnlList.Children.Add(UiFactory.CreateListCard(
                    new UIElement[] { UiFactory.CreateEmptyText("Keine Termine in dieser Woche.") }));
            }
        }

        private Flyout BuildEntryFlyout(TimetableEntry entry)
        {
            StackPanel panel = new() { Spacing = 8, MaxWidth = 320 };
            panel.Children.Add(new TextBlock
            {
                Text = entry.Title,
                Style = UiFactory.GetStyle("BodyStrongTextBlockStyle"),
                TextWrapping = TextWrapping.Wrap
            });
            panel.Children.Add(UiFactory.CreateCaptionText($"{entry.DayLabel} • {entry.StartTimeText}–{entry.EndTimeText} Uhr"));

            List<string> details = new();
            if (!string.IsNullOrWhiteSpace(entry.EventType)) details.Add($"Art: {entry.EventType}");
            if (!string.IsNullOrWhiteSpace(entry.Room)) details.Add($"Raum: {entry.Room}");
            if (!string.IsNullOrWhiteSpace(entry.Lecturer)) details.Add($"Lehrende: {entry.Lecturer}");
            details.Add($"Quelle: {entry.Source}");
            panel.Children.Add(UiFactory.CreateCaptionText(string.Join("\n", details)));

            if (!string.IsNullOrWhiteSpace(entry.CourseUrl))
            {
                panel.Children.Add(UiFactory.CreateExternalLinkSplitButton(
                    "Kurs öffnen",
                    entry.CourseUrl,
                    entry.Title,
                    (u, t, m) => OpenExternalLinkRequested?.Invoke(u, t, m)));
            }

            return new Flyout
            {
                Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
                Content = panel
            };
        }

        private static DayOfWeek GetEntryDayOfWeek(TimetableEntry e) =>
            e.DayOfWeek ?? e.NextStart?.ToLocalTime().DayOfWeek ?? DayOfWeek.Monday;

        private static int EffectiveStartMinutes(TimetableEntry e) =>
            e.StartMinutes > 0 ? e.StartMinutes : 8 * 60;

        private static int EffectiveEndMinutes(TimetableEntry e, int start) =>
            e.EndMinutes > start ? e.EndMinutes : start + 90;

        private static bool Match(TimetableEntry t, string q) =>
            string.IsNullOrWhiteSpace(q) ||
            HtmlParsingHelper.ContainsAny($"{t.Title} {t.Room} {t.EventType} {t.Lecturer}", q);

        private void ApplyMode()
        {
            BdrWeekCard.Visibility = _weekMode ? Visibility.Visible : Visibility.Collapsed;
            ScrlList.Visibility = _weekMode ? Visibility.Collapsed : Visibility.Visible;
        }

        private void ModeSelectorBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
        {
            _weekMode = sender.SelectedItem == SelWeek;
            ApplyMode();
        }

        private void BtnPrevWeek_Click(object sender, RoutedEventArgs e)
        {
            _weekOffset--;
            RenderCurrentWeek();
        }

        private void BtnThisWeek_Click(object sender, RoutedEventArgs e)
        {
            _weekOffset = 0;
            RenderCurrentWeek();
        }

        private void BtnNextWeek_Click(object sender, RoutedEventArgs e)
        {
            _weekOffset++;
            RenderCurrentWeek();
        }
    }
}
