using System;
using System.Globalization;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using StudyCompanion.Helpers;
using StudyCompanion.Models;
using StudyCompanion.Services;

namespace StudyCompanion.Views
{
    public sealed partial class EctsView : UserControl
    {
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

            TxtProgramHint.Text = string.IsNullOrWhiteSpace(data.StudyProgram)
                ? "Automatisch vorbefüllt aus MOSES-Leistungen & aktuellen ISIS-Kursen."
                : $"Erkannter Studiengang: {data.StudyProgram} • Änderungen werden lokal gespeichert.";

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
            TxtEarned.Text = $"{s.EarnedCredits} LP";
            TxtInProgress.Text = $"{s.InProgressCredits} LP";
            TxtRemaining.Text = $"{s.RemainingCredits} LP";
            string gpa = s.WeightedAverageGrade.HasValue ? s.WeightedAverageGrade.Value.ToString("F2", CultureInfo.GetCultureInfo("de-DE")) : "—";
            TxtGpaSemesters.Text = $"{gpa} / ~{s.EstimatedRemainingSemesters} Sem.";

            PrgEarned.Value = s.ProgressPercent;
            TxtProgressPct.Text = $"{s.EarnedCredits} / {s.TargetCredits} LP ({s.ProgressPercent:F0}%)";
            TxtProjected.Text = $"Mit laufenden Modulen ({s.InProgressCredits} LP): {s.ProjectedPercent:F0}% • Danach verbleibend: {s.RemainingAfterCurrentSemester} LP";

            PnlModules.Children.Clear();
            var modules = _data.EctsPlan.Modules
                .Where(m => string.IsNullOrWhiteSpace(_searchQuery) ||
                            HtmlParsingHelper.ContainsAny($"{m.Title} {m.Source} {m.SemesterLabel}", _searchQuery))
                .OrderBy(m => m.Status)
                .ThenBy(m => m.Title)
                .ToList();

            if (modules.Count == 0)
            {
                PnlModules.Children.Add(UiFactory.CreateEmptyText("Noch keine Module erfasst. Füge oben manuell welche hinzu oder synchronisiere mit MOSES/ISIS."));
                return;
            }

            foreach (EctsModuleItem mod in modules)
            {
                Grid row = new()
                {
                    Background = UiFactory.GetThemeBrush("CardBackgroundFillColorDefaultBrush"),
                    BorderBrush = UiFactory.GetThemeBrush("CardStrokeColorDefaultBrush"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(14, 10, 14, 10),
                    ColumnSpacing = 10
                };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                StackPanel info = new();
                info.Children.Add(UiFactory.CreateBoldText(mod.Title, 13));
                string gradeText = mod.Grade.HasValue ? $" • Note: {mod.Grade.Value:F1}" : "";
                info.Children.Add(UiFactory.CreateCaptionText($"{mod.Source} • {mod.SemesterLabel}{gradeText}"));
                Grid.SetColumn(info, 0);
                row.Children.Add(info);

                Border lpBadge = UiFactory.CreateBadge($"{mod.Credits} LP");
                Grid.SetColumn(lpBadge, 1);
                row.Children.Add(lpBadge);

                ComboBox statusBox = new() { SelectedIndex = (int)mod.Status, Width = 120 };
                statusBox.Items.Add("Bestanden");
                statusBox.Items.Add("Laufend");
                statusBox.Items.Add("Geplant");
                statusBox.SelectedIndex = (int)mod.Status;
                statusBox.SelectionChanged += async (_, _) =>
                {
                    if (_coordinator is null || statusBox.SelectedIndex < 0) return;
                    _data.EctsSummary = await _coordinator.Ects.UpdateModuleStatusAsync(
                        _data.EctsPlan, mod.Id, (EctsModuleStatus)statusBox.SelectedIndex);
                    RenderSummaryAndList();
                    EctsDataChanged?.Invoke();
                };
                Grid.SetColumn(statusBox, 2);
                row.Children.Add(statusBox);

                Button btnDelete = new()
                {
                    Style = Application.Current.Resources["SubtleButtonStyle"] as Style,
                    Content = UiFactory.CreateFontIcon("\uE74D", 14)
                };
                ToolTipService.SetToolTip(btnDelete, "Modul entfernen");
                btnDelete.Click += async (_, _) =>
                {
                    if (_coordinator is null) return;
                    _data.EctsSummary = await _coordinator.Ects.RemoveModuleAsync(_data.EctsPlan, mod.Id);
                    RenderSummaryAndList();
                    EctsDataChanged?.Invoke();
                };
                Grid.SetColumn(btnDelete, 3);
                row.Children.Add(btnDelete);

                PnlModules.Children.Add(row);
            }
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
            if (_coordinator is null || string.IsNullOrWhiteSpace(TxtModTitle.Text)) return;

            EctsModuleStatus status = (CmbModStatus.SelectedItem as ComboBoxItem)?.Tag?.ToString() switch
            {
                "Passed" => EctsModuleStatus.Passed,
                "InProgress" => EctsModuleStatus.InProgress,
                _ => EctsModuleStatus.Planned
            };

            double? grade = double.TryParse(TxtModGrade.Text.Trim().Replace(',', '.'),
                NumberStyles.Any, CultureInfo.InvariantCulture, out double g) && g is >= 1.0 and <= 5.0
                ? g
                : null;

            int credits = double.IsNaN(NumModCredits.Value) ? 6 : (int)Math.Round(NumModCredits.Value);

            _data.EctsSummary = await _coordinator.Ects.AddModuleAsync(_data.EctsPlan, new EctsModuleItem
            {
                Title = TxtModTitle.Text.Trim(),
                Credits = Math.Clamp(credits, 1, 30),
                Status = status,
                Grade = grade,
                SemesterLabel = _data.CurrentSemester.ShortCode,
                Source = "Manuell"
            });

            TxtModTitle.Text = string.Empty;
            TxtModGrade.Text = string.Empty;
            RenderSummaryAndList();
            EctsDataChanged?.Invoke();
        }
    }
}

