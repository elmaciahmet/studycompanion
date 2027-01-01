using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using StudyCompanion.Helpers;
using StudyCompanion.Models;

namespace StudyCompanion.Views
{
    public sealed partial class AssignmentsView : UserControl
    {
        private static readonly CultureInfo GermanCulture = CultureInfo.GetCultureInfo("de-DE");

        public event Action<string, bool>? CompletedToggled;
        public event Action<string, string, ExternalLinkMode?>? OpenExternalLinkRequested;

        private bool _showDone;
        private TuDashboardData _data = new();
        private string _searchQuery = string.Empty;

        public AssignmentsView()
        {
            InitializeComponent();
        }

        public void Render(TuDashboardData data, string searchQuery)
        {
            _data = data;
            _searchQuery = searchQuery;
            RenderGroups();
        }

        private void RenderGroups()
        {
            PnlGroups.Children.Clear();

            int openCount = _data.Assignments.Count(a => a.IsOpen);
            int doneCount = _data.Assignments.Count - openCount;
            TxtSubtitle.Text = doneCount > 0
                ? $"{openCount} offen, {doneCount} erledigt"
                : $"{openCount} offen";

            var filtered = _data.Assignments
                .Where(a => _showDone ? !a.IsOpen : a.IsOpen)
                .Where(a => string.IsNullOrWhiteSpace(_searchQuery) ||
                            HtmlParsingHelper.ContainsAny($"{a.Title} {a.CourseName} {a.StatusText}", _searchQuery))
                .OrderBy(a => a.DueDate ?? DateTimeOffset.MaxValue)
                .ToList();

            if (filtered.Count == 0)
            {
                string emptyMsg = _showDone
                    ? "Noch keine erledigten oder abgegebenen Aufgaben."
                    : "Keine offenen ISIS-Abgaben gefunden.";
                PnlGroups.Children.Add(UiFactory.CreateListCard(
                    new UIElement[] { UiFactory.CreateEmptyText(emptyMsg) }));
                return;
            }

            if (_showDone)
            {
                AddGroup("Erledigt & abgegeben", filtered);
                return;
            }

            DateTimeOffset now = DateTimeOffset.Now;
            DateTimeOffset sevenDays = now.AddDays(7);

            var overdue = filtered.Where(a => a.DueDate.HasValue && a.DueDate.Value < now).ToList();
            var nextSevenDays = filtered.Where(a => a.DueDate.HasValue && a.DueDate.Value >= now && a.DueDate.Value <= sevenDays).ToList();
            var later = filtered.Where(a => !a.DueDate.HasValue || a.DueDate.Value > sevenDays).ToList();

            if (overdue.Count > 0) AddGroup("Frist vorbei", overdue);
            if (nextSevenDays.Count > 0) AddGroup("Nächste sieben Tage", nextSevenDays);
            if (later.Count > 0) AddGroup("Später", later);
        }

        private void AddGroup(string heading, List<AssignmentItem> items)
        {
            StackPanel section = new() { Spacing = 8 };
            section.Children.Add(new TextBlock
            {
                Text = heading,
                Style = UiFactory.GetStyle("BodyStrongTextBlockStyle")
            });

            List<UIElement> rows = items.Select(BuildAssignmentRow).ToList();
            section.Children.Add(UiFactory.CreateListCard(rows));
            PnlGroups.Children.Add(section);
        }

        private UIElement BuildAssignmentRow(AssignmentItem item)
        {
            int colorIdx = CourseColorHelper.GetColorIndex(item.CourseName, _data);
            DateTime today = DateTime.Today;
            bool isUrgent = item.IsOpen && item.DueDate.HasValue && item.DueDate.Value.ToLocalTime().Date <= today;

            Grid outer = new() { ColumnSpacing = 4, MinHeight = 56 };
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // Main clickable row opens assignment
            Grid mainContent = new() { ColumnSpacing = 12 };
            mainContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            mainContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            mainContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Border bar = CourseColorHelper.CreateCourseBar(colorIdx, 34);
            Grid.SetColumn(bar, 0);
            mainContent.Children.Add(bar);

            StackPanel info = new() { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(UiFactory.CreateBoldText(item.Title, 14));
            string sub = item.IsSubmitted
                ? $"{item.CourseName} • In ISIS abgegeben"
                : item.CourseName;
            if (!string.IsNullOrWhiteSpace(sub))
            {
                info.Children.Add(UiFactory.CreateCaptionText(sub));
            }
            Grid.SetColumn(info, 1);
            mainContent.Children.Add(info);

            TextBlock dueText = new()
            {
                Text = FormatDueLabel(item, today),
                Style = UiFactory.GetStyle(isUrgent ? "CriticalCaptionTextStyle" : "SecondaryCaptionTextBlockStyle"),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(dueText, 2);
            mainContent.Children.Add(dueText);

            Button rowBtn = new()
            {
                Style = UiFactory.GetStyle("ListRowButtonStyle"),
                Content = mainContent
            };
            rowBtn.Click += (_, _) =>
            {
                if (!string.IsNullOrWhiteSpace(item.Url))
                {
                    OpenExternalLinkRequested?.Invoke(item.Url, item.Title, null);
                }
            };

            MenuFlyoutItem toggleItem = new()
            {
                Text = item.IsCompleted ? "Als offen markieren" : "Als erledigt markieren",
                Icon = UiFactory.CreateFontIcon(item.IsCompleted ? "\uE7A7" : "\uE73E", 14),
                IsEnabled = !item.IsSubmitted
            };
            toggleItem.Click += (_, _) => CompletedToggled?.Invoke(item.Id, !item.IsCompleted);

            MenuFlyout contextMenu = UiFactory.CreateLinkContextMenu(
                item.Url,
                item.Title,
                (u, t, m) => OpenExternalLinkRequested?.Invoke(u, t, m),
                toggleItem);
            rowBtn.ContextFlyout = contextMenu;

            Grid.SetColumn(rowBtn, 0);
            outer.Children.Add(rowBtn);

            // Local "Erledigt" checkbox (separate from ISIS IsSubmitted!)
            CheckBox chkDone = new()
            {
                IsChecked = item.IsCompleted || item.IsSubmitted,
                IsEnabled = !item.IsSubmitted,
                MinWidth = 0,
                Width = 32,
                Padding = new Thickness(0),
                Margin = new Thickness(4, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(chkDone, item.IsSubmitted ? "In ISIS abgegeben" : "Als erledigt markieren");
            AutomationProperties.SetName(chkDone, $"Erledigt: {item.Title}");
            chkDone.Click += (_, _) =>
            {
                if (!item.IsSubmitted)
                {
                    CompletedToggled?.Invoke(item.Id, chkDone.IsChecked == true);
                }
            };
            Grid.SetColumn(chkDone, 1);
            outer.Children.Add(chkDone);

            Button moreBtn = UiFactory.CreateMoreActionsButton(contextMenu, $"Weitere Aktionen für {item.Title}");
            moreBtn.Margin = new Thickness(0, 0, 8, 0);
            Grid.SetColumn(moreBtn, 2);
            outer.Children.Add(moreBtn);

            return outer;
        }

        private static string FormatDueLabel(AssignmentItem item, DateTime today)
        {
            if (!item.DueDate.HasValue)
            {
                return string.IsNullOrWhiteSpace(item.DueText) ? "Kein Datum" : item.DueText;
            }

            DateTime local = item.DueDate.Value.ToLocalTime().DateTime;
            if (local.Date == today) return $"Heute, {local:HH:mm} Uhr";
            if (local.Date == today.AddDays(1)) return $"Morgen, {local:HH:mm} Uhr";
            return local.ToString("ddd, d. MMM • HH:mm", GermanCulture);
        }

        private void ModeSelectorBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
        {
            _showDone = sender.SelectedItem == SelDone;
            RenderGroups();
        }
    }
}
