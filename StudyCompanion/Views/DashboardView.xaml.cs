using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using StudyCompanion.Helpers;
using StudyCompanion.Models;

namespace StudyCompanion.Views
{
    public sealed partial class DashboardView : UserControl
    {
        private static readonly CultureInfo GermanCulture = CultureInfo.GetCultureInfo("de-DE");

        public event Action<string>? NavigateRequested;
        public event Action<string, string, ExternalLinkMode?>? OpenExternalLinkRequested;
        public event Action<string, bool>? AssignmentCompletedToggled;

        private bool _isStacked;

        private sealed record BandEvent(
            string ShortTitle,
            string FullTitle,
            string CourseName,
            DateTimeOffset Date,
            string Url,
            string TargetSection);

        public DashboardView()
        {
            InitializeComponent();
        }

        public void Render(TuDashboardData data, string searchQuery)
        {
            DateTime today = DateTime.Today;
            string dateHeading = today.ToString("dddd, d. MMMM", GermanCulture);
            if (dateHeading.Length > 0)
            {
                dateHeading = char.ToUpper(dateHeading[0], GermanCulture) + dateHeading[1..];
            }

            TxtPageTitle.Text = dateHeading;
            TxtPageSubtitle.Text = SemesterHelper.FormatSemesterSubtitle(data.CurrentSemester, DateTimeOffset.Now);

            RenderThreeWeekBand(data, searchQuery, today);
            RenderNextAssignments(data, searchQuery, today);
            RenderNextDayTimetable(data, searchQuery, today);
        }

        private void ContentStack_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            bool shouldStack = e.NewSize.Width < 760;
            if (shouldStack == _isStacked)
            {
                return;
            }

            _isStacked = shouldStack;
            if (_isStacked)
            {
                ColLeft.Width = new GridLength(1, GridUnitType.Star);
                ColRight.Width = new GridLength(0);
                Grid.SetRow(PnlNextDayGroup, 1);
                Grid.SetColumn(PnlNextDayGroup, 0);
            }
            else
            {
                ColLeft.Width = new GridLength(3, GridUnitType.Star);
                ColRight.Width = new GridLength(2, GridUnitType.Star);
                Grid.SetRow(PnlNextDayGroup, 0);
                Grid.SetColumn(PnlNextDayGroup, 1);
            }
        }

        private void RenderThreeWeekBand(TuDashboardData data, string searchQuery, DateTime today)
        {
            BandHostGrid.Children.Clear();
            BandHostGrid.ColumnDefinitions.Clear();
            for (int i = 0; i < BandLayout.Tage; i++)
            {
                BandHostGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }

            // Collect events within next 21 days
            List<BandEvent> bandEvents = new();
            DateTime windowEnd = today.AddDays(BandLayout.Tage);

            foreach (AssignmentItem a in data.Assignments.Where(a => a.IsOpen && a.DueDate.HasValue))
            {
                DateTime local = a.DueDate!.Value.ToLocalTime().Date;
                if (local >= today && local < windowEnd && Match(searchQuery, a.Title, a.CourseName))
                {
                    bandEvents.Add(new BandEvent(a.Title, a.Title, a.CourseName, a.DueDate.Value.ToLocalTime(), a.Url, NavKeys.Abgaben));
                }
            }

            foreach (ExamItem e in data.RegisteredExams.Where(e => e.ExamDate.HasValue))
            {
                DateTime local = e.ExamDate!.Value.ToLocalTime().Date;
                if (local >= today && local < windowEnd && Match(searchQuery, e.Title, e.CourseName, e.ExamType))
                {
                    bandEvents.Add(new BandEvent($"Prüfung: {e.Title}", $"{e.ExamType}: {e.Title}", e.CourseName, e.ExamDate.Value.ToLocalTime(), e.Url, NavKeys.Pruefungen));
                }
            }

            foreach (ExamItem e in data.UnregisteredCourseExams)
            {
                if (HtmlParsingHelper.TryParseGermanDate(e.RegistrationDeadlineText, out DateTimeOffset regDate))
                {
                    DateTime local = regDate.ToLocalTime().Date;
                    if (local >= today && local < windowEnd && Match(searchQuery, e.Title, e.CourseName))
                    {
                        bandEvents.Add(new BandEvent($"Anmeldung: {e.Title}", $"Prüfungsanmeldung: {e.Title}", e.CourseName, regDate.ToLocalTime(), e.Url, NavKeys.Pruefungen));
                    }
                }
            }

            List<BandPlatz> placements = BandLayout.Berechne(
                bandEvents.Select(ev => ev.Date.DateTime).ToList(),
                today);

            // Shade weekend columns spanning both rows
            for (int dayOffset = 0; dayOffset < BandLayout.Tage; dayOffset++)
            {
                DateTime d = today.AddDays(dayOffset);
                if (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
                {
                    Border weekendBg = new()
                    {
                        Style = UiFactory.GetStyle("WeekendCellBorderStyle"),
                        CornerRadius = new CornerRadius(4),
                        Margin = new Thickness(1, -4, 1, -4),
                        IsHitTestVisible = false
                    };
                    Grid.SetColumn(weekendBg, dayOffset);
                    Grid.SetRow(weekendBg, 0);
                    Grid.SetRowSpan(weekendBg, 2);
                    BandHostGrid.Children.Add(weekendBg);
                }
            }

            // Day header strip
            for (int dayOffset = 0; dayOffset < BandLayout.Tage; dayOffset++)
            {
                DateTime d = today.AddDays(dayOffset);
                string weekdayShort = d.ToString("ddd", GermanCulture).TrimEnd('.');
                if (weekdayShort.Length > 2) weekdayShort = weekdayShort[..2];

                StackPanel col = new()
                {
                    Spacing = 4,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Padding = new Thickness(0, 2, 0, 2)
                };
                col.Children.Add(new TextBlock
                {
                    Text = weekdayShort,
                    Style = UiFactory.GetStyle("SecondaryCaptionTextBlockStyle"),
                    HorizontalAlignment = HorizontalAlignment.Center
                });

                if (dayOffset == 0)
                {
                    col.Children.Add(new Border
                    {
                        Style = UiFactory.GetStyle("TodayBadgeBorderStyle"),
                        Child = new TextBlock
                        {
                            Text = d.Day.ToString(CultureInfo.InvariantCulture),
                            Style = UiFactory.GetStyle("TodayBadgeTextStyle")
                        }
                    });
                }
                else
                {
                    col.Children.Add(new TextBlock
                    {
                        Text = d.Day.ToString(CultureInfo.InvariantCulture),
                        FontSize = 12,
                        FontWeight = d.Day == 1 ? FontWeights.SemiBold : FontWeights.Normal,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Padding = new Thickness(0, 1, 0, 1)
                    });
                }

                ToolTipService.SetToolTip(col, d.ToString("dddd, d. MMMM yyyy", GermanCulture));
                Grid.SetColumn(col, dayOffset);
                Grid.SetRow(col, 0);
                BandHostGrid.Children.Add(col);
            }

            // Flags grid in Row 1 spanning all 21 columns
            if (placements.Count == 0)
            {
                TextBlock empty = new()
                {
                    Text = "Keine Fristen oder Prüfungen in den nächsten drei Wochen.",
                    Style = UiFactory.GetStyle("SecondaryCaptionTextBlockStyle"),
                    Margin = new Thickness(4, 4, 4, 2)
                };
                Grid.SetRow(empty, 1);
                Grid.SetColumn(empty, 0);
                Grid.SetColumnSpan(empty, BandLayout.Tage);
                BandHostGrid.Children.Add(empty);
                return;
            }

            Grid flagsGrid = new() { RowSpacing = 6 };
            for (int i = 0; i < BandLayout.Tage; i++)
            {
                flagsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }

            int rowCount = placements.Max(p => p.Zeile) + 1;
            for (int r = 0; r < rowCount; r++)
            {
                flagsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }

            foreach (BandPlatz p in placements)
            {
                BandEvent ev = bandEvents[p.Index];
                int colorIdx = CourseColorHelper.GetColorIndex(ev.CourseName, data);

                Button flagBtn = new()
                {
                    Style = CourseColorHelper.GetBandFlagStyle(colorIdx, p.NachLinks),
                    Margin = new Thickness(1, 0, 1, 0),
                    Content = new TextBlock
                    {
                        Text = ev.ShortTitle,
                        FontSize = 12,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        HorizontalAlignment = p.NachLinks ? HorizontalAlignment.Right : HorizontalAlignment.Left
                    }
                };

                ToolTipService.SetToolTip(
                    flagBtn,
                    $"{ev.FullTitle}\n{ev.CourseName} • {ev.Date.ToString("ddd, d. MMM, HH:mm", GermanCulture)} Uhr");

                flagBtn.Click += (_, _) =>
                {
                    if (!string.IsNullOrWhiteSpace(ev.Url) && ev.TargetSection == NavKeys.Abgaben)
                    {
                        OpenExternalLinkRequested?.Invoke(ev.Url, ev.FullTitle, null);
                    }
                    else
                    {
                        NavigateRequested?.Invoke(ev.TargetSection);
                    }
                };

                if (!string.IsNullOrWhiteSpace(ev.Url))
                {
                    flagBtn.ContextFlyout = UiFactory.CreateLinkContextMenu(
                        ev.Url,
                        ev.FullTitle,
                        (u, t, m) => OpenExternalLinkRequested?.Invoke(u, t, m));
                }

                Grid.SetRow(flagBtn, p.Zeile);
                Grid.SetColumn(flagBtn, p.Spalte);
                Grid.SetColumnSpan(flagBtn, BandLayout.Breite);
                flagsGrid.Children.Add(flagBtn);
            }

            Grid.SetRow(flagsGrid, 1);
            Grid.SetColumn(flagsGrid, 0);
            Grid.SetColumnSpan(flagsGrid, BandLayout.Tage);
            BandHostGrid.Children.Add(flagsGrid);
        }

        private void RenderNextAssignments(TuDashboardData data, string searchQuery, DateTime today)
        {
            PnlNextAssignmentsGroup.Children.Clear();
            PnlNextAssignmentsGroup.Children.Add(UiFactory.CreateGroupHeaderButton(
                "Als Nächstes abgeben",
                () => NavigateRequested?.Invoke(NavKeys.Abgaben)));

            var open = data.Assignments
                .Where(a => a.IsOpen && Match(searchQuery, a.Title, a.CourseName))
                .OrderBy(a => a.DueDate ?? DateTimeOffset.MaxValue)
                .Take(5)
                .ToList();

            if (open.Count == 0)
            {
                PnlNextAssignmentsGroup.Children.Add(UiFactory.CreateListCard(
                    new UIElement[] { UiFactory.CreateEmptyText("Keine offenen Abgaben.") }));
                return;
            }

            List<UIElement> rows = new();
            foreach (AssignmentItem a in open)
            {
                int colorIdx = CourseColorHelper.GetColorIndex(a.CourseName, data);
                bool isUrgent = a.DueDate.HasValue && a.DueDate.Value.ToLocalTime().Date <= today;

                Grid rowGrid = new() { ColumnSpacing = 12 };
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                Border bar = CourseColorHelper.CreateCourseBar(colorIdx, 32);
                Grid.SetColumn(bar, 0);
                rowGrid.Children.Add(bar);

                StackPanel text = new() { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                text.Children.Add(UiFactory.CreateBoldText(a.Title, 14));
                if (!string.IsNullOrWhiteSpace(a.CourseName))
                {
                    text.Children.Add(UiFactory.CreateCaptionText(a.CourseName));
                }
                Grid.SetColumn(text, 1);
                rowGrid.Children.Add(text);

                TextBlock dueLabel = new()
                {
                    Text = FormatCompactDue(a, today),
                    Style = UiFactory.GetStyle(isUrgent ? "CriticalCaptionTextStyle" : "SecondaryCaptionTextBlockStyle"),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(dueLabel, 2);
                rowGrid.Children.Add(dueLabel);

                Button rowBtn = new()
                {
                    Style = UiFactory.GetStyle("ListRowButtonStyle"),
                    Content = rowGrid
                };
                rowBtn.Click += (_, _) =>
                {
                    if (!string.IsNullOrWhiteSpace(a.Url))
                    {
                        OpenExternalLinkRequested?.Invoke(a.Url, a.Title, null);
                    }
                    else
                    {
                        NavigateRequested?.Invoke(NavKeys.Abgaben);
                    }
                };

                MenuFlyoutItem markDone = new()
                {
                    Text = "Als erledigt markieren",
                    Icon = UiFactory.CreateFontIcon("\uE73E", 14)
                };
                markDone.Click += (_, _) => AssignmentCompletedToggled?.Invoke(a.Id, true);
                rowBtn.ContextFlyout = UiFactory.CreateLinkContextMenu(
                    a.Url,
                    a.Title,
                    (u, t, m) => OpenExternalLinkRequested?.Invoke(u, t, m),
                    markDone);

                rows.Add(rowBtn);
            }

            PnlNextAssignmentsGroup.Children.Add(UiFactory.CreateListCard(rows));
        }

        private void RenderNextDayTimetable(TuDashboardData data, string searchQuery, DateTime today)
        {
            PnlNextDayGroup.Children.Clear();
            int nowMinutes = (DateTime.Now.Hour * 60) + DateTime.Now.Minute;

            var filtered = data.Timetable
                .Where(t => Match(searchQuery, t.Title, t.Room, t.EventType))
                .ToList();

            string headerTitle = "Termine";
            List<TimetableEntry> dayEntries = new();

            if (filtered.Count > 0)
            {
                for (int offset = 0; offset < 21; offset++)
                {
                    DateTime candidateDate = today.AddDays(offset);
                    var matching = filtered
                        .Where(t => IsEntryOnDate(t, candidateDate))
                        .Where(t => offset > 0 || t.EndMinutes == 0 || t.EndMinutes > nowMinutes)
                        .OrderBy(t => t.StartMinutes)
                        .ToList();

                    if (matching.Count > 0)
                    {
                        dayEntries = matching;
                        if (offset == 0)
                        {
                            headerTitle = "Heute";
                        }
                        else
                        {
                            string formatted = candidateDate.ToString("dddd, d. MMMM", GermanCulture);
                            headerTitle = formatted.Length > 0
                                ? char.ToUpper(formatted[0], GermanCulture) + formatted[1..]
                                : formatted;
                        }
                        break;
                    }
                }
            }

            PnlNextDayGroup.Children.Add(UiFactory.CreateGroupHeaderButton(
                headerTitle,
                () => NavigateRequested?.Invoke(NavKeys.Plan)));

            if (dayEntries.Count == 0)
            {
                PnlNextDayGroup.Children.Add(UiFactory.CreateListCard(
                    new UIElement[] { UiFactory.CreateEmptyText("Keine anstehenden Termine gefunden.") }));
                return;
            }

            List<UIElement> rows = new();
            foreach (TimetableEntry t in dayEntries)
            {
                int colorIdx = CourseColorHelper.GetColorIndex(t.Title, data);

                Grid rowGrid = new() { ColumnSpacing = 12 };
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                StackPanel time = new() { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
                time.Children.Add(new TextBlock
                {
                    Text = t.StartTimeText,
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold
                });
                time.Children.Add(UiFactory.CreateCaptionText(t.EndTimeText));
                Grid.SetColumn(time, 0);
                rowGrid.Children.Add(time);

                Border bar = CourseColorHelper.CreateCourseBar(colorIdx, 32);
                Grid.SetColumn(bar, 1);
                rowGrid.Children.Add(bar);

                StackPanel info = new() { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                info.Children.Add(UiFactory.CreateBoldText(t.Title, 14));
                string meta = string.IsNullOrWhiteSpace(t.Room) ? t.EventType : $"{t.EventType}, {t.Room}";
                info.Children.Add(UiFactory.CreateCaptionText(meta));
                Grid.SetColumn(info, 2);
                rowGrid.Children.Add(info);

                Button rowBtn = new()
                {
                    Style = UiFactory.GetStyle("ListRowButtonStyle"),
                    Content = rowGrid
                };
                rowBtn.Click += (_, _) => NavigateRequested?.Invoke(NavKeys.Plan);

                if (!string.IsNullOrWhiteSpace(t.CourseUrl))
                {
                    rowBtn.ContextFlyout = UiFactory.CreateLinkContextMenu(
                        t.CourseUrl,
                        t.Title,
                        (u, title, m) => OpenExternalLinkRequested?.Invoke(u, title, m));
                }

                rows.Add(rowBtn);
            }

            PnlNextDayGroup.Children.Add(UiFactory.CreateListCard(rows));
        }

        private static bool IsEntryOnDate(TimetableEntry entry, DateTime targetDate)
        {
            if (entry.IsRecurringWeekly)
            {
                return entry.DayOfWeek == targetDate.DayOfWeek;
            }

            return entry.NextStart.HasValue && entry.NextStart.Value.ToLocalTime().Date == targetDate.Date;
        }

        private static string FormatCompactDue(AssignmentItem a, DateTime today)
        {
            if (!a.DueDate.HasValue)
            {
                return string.IsNullOrWhiteSpace(a.DueText) ? "Kein Datum" : a.DueText;
            }

            DateTime local = a.DueDate.Value.ToLocalTime().DateTime;
            if (local.Date == today) return $"Heute, {local:HH:mm}";
            if (local.Date == today.AddDays(1)) return $"Morgen, {local:HH:mm}";
            if (local.Date < today) return $"Überfällig ({local.ToString("d. MMM", GermanCulture)})";
            return local.ToString("ddd, d. MMM", GermanCulture);
        }

        private static bool Match(string q, params string?[] fields) =>
            string.IsNullOrWhiteSpace(q) ||
            fields.Any(f => !string.IsNullOrWhiteSpace(f) && f.Contains(q, StringComparison.OrdinalIgnoreCase));
    }
}
