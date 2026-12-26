using System;
using System.IO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using StudyCompanion.Helpers;
using StudyCompanion.Models;
using StudyCompanion.Services;
using Windows.System;

namespace StudyCompanion.Views
{
    public sealed partial class SettingsHelpView : UserControl
    {
        public event Action? ReauthRequested;
        public event Action? LogoutRequested;
        public event Action<string>? ThemeChanged;
        public event Action<string>? NavigationModeChanged;

        public SettingsHelpView()
        {
            InitializeComponent();
        }

        public void RenderSettings(TuSyncCoordinator coordinator, string currentTheme, string currentNavMode)
        {
            TuDashboardData data = coordinator.CurrentData;
            PnlContent.Children.Clear();

            // Appearance & behavior (matching WinUI-Gallery SettingsPage)
            PnlContent.Children.Add(CreateSectionHeader("Darstellung & Navigation"));

            ComboBox cmbTheme = new() { MinWidth = 170 };
            cmbTheme.Items.Add(new ComboBoxItem { Content = "Systemstandard", Tag = "Default" });
            cmbTheme.Items.Add(new ComboBoxItem { Content = "Dunkel", Tag = "Dark" });
            cmbTheme.Items.Add(new ComboBoxItem { Content = "Hell", Tag = "Light" });
            cmbTheme.SelectedIndex = currentTheme switch { "Dark" => 1, "Light" => 2, _ => 0 };
            cmbTheme.SelectionChanged += (_, _) =>
            {
                if (cmbTheme.SelectedItem is ComboBoxItem ci && ci.Tag is string tag)
                {
                    ThemeChanged?.Invoke(tag);
                }
            };
            PnlContent.Children.Add(UiFactory.CreateSettingsCard(
                "\uE790",
                "App-Design",
                "Wähle zwischen Hell, Dunkel oder der Windows-Systemeinstellung",
                cmbTheme));

            ComboBox cmbNav = new() { MinWidth = 170 };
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
            PnlContent.Children.Add(UiFactory.CreateSettingsCard(
                "\uF594",
                "Navigationsstil",
                "Position der Hauptnavigation (NavigationView)",
                cmbNav));

            // Profile
            PnlContent.Children.Add(CreateSectionHeader("Profil & Studium"));
            PersonPicture avatar = new() { Width = 36, Height = 36, DisplayName = data.DisplayName };
            string programText = string.IsNullOrWhiteSpace(data.StudyProgram)
                ? "Studiengang noch nicht erkannt"
                : data.StudyProgram;
            PnlContent.Children.Add(UiFactory.CreateSettingsCard(
                "\uE77B",
                data.DisplayName,
                $"{data.Username} • {programText} • {data.CurrentSemester.DisplayName} (automatisch)",
                avatar));

            // Connections Expander
            PnlContent.Children.Add(CreateSectionHeader("Verbindungen & Synchronisation"));
            Button btnReauth = new() { Content = "2FA / Browser anmelden" };
            btnReauth.Click += (_, _) => ReauthRequested?.Invoke();

            StackPanel connDetails = new() { Spacing = 6, Padding = new Thickness(4, 2, 4, 2) };
            connDetails.Children.Add(UiFactory.CreateCaptionText($"ISIS (Moodle): {(data.IsisConnected ? "Verbunden" : "Nicht verbunden")}"));
            connDetails.Children.Add(UiFactory.CreateCaptionText($"MOSES: {(data.MosesConnected ? "Verbunden" : "Nicht verbunden")}"));
            connDetails.Children.Add(UiFactory.CreateCaptionText($"TU-Webmail (IMAP): {(data.WebmailConnected ? "Verbunden" : "Nicht verbunden")}"));
            if (data.SyncWarnings.Count > 0)
            {
                connDetails.Children.Add(UiFactory.CreateBoldText("Hinweise vom letzten Sync:", 12));
                foreach (string w in data.SyncWarnings)
                {
                    connDetails.Children.Add(UiFactory.CreateCaptionText($"• {w}"));
                }
            }

            Expander connExpander = new()
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Header = new Grid
                {
                    ColumnSpacing = 12,
                    ColumnDefinitions =
                    {
                        new ColumnDefinition { Width = GridLength.Auto },
                        new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                        new ColumnDefinition { Width = GridLength.Auto }
                    },
                    Children =
                    {
                        WithCol(UiFactory.CreateFontIcon("\uE839", 18), 0),
                        WithCol(new StackPanel
                        {
                            VerticalAlignment = VerticalAlignment.Center,
                            Children =
                            {
                                UiFactory.CreateBoldText("TU-Dienste Status", 14),
                                UiFactory.CreateCaptionText($"ISIS: {(data.IsisConnected ? "OK" : "—")} • MOSES: {(data.MosesConnected ? "OK" : "—")} • Webmail: {(data.WebmailConnected ? "OK" : "—")}")
                            }
                        }, 1),
                        WithCol(btnReauth, 2)
                    }
                },
                Content = connDetails
            };
            PnlContent.Children.Add(connExpander);

            // Paths
            PnlContent.Children.Add(CreateSectionHeader("Speicherorte & TU-Icon"));
            Button btnOpenDownloads = new() { Content = "Ordner öffnen" };
            btnOpenDownloads.Click += async (_, _) =>
            {
                Directory.CreateDirectory(coordinator.DownloadsDirectory);
                await Launcher.LaunchFolderPathAsync(coordinator.DownloadsDirectory);
            };
            PnlContent.Children.Add(UiFactory.CreateSettingsCard(
                "\uE838",
                "Downloads",
                coordinator.DownloadsDirectory,
                btnOpenDownloads));

            PnlContent.Children.Add(UiFactory.CreateSettingsCard(
                "\uE72E",
                "Verschlüsselte App-Daten (DPAPI)",
                coordinator.AppDataDirectory,
                UiFactory.CreateBadge("Lokal")));

            PnlContent.Children.Add(UiFactory.CreateSettingsCard(
                "\uEB9F",
                "Eigenes TU-Icon",
                Path.Combine(AppContext.BaseDirectory, "Assets", "TuLogo.png"),
                UiFactory.CreateBadge("Assets")));

            // Account / Logout
            PnlContent.Children.Add(CreateSectionHeader("Konto"));
            Button btnLogout = new() { Content = "Abmelden" };
            btnLogout.Click += (_, _) => LogoutRequested?.Invoke();
            PnlContent.Children.Add(UiFactory.CreateSettingsCard(
                "\uF3B1",
                "Sitzung beenden",
                "Löscht lokal gespeicherte DPAPI-Zugangsdaten sowie alle Shibboleth- und WebView2-Cookies.",
                btnLogout));
        }

        public void RenderHelp(TuSyncCoordinator coordinator)
        {
            PnlContent.Children.Clear();
            PnlContent.Children.Add(CreateSectionHeader("Kurzhilfe"));
            PnlContent.Children.Add(UiFactory.CreateSettingsCard(
                "\uE72E",
                "Anmeldung",
                "Nutze deinen tubIT-Benutzernamen (ohne @tu-berlin.de) und dein TU-Passwort. Studiengang und Semester werden automatisch erkannt.",
                UiFactory.CreateBadge("Shibboleth")));
            PnlContent.Children.Add(UiFactory.CreateSettingsCard(
                "\uE787",
                "Native Ansichten",
                "Stundenplan (Wochenansicht), Kurse, PDF-Viewer, E-Mail-Reader und ECTS-Rechner laufen direkt in der App.",
                UiFactory.CreateBadge("Fluent")));
            PnlContent.Children.Add(UiFactory.CreateSettingsCard(
                "\uE82D",
                "Prüfungen",
                "Zeigt automatisch nur das aktuelle Semester (inkl. Abmeldefrist & Zweittermin) plus noch anzumeldende Prüfungen aus aktuellen ISIS-Kursen.",
                UiFactory.CreateBadge("MOSES")));
            PnlContent.Children.Add(UiFactory.CreateSettingsCard(
                "\uE72B",
                "Navigation & Suche",
                "Nutze Alt+←/→, die seitlichen Maustasten oder Strg+F für schnelles Navigieren und Filtern.",
                UiFactory.CreateBadge("Shortcuts")));
            PnlContent.Children.Add(UiFactory.CreateSettingsCard(
                "\uE838",
                "Downloads",
                $"Alle ISIS-Dateien werden außerhalb der MSIX-Virtualisierung unter {coordinator.DownloadsDirectory} gespeichert.",
                UiFactory.CreateBadge("Lokal")));
        }

        private static TextBlock CreateSectionHeader(string text)
        {
            return new TextBlock
            {
                Text = text,
                Style = Application.Current.Resources["SectionHeaderTextBlockStyle"] as Style
            };
        }

        private static T WithCol<T>(T element, int column) where T : FrameworkElement
        {
            Grid.SetColumn(element, column);
            return element;
        }
    }
}
