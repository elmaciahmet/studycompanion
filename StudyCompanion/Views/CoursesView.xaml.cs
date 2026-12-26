using System;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using StudyCompanion.Helpers;
using StudyCompanion.Models;

namespace StudyCompanion.Views
{
    public sealed partial class CoursesView : UserControl
    {
        public event Action<DocumentItem>? OpenDocumentRequested;
        public event Action<string, string>? OpenUrlRequested;

        private TuDashboardData _data = new();

        public CoursesView()
        {
            InitializeComponent();
        }

        public void Render(TuDashboardData data, string searchQuery)
        {
            _data = data;
            PnlCourseList.Children.Clear();

            var courses = data.Courses
                .Where(c => string.IsNullOrWhiteSpace(searchQuery) ||
                            HtmlParsingHelper.ContainsAny($"{c.FullName} {c.ShortName} {c.Category}", searchQuery))
                .OrderByDescending(c => c.IsCurrentSemester)
                .ThenBy(c => c.FullName)
                .ToList();

            if (courses.Count == 0)
            {
                PnlCourseList.Children.Add(UiFactory.CreateEmptyText("Keine eingeschriebenen ISIS-Kurse gefunden."));
                return;
            }

            foreach (CourseItem course in courses)
            {
                StackPanel content = new() { Spacing = 3 };
                content.Children.Add(UiFactory.CreateBoldText(course.FullName, 13));
                string tag = course.IsCurrentSemester ? "Aktuelles Semester" : "Älteres Semester";
                content.Children.Add(UiFactory.CreateCaptionText($"{course.ShortName} • {tag}"));

                Button btn = new()
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Background = UiFactory.GetThemeBrush("CardBackgroundFillColorDefaultBrush"),
                    BorderBrush = course.IsCurrentSemester
                        ? UiFactory.GetThemeBrush("AccentFillColorDefaultBrush")
                        : UiFactory.GetThemeBrush("CardStrokeColorDefaultBrush"),
                    BorderThickness = new Thickness(course.IsCurrentSemester ? 2 : 1, 1, 1, 1),
                    Padding = new Thickness(12, 10, 12, 10),
                    Content = content
                };
                btn.Click += (_, _) => ShowCourseDetail(course);
                PnlCourseList.Children.Add(btn);
            }
        }

        private void ShowCourseDetail(CourseItem course)
        {
            PnlCourseDetail.Children.Clear();
            PnlCourseDetail.Children.Add(UiFactory.CreateBoldText(course.FullName, 18));
            PnlCourseDetail.Children.Add(UiFactory.CreateCaptionText(
                $"{course.ShortName}" +
                (string.IsNullOrWhiteSpace(course.Category) ? "" : $" • {course.Category}") +
                (course.DetectedEcts.HasValue ? $" • {course.DetectedEcts} LP" : "")));

            if (course.HasProgress)
            {
                PnlCourseDetail.Children.Add(new ProgressBar
                {
                    Value = course.ProgressPercent,
                    Maximum = 100
                });
                PnlCourseDetail.Children.Add(UiFactory.CreateCaptionText($"Kursfortschritt: {course.ProgressPercent}%"));
            }

            if (!string.IsNullOrWhiteSpace(course.SummaryText))
            {
                PnlCourseDetail.Children.Add(UiFactory.CreateBoldText("Beschreibung"));
                PnlCourseDetail.Children.Add(UiFactory.CreateCaptionText(course.SummaryText));
            }

            if (!string.IsNullOrWhiteSpace(course.ExamInfoSummary))
            {
                PnlCourseDetail.Children.Add(UiFactory.CreateBoldText("Erkannte Prüfungsinfos"));
                PnlCourseDetail.Children.Add(UiFactory.CreateCaptionText(course.ExamInfoSummary));
            }

            PnlCourseDetail.Children.Add(UiFactory.CreateBoldText("Kurs-Dokumente"));
            var docs = _data.Documents
                .Where(d => d.CourseName.Equals(course.FullName, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (docs.Count == 0)
            {
                PnlCourseDetail.Children.Add(UiFactory.CreateEmptyText("Keine direkten PDFs/Dateien für diesen Kurs gefunden."));
            }
            else
            {
                foreach (DocumentItem doc in docs)
                {
                    Button btnDoc = new()
                    {
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                        Content = new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Spacing = 8,
                            Children =
                            {
                                UiFactory.CreateFontIcon("\uE8A5", 14),
                                new TextBlock { Text = $"{doc.Title} ({doc.FileSizeText})", TextTrimming = TextTrimming.CharacterEllipsis }
                            }
                        }
                    };
                    btnDoc.Click += (_, _) => OpenDocumentRequested?.Invoke(doc);
                    PnlCourseDetail.Children.Add(btnDoc);
                }
            }

            Button btnBrowser = new() { Content = "Optional in ISIS öffnen", Margin = new Thickness(0, 8, 0, 0) };
            btnBrowser.Click += (_, _) => OpenUrlRequested?.Invoke(course.CourseUrl, course.ShortName);
            PnlCourseDetail.Children.Add(btnBrowser);
        }
    }
}

