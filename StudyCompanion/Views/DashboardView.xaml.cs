using System;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using StudyCompanion.Helpers;
using StudyCompanion.Models;

namespace StudyCompanion.Views
{
    public sealed partial class DashboardView : UserControl
    {
        public event Action<string>? NavigateRequested;
        public event Action<DocumentItem>? OpenDocumentRequested;
        public event Action<MailSummary>? OpenMailRequested;
        public event Action<string, int>? AssignmentProgressChanged;

        private TuDashboardData _data = new();

        public DashboardView()
        {
            InitializeComponent();
        }

        public void Render(TuDashboardData data, string searchQuery)
        {
            _data = data;
            UpdateCountdown();

            var openAssignments = data.Assignments.Where(a => !a.IsSubmitted).ToList();
            TxtKpiAssignmentsCount.Text = $"{openAssignments.Count} offen";
            TxtKpiAssignmentsNext.Text = openAssignments.FirstOrDefault() is { } na
                ? $"Nächste: {na.Title} • {na.DueText}"
                : "Keine offenen Abgaben";

            TxtKpiExamsCount.Text = $"{data.RegisteredExams.Count} angemeldet";
            TxtKpiExamsNext.Text = data.RegisteredExams.FirstOrDefault() is { } ne
                ? $"Nächste: {ne.DateText}"
                : $"{data.UnregisteredCourseExams.Count} ggf. noch anzumelden";

            TxtKpiMailCount.Text = $"{data.UnreadMailCount} ungelesen";
            TxtKpiMailLatest.Text = data.Mails.FirstOrDefault() is { } lm
                ? lm.Subject
                : (data.WebmailConnected ? "Posteingang leer" : "Passwort für IMAP erforderlich");

            // ECTS summary banner
            EctsSummary es = data.EctsSummary;
            TxtEctsSummary.Text = $"{es.EarnedCredits} / {es.TargetCredits} LP ({es.ProgressPercent:F0}%)";
            PrgEcts.Value = es.ProgressPercent;
            TxtEctsMeta.Text = $"Laufend: {es.InProgressCredits} LP • Verbleibend: {es.RemainingCredits} LP • Nach aktuellem Semester: {es.RemainingAfterCurrentSemester} LP";

            // Timetable
            PnlTimetable.Children.Clear();
            var timetable = data.Timetable.Where(t => Match(searchQuery, t.Title, t.Room, t.EventType)).Take(4).ToList();
            if (timetable.Count == 0)
            {
                PnlTimetable.Children.Add(UiFactory.CreateEmptyText("Keine Termine gefunden."));
            }
            else
            {
                foreach (var t in timetable)
                {
                    StackPanel card = UiFactory.CreateInnerCard();
                    card.Children.Add(UiFactory.CreateBoldText($"{t.StartTimeText}–{t.EndTimeText} • {t.Title}", 13));
                    card.Children.Add(UiFactory.CreateCaptionText($"{t.DayLabel} • {t.Room} • {t.Source}"));
                    PnlTimetable.Children.Add(card);
                }
            }

            // Assignments
            PnlAssignments.Children.Clear();
            var assigns = data.Assignments.Where(a => Match(searchQuery, a.Title, a.CourseName)).Take(4).ToList();
            if (assigns.Count == 0)
            {
                PnlAssignments.Children.Add(UiFactory.CreateEmptyText("Keine anstehenden ISIS-Abgaben."));
            }
            else
            {
                foreach (var a in assigns)
                {
                    StackPanel card = UiFactory.CreateInnerCard();
                    card.Children.Add(UiFactory.CreateBoldText(a.Title, 13));
                    TextBlock status = UiFactory.CreateCaptionText($"{a.DueText} • {a.CourseName} • {a.StatusText}");
                    card.Children.Add(status);
                    Slider slider = new() { Minimum = 0, Maximum = 100, Value = a.ProgressPercent };
                    slider.ValueChanged += (_, args) =>
                    {
                        int pct = (int)Math.Round(args.NewValue);
                        string label = pct >= 100 ? "Abgeschlossen" : pct > 0 ? $"In Bearbeitung ({pct}%)" : "Offen";
                        status.Text = $"{a.DueText} • {a.CourseName} • {label}";
                        AssignmentProgressChanged?.Invoke(a.Id, pct);
                    };
                    card.Children.Add(slider);
                    PnlAssignments.Children.Add(card);
                }
            }

            // Exams (current semester)
            TxtExamsHeader.Text = $"Prüfungen ({data.CurrentSemester.ShortCode})";
            PnlExams.Children.Clear();
            var reg = data.RegisteredExams.Where(e => Match(searchQuery, e.Title, e.Status, e.Room)).Take(3).ToList();
            if (reg.Count > 0)
            {
                foreach (var e in reg)
                {
                    StackPanel card = UiFactory.CreateInnerCard();
                    card.Children.Add(UiFactory.CreateBoldText(e.Title, 13));
                    card.Children.Add(UiFactory.CreateCaptionText($"Termin: {e.DateText} • Abmeldefrist: {e.WithdrawDeadlineText}"));
                    PnlExams.Children.Add(card);
                }
            }
            else
            {
                PnlExams.Children.Add(UiFactory.CreateEmptyText(
                    $"Keine angemeldeten Prüfungen für {data.CurrentSemester.ShortCode}. " +
                    $"{data.UnregisteredCourseExams.Count} Kurs(e) zur Prüfungsvorbereitung erkannt."));
            }

            // Documents (jump directly into native PDF viewer!)
            PnlDocuments.Children.Clear();
            var docs = data.Documents.Where(d => Match(searchQuery, d.Title, d.CourseName)).Take(4).ToList();
            if (docs.Count == 0)
            {
                PnlDocuments.Children.Add(UiFactory.CreateEmptyText("Keine ISIS-Dokumente gefunden."));
            }
            else
            {
                foreach (var d in docs)
                {
                    Grid row = new() { ColumnSpacing = 8 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    StackPanel info = new();
                    info.Children.Add(new TextBlock { Text = d.Title, TextTrimming = TextTrimming.CharacterEllipsis });
                    info.Children.Add(UiFactory.CreateCaptionText($"{d.CourseName} • {d.FileSizeText}"));
                    Grid.SetColumn(info, 0);
                    row.Children.Add(info);

                    Button btn = new() { Content = "Ansehen", VerticalAlignment = VerticalAlignment.Center };
                    btn.Click += (_, _) => OpenDocumentRequested?.Invoke(d);
                    Grid.SetColumn(btn, 1);
                    row.Children.Add(btn);
                    PnlDocuments.Children.Add(row);
                }
            }

            // Webmail (jump directly into native mail reader!)
            PnlWebmail.Children.Clear();
            var mails = data.Mails.Where(m => Match(searchQuery, m.Subject, m.From)).Take(3).ToList();
            if (mails.Count == 0)
            {
                PnlWebmail.Children.Add(UiFactory.CreateEmptyText(
                    data.WebmailConnected ? "Posteingang leer." : "Webmail (IMAP) nicht verbunden."));
            }
            else
            {
                foreach (var m in mails)
                {
                    Grid row = new() { ColumnSpacing = 8 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                    if (m.IsUnread)
                    {
                        InfoBadge dot = new()
                        {
                            VerticalAlignment = VerticalAlignment.Center,
                            Width = 8,
                            Height = 8
                        };
                        Grid.SetColumn(dot, 0);
                        row.Children.Add(dot);
                    }

                    StackPanel text = new();
                    text.Children.Add(UiFactory.CreateBoldText(m.Subject, 12));
                    text.Children.Add(UiFactory.CreateCaptionText($"{m.From} • {m.DateText}"));
                    Grid.SetColumn(text, 1);
                    row.Children.Add(text);

                    Button btn = new()
                    {
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                        Padding = new Thickness(10, 8, 10, 8),
                        Content = row
                    };
                    btn.Click += (_, _) => OpenMailRequested?.Invoke(m);
                    PnlWebmail.Children.Add(btn);
                }
            }
        }

        public void UpdateCountdown()
        {
            DateTimeOffset now = DateTimeOffset.Now;
            TimetableEntry? next = _data.Timetable
                .Where(t => t.NextEnd.HasValue ? t.NextEnd.Value >= now : t.NextStart.HasValue)
                .OrderBy(t => t.NextStart ?? DateTimeOffset.MaxValue)
                .FirstOrDefault() ?? _data.Timetable.FirstOrDefault();

            if (next is null)
            {
                TxtKpiNextTitle.Text = "Keine Termine";
                TxtKpiNextMeta.Text = "—";
                PrgNextLecture.Value = 0;
                TxtLectureCountdown.Text = "—";
                return;
            }

            TxtKpiNextTitle.Text = next.Title;
            TxtKpiNextMeta.Text = $"{next.DayLabel} {next.StartTimeText}–{next.EndTimeText}" +
                                  (string.IsNullOrWhiteSpace(next.Room) ? "" : $" • {next.Room}");

            if (!next.NextStart.HasValue)
            {
                TxtLectureCountdown.Text = next.DayLabel;
                PrgNextLecture.Value = 0;
                return;
            }

            TimeSpan until = next.NextStart.Value - now;
            if (until.TotalMinutes <= 0 && next.NextEnd.HasValue && next.NextEnd.Value > now)
            {
                TxtLectureCountdown.Text = "Läuft gerade";
                PrgNextLecture.Value = 100;
            }
            else if (until.TotalMinutes < 60)
            {
                int mins = Math.Max(1, (int)Math.Ceiling(until.TotalMinutes));
                TxtLectureCountdown.Text = $"Beginnt in {mins} Min";
                PrgNextLecture.Value = Math.Clamp(100 - mins, 5, 100);
            }
            else if (until.TotalHours < 24)
            {
                TxtLectureCountdown.Text = $"Beginnt in {Math.Round(until.TotalHours)} Std.";
                PrgNextLecture.Value = Math.Clamp(100 - (until.TotalHours * 4), 5, 95);
            }
            else
            {
                TxtLectureCountdown.Text = $"In {Math.Max(1, (int)Math.Round(until.TotalDays))} Tagen";
                PrgNextLecture.Value = 10;
            }
        }

        private static bool Match(string q, params string?[] fields) =>
            string.IsNullOrWhiteSpace(q) ||
            fields.Any(f => !string.IsNullOrWhiteSpace(f) && f.Contains(q, StringComparison.OrdinalIgnoreCase));

        private void BtnOpenEcts_Click(object sender, RoutedEventArgs e) => NavigateRequested?.Invoke("ECTS & Fortschritt");
        private void BtnOpenTimetable_Click(object sender, RoutedEventArgs e) => NavigateRequested?.Invoke("Stundenplan & MOSES");
        private void BtnOpenAssignments_Click(object sender, RoutedEventArgs e) => NavigateRequested?.Invoke("Abgaben & Aufgaben");
        private void BtnOpenExams_Click(object sender, RoutedEventArgs e) => NavigateRequested?.Invoke("Prüfungen & Klausuren");
        private void BtnOpenDocuments_Click(object sender, RoutedEventArgs e) => NavigateRequested?.Invoke("PDFs & Dokumente");
        private void BtnOpenWebmail_Click(object sender, RoutedEventArgs e) => NavigateRequested?.Invoke("TU-Webmail");
    }
}

