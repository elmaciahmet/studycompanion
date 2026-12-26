using System;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using StudyCompanion.Helpers;
using StudyCompanion.Models;
using StudyCompanion.Services;

namespace StudyCompanion.Views
{
    public sealed partial class ExamsView : UserControl
    {
        public event Action<string, string>? OpenUrlRequested;

        public ExamsView()
        {
            InitializeComponent();
        }

        public void Render(TuDashboardData data, string searchQuery)
        {
            TxtSemesterHeader.Text = $"Prüfungen & Klausuren – {data.CurrentSemester.DisplayName}";

            // 1. Registered exams for current semester
            PnlRegistered.Children.Clear();
            var registered = data.RegisteredExams
                .Where(e => Match(searchQuery, e))
                .ToList();

            if (registered.Count == 0)
            {
                PnlRegistered.Children.Add(UiFactory.CreateCardWrapper(
                    UiFactory.CreateEmptyText(
                        $"Für {data.CurrentSemester.DisplayName} wurden keine angemeldeten Prüfungen gefunden.")));
            }
            else
            {
                foreach (ExamItem exam in registered)
                {
                    PnlRegistered.Children.Add(BuildRegisteredCard(exam));
                }
            }

            // 2. Unregistered exams from current ISIS courses
            PnlUnregistered.Children.Clear();
            var unregistered = data.UnregisteredCourseExams
                .Where(e => Match(searchQuery, e))
                .ToList();

            if (unregistered.Count == 0)
            {
                PnlUnregistered.Children.Add(UiFactory.CreateCardWrapper(
                    UiFactory.CreateEmptyText(
                        "Keine noch anzumeldenden Prüfungen in den aktuellen ISIS-Kursen gefunden.")));
            }
            else
            {
                foreach (ExamItem exam in unregistered)
                {
                    PnlUnregistered.Children.Add(BuildUnregisteredCard(exam));
                }
            }
        }

        private UIElement BuildRegisteredCard(ExamItem exam)
        {
            StackPanel card = UiFactory.CreateCardPanel();
            Grid top = new() { ColumnSpacing = 8 };
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel titleStack = new() { Spacing = 2 };
            titleStack.Children.Add(UiFactory.CreateBoldText(exam.Title));
            titleStack.Children.Add(UiFactory.CreateCaptionText($"{exam.ExamType} • Status: {exam.Status}" +
                (string.IsNullOrWhiteSpace(exam.Room) ? "" : $" • Raum: {exam.Room}")));
            Grid.SetColumn(titleStack, 0);
            top.Children.Add(titleStack);

            Border badge = UiFactory.CreateBadge("Angemeldet", "SystemFillColorSuccessBackgroundBrush", "SystemFillColorSuccessBrush");
            Grid.SetColumn(badge, 1);
            top.Children.Add(badge);
            card.Children.Add(top);

            Grid dates = new() { ColumnSpacing = 14 };
            dates.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            dates.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            dates.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            AddDateBox(dates, 0, "Prüfungsdatum", exam.DateText);
            AddDateBox(dates, 1, "Abmeldefrist", exam.WithdrawDeadlineText);
            AddDateBox(dates, 2, "Zweittermin", exam.SecondAttemptDateText);
            card.Children.Add(dates);

            return card;
        }

        private UIElement BuildUnregisteredCard(ExamItem exam)
        {
            StackPanel card = UiFactory.CreateCardPanel();
            Grid top = new() { ColumnSpacing = 8 };
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel titleStack = new() { Spacing = 2 };
            titleStack.Children.Add(UiFactory.CreateBoldText(exam.Title));
            titleStack.Children.Add(UiFactory.CreateCaptionText($"Aus aktuellem ISIS-Kurs • {exam.ExamType}" +
                (exam.EctsCredits.HasValue ? $" • {exam.EctsCredits} LP" : "")));
            Grid.SetColumn(titleStack, 0);
            top.Children.Add(titleStack);

            Border badge = UiFactory.CreateBadge("Nicht angemeldet", "SystemFillColorCautionBackgroundBrush", "SystemFillColorCautionBrush");
            Grid.SetColumn(badge, 1);
            top.Children.Add(badge);
            card.Children.Add(top);

            Grid dates = new() { ColumnSpacing = 12 };
            dates.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            dates.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            dates.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            dates.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            AddDateBox(dates, 0, "Anmeldefrist", exam.RegistrationDeadlineText);
            AddDateBox(dates, 1, "Prüfungsdatum", exam.DateText);
            AddDateBox(dates, 2, "Abmeldefrist", exam.WithdrawDeadlineText);
            AddDateBox(dates, 3, "Zweittermin", exam.SecondAttemptDateText);
            card.Children.Add(dates);

            if (!string.IsNullOrWhiteSpace(exam.Url))
            {
                Button btnCourse = new() { Content = "ISIS-Kurs prüfen", HorizontalAlignment = HorizontalAlignment.Right };
                btnCourse.Click += (_, _) => OpenUrlRequested?.Invoke(exam.Url, exam.Title);
                card.Children.Add(btnCourse);
            }

            return card;
        }

        private static void AddDateBox(Grid grid, int col, string label, string value)
        {
            StackPanel box = UiFactory.CreateInnerCard();
            box.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 11,
                Foreground = UiFactory.GetThemeBrush("TextFillColorSecondaryBrush")
            });
            box.Children.Add(new TextBlock { Text = value, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            Grid.SetColumn(box, col);
            grid.Children.Add(box);
        }

        private static bool Match(string q, ExamItem e) =>
            string.IsNullOrWhiteSpace(q) ||
            HtmlParsingHelper.ContainsAny($"{e.Title} {e.ExamType} {e.Status} {e.Room} {e.DateText}", q);

        private void BtnOpenMoses_Click(object sender, RoutedEventArgs e) =>
            OpenUrlRequested?.Invoke(ShibbolethAuthService.MosesEntryUrl, "MOSES – Prüfungen");
    }
}

