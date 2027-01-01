using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using StudyCompanion.Helpers;
using StudyCompanion.Models;
using StudyCompanion.Services;

namespace StudyCompanion.Views
{
    public sealed partial class SettingsHelpView : UserControl
    {
        public event Action? ReauthRequested;
        public event Action? LogoutRequested;
        public event Action<string>? ThemeChanged;
        public event Action<string>? NavigationModeChanged;
        public event Action<string>? LinkTargetChanged;
        public event Action<string>? PdfViewModeChanged;
        public event Action<bool>? AutoSyncChanged;
        public event Action? IcsUrlUpdated;

        public SettingsHelpView()
        {
            InitializeComponent();
        }

        public void RenderSettings(
            TuSyncCoordinator coordinator,
            string currentTheme,
            string currentNavMode,
            string currentLinkTarget,
            string currentPdfViewMode,
            bool autoSyncEnabled)
        {
            TuDashboardData data = coordinator.CurrentData;
            PnlContent.Children.Clear();

            // 1. Darstellung
            ComboBox cmbTheme = new() { MinWidth = 200 };
            cmbTheme.Items.Add(new ComboBoxItem { Content = "Wie Windows", Tag = "Default" });
            cmbTheme.Items.Add(new ComboBoxItem { Content = "Hell", Tag = "Light" });
            cmbTheme.Items.Add(new ComboBoxItem { Content = "Dunkel", Tag = "Dark" });
            cmbTheme.SelectedIndex = currentTheme switch { "Light" => 1, "Dark" => 2, _ => 0 };
            cmbTheme.SelectionChanged += (_, _) =>
            {
                if (cmbTheme.SelectedItem is ComboBoxItem ci && ci.Tag is string tag)
                {
                    ThemeChanged?.Invoke(tag);
                }
            };

            ComboBox cmbNav = new() { MinWidth = 200 };
            cmbNav.Items.Add(new ComboBoxItem { Content = "Links (Seitenleiste)", Tag = "Left" });
            cmbNav.Items.Add(new ComboBoxItem { Content = "Oben (Tab-Leiste)", Tag = "Top" });
            cmbNav.SelectedIndex = currentNavMode.Equals("Top", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            cmbNav.SelectionChanged += (_, _) =>
            {
                if (cmbNav.SelectedItem is ComboBoxItem ci && ci.Tag is string tag)
                {
                    NavigationModeChanged?.Invoke(tag);
                }
            };

            ComboBox cmbLinkTarget = new() { MinWidth = 200 };
            cmbLinkTarget.Items.Add(new ComboBoxItem { Content = "Interner Browser (WebView)", Tag = "WebView" });
            cmbLinkTarget.Items.Add(new ComboBoxItem { Content = "Standardbrowser", Tag = "SystemBrowser" });
            cmbLinkTarget.SelectedIndex = currentLinkTarget.Equals("SystemBrowser", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            cmbLinkTarget.SelectionChanged += (_, _) =>
            {
                if (cmbLinkTarget.SelectedItem is ComboBoxItem ci && ci.Tag is string tag)
                {
                    LinkTargetChanged?.Invoke(tag);
                }
            };

            ComboBox cmbPdfMode = new() { MinWidth = 200 };
            cmbPdfMode.Items.Add(new ComboBoxItem { Content = "Fortlaufend scrollen", Tag = "Continuous" });
            cmbPdfMode.Items.Add(new ComboBoxItem { Content = "Einzelseite blättern", Tag = "SinglePage" });
            cmbPdfMode.SelectedIndex = currentPdfViewMode.Equals("SinglePage", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            cmbPdfMode.SelectionChanged += (_, _) =>
            {
                if (cmbPdfMode.SelectedItem is ComboBoxItem ci && ci.Tag is string tag)
                {
                    PdfViewModeChanged?.Invoke(tag);
                }
            };

            AddGroup("Darstellung", new UIElement[]
            {
                CreateSettingRow("\uE790", "Farbschema", "Hell, Dunkel oder wie im System", cmbTheme),
                CreateSettingRow("\uF594", "Navigation", "Position der Seitenleiste", cmbNav),
                CreateSettingRow("\uE71B", "Externe Links", "Standardziel beim Klick auf Abgaben und Portale", cmbLinkTarget),
                CreateSettingRow("\uEA90", "PDF-Ansicht", "Seiten fortlaufend untereinander scrollen oder einzeln blättern", cmbPdfMode)
            });

            // 2. Abgleich
            ToggleSwitch tglAutoSync = new()
            {
                IsOn = autoSyncEnabled,
                OnContent = "An",
                OffContent = "Aus",
                MinWidth = 0
            };
            tglAutoSync.Toggled += (_, _) => AutoSyncChanged?.Invoke(tglAutoSync.IsOn);

            string statusDesc = $"ISIS: {(data.IsisConnected ? "Verbunden" : "Nicht verbunden")} • " +
                                $"MOSES: {(data.MosesConnected ? "Verbunden" : "Nicht verbunden")} • " +
                                $"Mail: {(data.WebmailConnected ? "Verbunden" : "Nicht verbunden")}";
            if (data.SyncWarnings.Count > 0)
            {
                statusDesc += $"\n{string.Join("\n", data.SyncWarnings.ConvertAll(w => $"• {w}"))}";
            }

            Button btnReauth = new() { Content = "Neu anmelden (2FA)", MinHeight = 32, CornerRadius = new CornerRadius(4) };
            btnReauth.Click += (_, _) => ReauthRequested?.Invoke();

            string currentIcs = coordinator.GetMosesIcsUrl();
            string icsDesc = string.IsNullOrWhiteSpace(currentIcs)
                ? "Kein ICS-Link hinterlegt – optional für zuverlässigen Stundenplan-Import"
                : "Persönlicher MOSES-ICS-Link hinterlegt";
            Button btnIcs = new() { Content = "ICS-Link…", MinHeight = 32, CornerRadius = new CornerRadius(4) };
            btnIcs.Click += async (_, _) =>
                await TimetableView.ShowIcsDialogAsync(XamlRoot, coordinator, () => IcsUrlUpdated?.Invoke());

            AddGroup("Abgleich", new UIElement[]
            {
                CreateSettingRow("\uE895", "Automatisch abgleichen", "Daten alle jede Stunde im Hintergrund aktualisieren", tglAutoSync),
                CreateSettingRow("\uE787", "MOSES-Stundenplan (ICS)", icsDesc, btnIcs),
                CreateSettingRow("\uE839", "Verbindungsstatus", statusDesc, btnReauth)
            });

            // 3. Dateien
            Button btnOpenDownloads = new() { Content = "Ordner öffnen", MinHeight = 32, CornerRadius = new CornerRadius(4) };
            btnOpenDownloads.Click += async (_, _) =>
            {
                Directory.CreateDirectory(coordinator.DownloadsDirectory);
                await Windows.System.Launcher.LaunchFolderPathAsync(coordinator.DownloadsDirectory);
            };

            AddGroup("Dateien", new UIElement[]
            {
                CreateSettingRow("\uE838", "Heruntergeladene Kursdateien", coordinator.DownloadsDirectory, btnOpenDownloads),
                CreateSettingRow("\uE72E", "Lokale App-Daten (DPAPI)", coordinator.AppDataDirectory, UiFactory.CreateBadge("Verschlüsselt"))
            });

            // 4. Konto
            PersonPicture avatar = new() { Width = 36, Height = 36, DisplayName = data.DisplayName };
            string programText = string.IsNullOrWhiteSpace(data.StudyProgram)
                ? "Studiengang noch nicht erkannt"
                : data.StudyProgram;
            string accountDesc = $"{data.Username} • {programText} • {data.CurrentSemester.DisplayName}";

            Button btnLogout = new() { Content = "Abmelden", MinHeight = 32, CornerRadius = new CornerRadius(4) };
            btnLogout.Click += (_, _) => LogoutRequested?.Invoke();

            AddGroup("Konto", new UIElement[]
            {
                CreateSettingRow("\uE77B", string.IsNullOrWhiteSpace(data.DisplayName) ? "TU-Nutzer" : data.DisplayName, accountDesc, avatar),
                CreateSettingRow("\uF3B1", "Sitzung beenden", "Löscht lokal gespeicherte Zugangsdaten sowie Shibboleth- und Browser-Cookies.", btnLogout)
            });

            // 5. Hilfe
            AddGroup("Hilfe", new UIElement[]
            {
                CreateSettingRow("\uE72E", "Anmeldung", "Nutze deinen tubIT-Benutzernamen (ohne @tu-berlin.de) und dein TU-Passwort. Studiengang und Semester werden automatisch erkannt."),
                CreateSettingRow("\uE72B", "Tastenkürzel", "Strg+F: Suche • Alt+←/→ oder Maustasten: Zurück/Vorwärts • PDF-Viewer: Esc schließt, Strg+Mausrad zoomt, Mausrad-Klick scrollt, Text markieren & Strg+C kopiert, Bild auf/ab blättert.")
            });
        }

        private void AddGroup(string title, IReadOnlyList<UIElement> rows)
        {
            StackPanel group = new() { Spacing = 8 };
            group.Children.Add(new TextBlock
            {
                Text = title,
                Style = UiFactory.GetStyle("BodyStrongTextBlockStyle")
            });
            group.Children.Add(UiFactory.CreateListCard(rows));
            PnlContent.Children.Add(group);
        }

        private static Grid CreateSettingRow(string iconGlyph, string header, string description, FrameworkElement? rightContent = null)
        {
            Grid layout = new()
            {
                ColumnSpacing = 14,
                MinHeight = 58,
                Padding = new Thickness(16, 12, 16, 12)
            };
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            FontIcon icon = UiFactory.CreateFontIcon(iconGlyph, 18);
            icon.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(icon, 0);
            layout.Children.Add(icon);

            StackPanel text = new() { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            text.Children.Add(new TextBlock
            {
                Text = header,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            });
            if (!string.IsNullOrWhiteSpace(description))
            {
                text.Children.Add(UiFactory.CreateCaptionText(description));
            }
            Grid.SetColumn(text, 1);
            layout.Children.Add(text);

            if (rightContent is not null)
            {
                rightContent.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(rightContent, 2);
                layout.Children.Add(rightContent);
            }

            return layout;
        }
    }
}
