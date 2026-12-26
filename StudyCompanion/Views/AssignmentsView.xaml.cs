using System;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using StudyCompanion.Helpers;
using StudyCompanion.Models;

namespace StudyCompanion.Views
{
    public sealed partial class AssignmentsView : UserControl
    {
        public event Action<string, int>? ProgressChanged;
        public event Action<string, string>? OpenUrlRequested;

        public AssignmentsView()
        {
            InitializeComponent();
        }

        public void Render(TuDashboardData data, string searchQuery)
        {
            PnlAssignments.Children.Clear();
            var list = data.Assignments
                .Where(a => string.IsNullOrWhiteSpace(searchQuery) ||
                            HtmlParsingHelper.ContainsAny($"{a.Title} {a.CourseName} {a.StatusText}", searchQuery))
                .ToList();

            if (list.Count == 0)
            {
                PnlAssignments.Children.Add(UiFactory.CreateEmptyText("Keine offenen oder anstehenden ISIS-Abgaben gefunden."));
                return;
            }

            foreach (AssignmentItem item in list)
            {
                StackPanel card = UiFactory.CreateCardPanel();
                Grid top = new() { ColumnSpacing = 12 };
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                StackPanel info = new() { Spacing = 2 };
                info.Children.Add(UiFactory.CreateBoldText(item.Title));
                TextBlock status = UiFactory.CreateCaptionText($"{item.DueText} • {item.CourseName} • {item.StatusText}");
                info.Children.Add(status);
                if (!string.IsNullOrWhiteSpace(item.Description))
                {
                    info.Children.Add(UiFactory.CreateCaptionText(item.Description));
                }
                Grid.SetColumn(info, 0);
                top.Children.Add(info);

                if (!string.IsNullOrWhiteSpace(item.Url))
                {
                    Button btn = new() { Content = "Abgabe öffnen", VerticalAlignment = VerticalAlignment.Center };
                    btn.Click += (_, _) => OpenUrlRequested?.Invoke(item.Url, item.Title);
                    Grid.SetColumn(btn, 1);
                    top.Children.Add(btn);
                }
                card.Children.Add(top);

                Grid row = new() { ColumnSpacing = 12 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });

                ProgressBar bar = new() { Value = item.ProgressPercent, Maximum = 100, Foreground = UiFactory.CreateBrush("#C50E1F"), VerticalAlignment = VerticalAlignment.Center };
                Slider slider = new() { Minimum = 0, Maximum = 100, Value = item.ProgressPercent, VerticalAlignment = VerticalAlignment.Center };
                slider.ValueChanged += (_, args) =>
                {
                    int pct = (int)Math.Round(args.NewValue);
                    bar.Value = pct;
                    string label = pct >= 100 ? "Abgeschlossen" : pct > 0 ? $"In Bearbeitung ({pct}%)" : "Offen";
                    status.Text = $"{item.DueText} • {item.CourseName} • {label}";
                    ProgressChanged?.Invoke(item.Id, pct);
                };
                Grid.SetColumn(bar, 0);
                Grid.SetColumn(slider, 1);
                row.Children.Add(bar);
                row.Children.Add(slider);
                card.Children.Add(row);

                PnlAssignments.Children.Add(card);
            }
        }
    }
}

