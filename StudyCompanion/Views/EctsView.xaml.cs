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
    public sealed partial class EctsView : UserControl
    {
        private static readonly CultureInfo GermanCulture = CultureInfo.GetCultureInfo("de-DE");

        public event Action? EctsDataChanged;

        private TuSyncCoordinator? _coordinator;
        private TuDashboardData _data = new();
        private string _searchQuery = string.Empty;
        private bool _suppressTargetEvent;

        public EctsView()
        {
            InitializeComponent();
        }

        public void Initialize(TuSyncCoordinator coordinator) => _coordinator = coordinator;

        public void Render(TuDashboardData data, string searchQuery)
        {
            _data = data;
            _searchQuery = searchQuery;

            TxtSubtitle.Text = string.IsNullOrWhiteSpace(data.StudyProgram)
                ? "Studienfortschritt"
                : data.StudyProgram;

            _suppressTargetEvent = true;
            foreach (object obj in CmbTargetCredits.Items)
            {
                if (obj is ComboBoxItem ci && int.TryParse(ci.Tag?.ToString(), out int val) && val == data.EctsPlan.TargetCredits)
                {
                    CmbTargetCredits.SelectedItem = ci;
                    break;
                }
            }
            _suppressTargetEvent = false;

            RenderSummaryAndList();
        }

        private void RenderSummaryAndList()
        {
            EctsSummary s = _data.EctsSummary;
            TxtHeadlineCredits.Text = $"{s.EarnedCredits} von {s.TargetCredits} LP";
            string gpa = s.WeightedAverageGrade.HasValue
                ? s.WeightedAverageGrade.Value.ToString("F2", GermanCulture)
                : "—";
            TxtGpa.Text = $"Schnitt: {gpa}";
            TxtRemainingSemesters.Text = s.EstimatedRemainingSemesters > 0
                ? $"ca. {s.EstimatedRemainingSemesters} Sem. verbleibend"
                : "Ziel erreicht";

            int passed = Math.Max(0, s.EarnedCredits);
            int inProg = Math.Max(0, s.InProgressCredits);
            int planned = Math.Max(0, s.PlannedCredits);
            int open = Math.Max(0, s.TargetCredits - passed - inProg - planned);
            if (passed + inProg + planned + open == 0) open = 1;

            ColPassed.Width = new GridLength(passed, GridUnitType.Star);
            ColInProgress.Width = new GridLength(inProg, GridUnitType.Star);
            ColPlanned.Width = new GridLength(planned, GridUnitType.Star);
            ColRemaining.Width = new GridLength(open, GridUnitType.Star);

            TxtLegend.Text = $"Bestanden: {passed} LP • Laufend: {inProg} LP • Geplant: {planned} LP • Offen: {open} LP";

            PnlModules.Children.Clear();
            var modules = _data.EctsPlan.Modules
                .Where(m => string.IsNullOrWhiteSpace(_searchQuery) ||
                            HtmlParsingHelper.ContainsAny($"{m.Title} {m.Source} {m.SemesterLabel}", _searchQuery))
                .OrderBy(m => m.Status)
                .ThenBy(m => m.Title, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            if (modules.Count == 0)
            {
                PnlModules.Children.Add(UiFactory.CreateListCard(
                    new UIElement[]
                    {
                        UiFactory.CreateEmptyText("Noch keine Module erfasst. Über „Modul eintragen“ kannst du Module hinzufügen.")
                    }));
                return;
            }

            List<UIElement> rows = modules.Select(BuildModuleRow).ToList();
            PnlModules.Children.Add(UiFactory.CreateListCard(rows));
        }

        private UIElement BuildModuleRow(EctsModuleItem mod)
        {
            int colorIdx = CourseColorHelper.GetColorIndex(mod.Title, _data);

            Grid outer = new() { ColumnSpacing = 4, MinHeight = 56, Padding = new Thickness(14, 0, 8, 0) };
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Border bar = CourseColorHelper.CreateCourseBar(colorIdx, 32);
            bar.Margin = new Thickness(0, 0, 12, 0);
            Grid.SetColumn(bar, 0);
            outer.Children.Add(bar);

            StackPanel info = new() { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(UiFactory.CreateBoldText(mod.Title, 14));
            string meta = string.Join(" • ", new[] { mod.SemesterLabel, mod.Source }.Where(s => !string.IsNullOrWhiteSpace(s)));
            info.Children.Add(UiFactory.CreateCaptionText(meta));
            Grid.SetColumn(info, 1);
            outer.Children.Add(info);

            StackPanel right = new()
            {
                Orientation = Orientation.Horizontal,
                Spacing = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 8, 0)
            };
            if (mod.Grade.HasValue)
            {
                right.Children.Add(UiFactory.CreateCaptionText($"Note {mod.Grade.Value.ToString("F1", GermanCulture)}"));
            }
            right.Children.Add(new TextBlock
            {
                Text = $"{mod.Credits} LP",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            });
            Grid.SetColumn(right, 2);
            outer.Children.Add(right);

            string statusLabel = mod.Status switch
            {
                EctsModuleStatus.Passed => "Bestanden",
                EctsModuleStatus.InProgress => "Laufend",
                _ => "Geplant"
            };
            TextBlock statusTxt = UiFactory.CreateCaptionText(statusLabel);
            statusTxt.MinWidth = 68;
            statusTxt.VerticalAlignment = VerticalAlignment.Center;
            statusTxt.TextAlignment = TextAlignment.Right;
            Grid.SetColumn(statusTxt, 3);
            outer.Children.Add(statusTxt);

            MenuFlyout menu = new() { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
            void AddStatusOption(string label, EctsModuleStatus targetStatus)
            {
                MenuFlyoutItem item = new() { Text = label };
                item.Click += async (_, _) =>
                {
                    if (_coordinator is null) return;
                    _data.EctsSummary = await _coordinator.Ects.UpdateModuleStatusAsync(_data.EctsPlan, mod.Id, targetStatus);
                    RenderSummaryAndList();
                    EctsDataChanged?.Invoke();
                };
                menu.Items.Add(item);
            }

            AddStatusOption("Als bestanden markieren", EctsModuleStatus.Passed);
            AddStatusOption("Als laufend markieren", EctsModuleStatus.InProgress);
            AddStatusOption("Als geplant markieren", EctsModuleStatus.Planned);
            menu.Items.Add(new MenuFlyoutSeparator());

            MenuFlyoutItem deleteItem = new()
            {
                Text = "Entfernen",
                Icon = UiFactory.CreateFontIcon("\uE74D", 14)
            };
            deleteItem.Click += async (_, _) =>
            {
                if (_coordinator is null) return;
                _data.EctsSummary = await _coordinator.Ects.RemoveModuleAsync(_data.EctsPlan, mod.Id);
                RenderSummaryAndList();
                EctsDataChanged?.Invoke();
            };
            menu.Items.Add(deleteItem);

            Button moreBtn = UiFactory.CreateMoreActionsButton(menu, $"Aktionen für {mod.Title}");
            moreBtn.Margin = new Thickness(4, 0, 0, 0);
            Grid.SetColumn(moreBtn, 4);
            outer.Children.Add(moreBtn);

            return outer;
        }

        private async void CmbTargetCredits_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressTargetEvent || _coordinator is null) return;
            if (CmbTargetCredits.SelectedItem is ComboBoxItem ci && int.TryParse(ci.Tag?.ToString(), out int target))
            {
                _data.EctsSummary = await _coordinator.Ects.SetTargetCreditsAsync(_data.EctsPlan, target);
                RenderSummaryAndList();
                EctsDataChanged?.Invoke();
            }
        }

        private async void BtnAddModule_Click(object sender, RoutedEventArgs e)
        {
            if (_coordinator is null) return;

            TextBox txtTitle = new() { Header = "Modulname", PlaceholderText = "z. B. Stochastik" };
            NumberBox numCredits = new()
            {
                Header = "Leistungspunkte (LP)",
                Value = 6,
                Minimum = 1,
                Maximum = 30,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
            };
            ComboBox cmbStatus = new()
            {
                Header = "Status",
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            cmbStatus.Items.Add(new ComboBoxItem { Content = "Bestanden", Tag = "Passed" });
            cmbStatus.Items.Add(new ComboBoxItem { Content = "Laufend", Tag = "InProgress" });
            cmbStatus.Items.Add(new ComboBoxItem { Content = "Geplant", Tag = "Planned" });
            cmbStatus.SelectedIndex = 2;

            TextBox txtGrade = new() { Header = "Note (optional)", PlaceholderText = "z. B. 1,7" };

            StackPanel form = new() { Spacing = 12, MinWidth = 320 };
            form.Children.Add(txtTitle);
            form.Children.Add(numCredits);
            form.Children.Add(cmbStatus);
            form.Children.Add(txtGrade);

            ContentDialog dialog = new()
            {
                XamlRoot = XamlRoot,
                Title = "Modul eintragen",
                Content = form,
                PrimaryButtonText = "Eintragen",
                CloseButtonText = "Abbrechen",
                DefaultButton = ContentDialogButton.Primary
            };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary || string.IsNullOrWhiteSpace(txtTitle.Text))
            {
                return;
            }

            EctsModuleStatus status = (cmbStatus.SelectedItem as ComboBoxItem)?.Tag?.ToString() switch
            {
                "Passed" => EctsModuleStatus.Passed,
                "InProgress" => EctsModuleStatus.InProgress,
                _ => EctsModuleStatus.Planned
            };

            double? grade = double.TryParse(
                txtGrade.Text.Trim().Replace(',', '.'),
                NumberStyles.Any,
                CultureInfo.InvariantCulture,
                out double g) && g is >= 1.0 and <= 5.0
                ? g
                : null;

            int credits = double.IsNaN(numCredits.Value) ? 6 : (int)Math.Round(numCredits.Value);

            _data.EctsSummary = await _coordinator.Ects.AddModuleAsync(_data.EctsPlan, new EctsModuleItem
            {
                Title = txtTitle.Text.Trim(),
                Credits = Math.Clamp(credits, 1, 30),
                Status = status,
                Grade = grade,
                SemesterLabel = _data.CurrentSemester.ShortCode,
                Source = "Manuell"
            });

            RenderSummaryAndList();
            EctsDataChanged?.Invoke();
        }
    }
}
