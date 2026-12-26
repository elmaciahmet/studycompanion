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

        public SettingsHelpView()
        {
            InitializeComponent();
        }

        public void RenderSettings(TuSyncCoordinator coordinator)
        {
            TuDashboardData data = coordinator.CurrentData;
            PnlContent.Children.Clear();

            StackPanel profile = UiFactory.CreateCardPanel();
            profile.Children.Add(UiFactory.CreateBoldText("Automatisch erkanntes Profil"));
            profile.Children.Add(UiFactory.CreateCaptionText($"Name: {data.DisplayName}"));
            profile.Children.Add(UiFactory.CreateCaptionText($"Benutzer: {data.Username}"));
            profile.Children.Add(UiFactory.CreateCaptionText($"Studiengang: {(string.IsNullOrWhiteSpace(data.StudyProgram) ? "Noch nicht erkannt (wird aus MOSES/ISIS ausgelesen)" : data.StudyProgram)}"));
            profile.Children.Add(UiFactory.CreateCaptionText($"Aktuelles Semester: {data.CurrentSemester.DisplayName} (automatisch)"));
            PnlContent.Children.Add(profile);

            StackPanel status = UiFactory.CreateCardPanel();
            status.Children.Add(UiFactory.CreateBoldText("Verbindungsstatus"));
            status.Children.Add(UiFactory.CreateCaptionText($"ISIS (Moodle): {(data.IsisConnected ? "Verbunden" : "Nicht verbunden")}"));
            status.Children.Add(UiFactory.CreateCaptionText($"MOSES: {(data.MosesConnected ? "Verbunden" : "Nicht verbunden")}"));
            status.Children.Add(UiFactory.CreateCaptionText($"TU-Webmail (IMAP): {(data.WebmailConnected ? "Verbunden" : "Nicht verbunden")}"));

            if (data.SyncWarnings.Count > 0)
            {
                status.Children.Add(UiFactory.CreateBoldText("Hinweise vom letzten Sync:"));
                foreach (string w in data.SyncWarnings)
                {
                    status.Children.Add(UiFactory.CreateCaptionText($"• {w}"));
                }
            }

            Button btnReauth = new() { Content = "Shibboleth-Browser (2FA) neu anmelden" };
            btnReauth.Click += (_, _) => ReauthRequested?.Invoke();
            status.Children.Add(btnReauth);
            PnlContent.Children.Add(status);

            StackPanel paths = UiFactory.CreateCardPanel();
            paths.Children.Add(UiFactory.CreateBoldText("Speicherorte & TU-Icon"));
            paths.Children.Add(UiFactory.CreateCaptionText($"Downloads: {coordinator.DownloadsDirectory}"));
            paths.Children.Add(UiFactory.CreateCaptionText($"Verschlüsselte App-Daten: {coordinator.AppDataDirectory}"));
            paths.Children.Add(UiFactory.CreateCaptionText($"Eigenes TU-Icon: {Path.Combine(AppContext.BaseDirectory, "Assets", "TuLogo.png")}"));
            Button btnOpenDownloads = new() { Content = "Download-Ordner öffnen" };
            btnOpenDownloads.Click += async (_, _) =>
            {
                Directory.CreateDirectory(coordinator.DownloadsDirectory);
                await Launcher.LaunchFolderPathAsync(coordinator.DownloadsDirectory);
            };
            paths.Children.Add(btnOpenDownloads);
            PnlContent.Children.Add(paths);

            StackPanel logout = UiFactory.CreateCardPanel();
            logout.Children.Add(UiFactory.CreateBoldText("Konto & Sitzung"));
            logout.Children.Add(UiFactory.CreateCaptionText("Löscht lokal gespeicherte DPAPI-Zugangsdaten sowie alle Shibboleth- und WebView2-Cookies."));
            Button btnLogout = new()
            {
                Content = "Abmelden",
                Background = UiFactory.CreateBrush("#3A1C20"),
                BorderBrush = UiFactory.CreateBrush("#C50E1F"),
                BorderThickness = new Thickness(1)
            };
            btnLogout.Click += (_, _) => LogoutRequested?.Invoke();
            logout.Children.Add(btnLogout);
            PnlContent.Children.Add(logout);
        }

        public void RenderHelp(TuSyncCoordinator coordinator)
        {
            PnlContent.Children.Clear();
            StackPanel card = UiFactory.CreateCardPanel();
            card.Children.Add(UiFactory.CreateBoldText("TU Berlin Companion – Kurzhilfe"));
            card.Children.Add(UiFactory.CreateCaptionText("• Anmeldung: Nutze deinen tubIT-Benutzernamen (ohne @tu-berlin.de) und dein TU-Passwort. Studiengang und Semester werden automatisch erkannt."));
            card.Children.Add(UiFactory.CreateCaptionText("• Native Ansichten: Stundenplan (Wochenansicht), Kurse, PDF-Viewer, E-Mail-Reader und ECTS-Rechner laufen direkt in der App."));
            card.Children.Add(UiFactory.CreateCaptionText("• Prüfungen: Zeigt automatisch nur das aktuelle Semester (inkl. Abmeldefrist & Zweittermin) plus noch anzumeldende Prüfungen aus aktuellen ISIS-Kursen."));
            card.Children.Add(UiFactory.CreateCaptionText($"• Downloads: Alle ISIS-Dateien werden unter {coordinator.DownloadsDirectory} gespeichert (außerhalb der MSIX-Virtualisierung)."));
            card.Children.Add(UiFactory.CreateCaptionText($"• TU-Icon: Lege deine Bilddatei als {Path.Combine(AppContext.BaseDirectory, "Assets", "TuLogo.png")} ab."));
            card.Children.Add(UiFactory.CreateCaptionText("• Datenschutz: Anmeldedaten und Cookies werden lokal über Windows DPAPI verschlüsselt."));
            PnlContent.Children.Add(card);
        }
    }
}

