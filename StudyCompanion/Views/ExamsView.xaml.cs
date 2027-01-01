using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using StudyCompanion.Helpers;
using StudyCompanion.Models;
using StudyCompanion.Services;

namespace StudyCompanion.Views
{
    public sealed partial class ExamsView : UserControl
    {
        public event Action<string, string, ExternalLinkMode?>? OpenExternalLinkRequested;

        private TuDashboardData _data = new();

        public ExamsView()
        {
            InitializeComponent();
            MosesSplitHost.Content = UiFactory.CreateExternalLinkSplitButton(
                "In MOSES öffnen",
                ShibbolethAuthService.MosesEntryUrl,
                "MOSES – Prüfungen",
                (u, t, m) => OpenExternalLinkRequested?.Invoke(u, t, m));
        }

        public void Render(TuDashboardData data, string searchQuery)
        {
            _data = data;
            TxtSubtitle.Text = SemesterHelper.FormatSemesterSubtitle(data.CurrentSemester);

            PnlRegistered.Children.Clear();
            var registered = data.RegisteredExams.Where(e => Match(searchQuery, e)).ToList();
            if (registered.Count == 0)
            {
                PnlRegistered.Children.Add(UiFactory.CreateListCard(
                    new UIElement[]
                    {
                        UiFactory.CreateEmptyText($"Für {data.CurrentSemester.DisplayName} wurden keine angemeldeten Prüfungen gefunden.")
                    }));
            }
            else
            {
                List<UIElement> rows = registered.Select(e => BuildExamRow(e, isRegistered: true)).ToList();
                PnlRegistered.Children.Add(UiFactory.CreateListCard(rows));
            }

            PnlUnregistered.Children.Clear();
            var unregistered = data.UnregisteredCourseExams.Where(e => Match(searchQuery, e)).ToList();
            if (unregistered.Count == 0)
            {
                PnlUnregistered.Children.Add(UiFactory.CreateListCard(
                    new UIElement[]
                    {
                        UiFactory.CreateEmptyText("Keine noch anzumeldenden Prüfungen in den aktuellen ISIS-Kursen gefunden.")
                    }));
            }
            else
            {
                List<UIElement> rows = unregistered.Select(e => BuildExamRow(e, isRegistered: false)).ToList();
                PnlUnregistered.Children.Add(UiFactory.CreateListCard(rows));
            }
        }

        private UIElement BuildExamRow(ExamItem exam, bool isRegistered)
        {
            int colorIdx = CourseColorHelper.GetColorIndex(exam.CourseName, _data);

            Grid outer = new() { ColumnSpacing = 4, MinHeight = 56 };
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Grid mainContent = new() { ColumnSpacing = 12 };
            mainContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            mainContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            mainContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Border bar = CourseColorHelper.CreateCourseBar(colorIdx, 34);
            Grid.SetColumn(bar, 0);
            mainContent.Children.Add(bar);

            StackPanel left = new() { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(UiFactory.CreateBoldText(exam.Title, 14));
            List<string> meta = new() { exam.ExamType };
            if (!string.IsNullOrWhiteSpace(exam.Room)) meta.Add(exam.Room);
            if (exam.EctsCredits.HasValue) meta.Add($"{exam.EctsCredits} LP");
            if (!isRegistered) meta.Add("Aus ISIS-Kurs");
            left.Children.Add(UiFactory.CreateCaptionText(string.Join(", ", meta)));
            Grid.SetColumn(left, 1);
            mainContent.Children.Add(left);

            StackPanel right = new() { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(new TextBlock
            {
                Text = exam.DateText,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Right
            });
            string nextDeadline = isRegistered
                ? $"Abmeldefrist: {exam.WithdrawDeadlineText}"
                : $"Anmeldefrist: {exam.RegistrationDeadlineText}";
            right.Children.Add(new TextBlock
            {
                Text = nextDeadline,
                Style = UiFactory.GetStyle("SecondaryCaptionTextBlockStyle"),
                HorizontalAlignment = HorizontalAlignment.Right
            });
            Grid.SetColumn(right, 2);
            mainContent.Children.Add(right);

            MenuFlyout menu = UiFactory.CreateLinkContextMenu(
                exam.Url,
                exam.Title,
                (u, t, m) => OpenExternalLinkRequested?.Invoke(u, t, m));

            Button rowBtn = new()
            {
                Style = UiFactory.GetStyle("ListRowButtonStyle"),
                Content = mainContent,
                ContextFlyout = menu
            };
            ToolTipService.SetToolTip(
                rowBtn,
                $"{exam.Title}\n" +
                $"Termin: {exam.DateText}\n" +
                (isRegistered ? "" : $"Anmeldefrist: {exam.RegistrationDeadlineText}\n") +
                $"Abmeldefrist: {exam.WithdrawDeadlineText}\n" +
                $"Zweittermin: {exam.SecondAttemptDateText}");

            rowBtn.Click += (_, _) =>
            {
                if (!string.IsNullOrWhiteSpace(exam.Url))
                {
                    OpenExternalLinkRequested?.Invoke(exam.Url, exam.Title, null);
                }
            };

            Grid.SetColumn(rowBtn, 0);
            outer.Children.Add(rowBtn);

            Button moreBtn = UiFactory.CreateMoreActionsButton(menu, $"Weitere Aktionen für {exam.Title}");
            moreBtn.Margin = new Thickness(0, 0, 8, 0);
            Grid.SetColumn(moreBtn, 1);
            outer.Children.Add(moreBtn);

            return outer;
        }

        private static bool Match(string q, ExamItem e) =>
            string.IsNullOrWhiteSpace(q) ||
            HtmlParsingHelper.ContainsAny($"{e.Title} {e.ExamType} {e.Status} {e.Room} {e.DateText}", q);
    }
}
