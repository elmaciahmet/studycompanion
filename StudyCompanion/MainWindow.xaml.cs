using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using StudyCompanion.Helpers;
using StudyCompanion.Models;
using StudyCompanion.Services;
using StudyCompanion.Views;

namespace StudyCompanion
{
    public sealed partial class MainWindow : Window
    {
        private static readonly string[] TuLogoCandidates = { "TuLogo.png", "tu-logo.png", "tu_logo.png", "TuIcon.png" };

        private readonly DispatcherQueue _dispatcherQueue;
        private readonly TuSyncCoordinator _coordinator = new();
        private readonly NavigationHistory _navHistory = new();
        private readonly DispatcherQueueTimer _autoSyncTimer;
        private readonly DispatcherQueueTimer _countdownTimer;

        private readonly DashboardView _dashboardView = new();
        private readonly TimetableView _timetableView = new();
        private readonly CoursesView _coursesView = new();
        private readonly AssignmentsView _assignmentsView = new();
        private readonly ExamsView _examsView = new();
        private readonly DocumentsView _documentsView = new();
        private readonly WebmailView _webmailView = new();
        private readonly EctsView _ectsView = new();
        private readonly SettingsHelpView _settingsHelpView = new();

        private bool _isInitialized;
        private bool _isSyncing;
        private bool _suppressAutoSyncEvent;
        private string _activeSection = "Dashboard";
        private string _searchQuery = string.Empty;
        private CancellationTokenSource? _syncCts;

        public MainWindow()
        {
            _dispatcherQueue = DispatcherQueue.GetForCurrentThread();

            _autoSyncTimer = _dispatcherQueue.CreateTimer();
            _autoSyncTimer.Interval = TimeSpan.FromMinutes(5);
            _autoSyncTimer.Tick += async (_, _) =>
            {
                if (_coordinator.CurrentCredentials is not null && TglAutoSync.IsOn && !_isSyncing)
                {
                    await RunSyncAsync(showSpinner: false);
                }
            };

            _countdownTimer = _dispatcherQueue.CreateTimer();
            _countdownTimer.Interval = TimeSpan.FromSeconds(30);
            _countdownTimer.Tick += (_, _) => _dashboardView.UpdateCountdown();

            InitializeComponent();
            TitleBarHelper.ConfigureTitleBar(this, AppTitleBar);
            RootGrid.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(RootGrid_PointerPressed), handledEventsToo: true);

            string appIconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
            if (File.Exists(appIconPath))
            {
                AppWindow.SetIcon(appIconPath);
            }

            TryLoadCustomTuLogo();
            WireChildViews();
            _isInitialized = true;

            Closed += (_, _) =>
            {
                _autoSyncTimer.Stop();
                _countdownTimer.Stop();
                _syncCts?.Cancel();
                _syncCts?.Dispose();
                _coordinator.Dispose();
            };

            _ = InitializeSessionAsync();
        }

        private void WireChildViews()
        {
            _documentsView.Initialize(_coordinator);
            _webmailView.Initialize(_coordinator);
            _ectsView.Initialize(_coordinator);

            LoginScreen.DirectLoginRequested += async creds => await HandleDirectLoginAsync(creds);
            LoginScreen.WebViewLoginRequested += async creds => await OpenWebViewLoginAsync(creds);
            WebOverlay.CookiesCaptured += HandleWebViewCookiesAsync;

            _dashboardView.NavigateRequested += s => SwitchSection(s);
            _dashboardView.OpenDocumentRequested += OpenDocumentInNativeViewer;
            _dashboardView.OpenMailRequested += OpenMailInNativeReader;
            _dashboardView.AssignmentProgressChanged += async (id, pct) =>
            {
                await _coordinator.SaveAssignmentProgressAsync(id, pct);
                EnqueueOnUiThread(UpdateHeaderAndSidebar);
            };

            _timetableView.OpenUrlRequested += (url, title) => _ = WebOverlay.OpenUrlAsync(url, title);
            _coursesView.OpenDocumentRequested += OpenDocumentInNativeViewer;
            _coursesView.OpenUrlRequested += (url, title) => _ = WebOverlay.OpenUrlAsync(url, title);
            _assignmentsView.OpenUrlRequested += (url, title) => _ = WebOverlay.OpenUrlAsync(url, title);
            _assignmentsView.ProgressChanged += async (id, pct) =>
            {
                await _coordinator.SaveAssignmentProgressAsync(id, pct);
                EnqueueOnUiThread(UpdateHeaderAndSidebar);
            };
            _examsView.OpenUrlRequested += (url, title) => _ = WebOverlay.OpenUrlAsync(url, title);
            _webmailView.OpenUrlRequested += (url, title) => _ = WebOverlay.OpenUrlAsync(url, title);
            _ectsView.EctsDataChanged += UpdateHeaderAndSidebar;

            _settingsHelpView.ReauthRequested += async () =>
                await OpenWebViewLoginAsync(_coordinator.CurrentCredentials ?? new UserCredentials());
            _settingsHelpView.LogoutRequested += () => BtnLogout_Click(this, new RoutedEventArgs());
        }

        private void EnqueueOnUiThread(DispatcherQueueHandler callback)
        {
            if (_dispatcherQueue.HasThreadAccess) callback();
            else _dispatcherQueue.TryEnqueue(callback);
        }

        private void TryLoadCustomTuLogo()
        {
            string assetsDir = Path.Combine(AppContext.BaseDirectory, "Assets");
            foreach (string name in TuLogoCandidates)
            {
                string path = Path.Combine(assetsDir, name);
                if (!File.Exists(path)) continue;
                try
                {
                    BitmapImage bmp = new(new Uri(path));
                    ImgTitleLogo.Source = bmp;
                    ImgTitleLogo.Visibility = Visibility.Visible;
                    PnlTitleLogoFallback.Visibility = Visibility.Collapsed;

                    ImgSidebarLogo.Source = bmp;
                    ImgSidebarLogo.Visibility = Visibility.Visible;
                    PnlSidebarLogoFallback.Visibility = Visibility.Collapsed;

                    LoginScreen.SetLogo(bmp);
                    return;
                }
                catch { }
            }
        }

        private void RefreshTitleBarPassthrough()
        {
            TitleBarHelper.UpdatePassthroughRegions(this, AppTitleBar, ColTitleRightInset, BtnBack, BtnForward, TxtSearch);
        }

        private void AppTitleBar_Loaded(object sender, RoutedEventArgs e) => RefreshTitleBarPassthrough();
        private void AppTitleBar_SizeChanged(object sender, SizeChangedEventArgs e) => RefreshTitleBarPassthrough();

        private async Task InitializeSessionAsync()
        {
            LoginScreen.SetBusy(true, "Gespeicherte TU-Sitzung wird geprüft...");
            try
            {
                var result = await _coordinator.TryRestoreSessionAsync();
                EnqueueOnUiThread(() =>
                {
                    LoginScreen.SetBusy(false, string.Empty);
                    if (result.Success)
                    {
                        EnterAuthenticatedShell();
                        RenderAll();
                    }
                    else
                    {
                        ShowLoginView();
                        if (_coordinator.CurrentCredentials is not null)
                        {
                            LoginScreen.PrefillUsername(_coordinator.CurrentCredentials.Username);
                            LoginScreen.ShowStatus(InfoBarSeverity.Warning, "Sitzung abgelaufen", result.Message);
                        }
                    }
                });
            }
            catch (Exception ex)
            {
                EnqueueOnUiThread(() =>
                {
                    LoginScreen.SetBusy(false, string.Empty);
                    ShowLoginView();
                    LoginScreen.ShowStatus(InfoBarSeverity.Error, "Fehler", ex.Message);
                });
            }
        }

        private async Task HandleDirectLoginAsync(UserCredentials creds)
        {
            if (string.IsNullOrWhiteSpace(creds.Username) || string.IsNullOrWhiteSpace(creds.Password))
            {
                LoginScreen.ShowStatus(InfoBarSeverity.Warning, "Eingabe fehlt", "Bitte TU-Benutzername und Passwort eingeben.");
                return;
            }

            LoginScreen.HideStatus();
            LoginScreen.SetBusy(true, "Anmeldung über TU Berlin Shibboleth läuft...");

            try
            {
                var result = await _coordinator.LoginDirectAsync(creds);
                EnqueueOnUiThread(async () =>
                {
                    LoginScreen.SetBusy(false, string.Empty);
                    if (result.Success)
                    {
                        LoginScreen.ClearPassword();
                        EnterAuthenticatedShell();
                        RenderAll();
                    }
                    else if (result.RequiresInteractiveLogin)
                    {
                        LoginScreen.ShowStatus(InfoBarSeverity.Informational, "Browser-Anmeldung erforderlich", result.Message);
                        await OpenWebViewLoginAsync(creds);
                    }
                    else
                    {
                        LoginScreen.ShowStatus(InfoBarSeverity.Error, "Anmeldung fehlgeschlagen", result.Message);
                    }
                });
            }
            catch (Exception ex)
            {
                EnqueueOnUiThread(() =>
                {
                    LoginScreen.SetBusy(false, string.Empty);
                    LoginScreen.ShowStatus(InfoBarSeverity.Error, "Fehler", ex.Message);
                });
            }
        }

        private async Task OpenWebViewLoginAsync(UserCredentials draft)
        {
            try
            {
                await WebOverlay.OpenForLoginAsync(draft);
            }
            catch (Exception ex)
            {
                WebOverlay.HideOverlay();
                LoginScreen.ShowStatus(InfoBarSeverity.Error, "WebView2-Fehler", ex.Message);
            }
        }

        private async Task HandleWebViewCookiesAsync(UserCredentials draft, List<StoredCookie> cookies)
        {
            var result = await _coordinator.CompleteWebViewLoginAsync(draft, cookies);
            EnqueueOnUiThread(() =>
            {
                if (result.Success)
                {
                    WebOverlay.HideOverlay();
                    EnterAuthenticatedShell();
                    RenderAll();
                }
                else
                {
                    WebOverlay.SetTitle("Shibboleth-Anmeldung (TU Berlin)");
                    LoginScreen.ShowStatus(InfoBarSeverity.Warning, "Sitzung unvollständig", result.Message);
                }
            });
        }

        private void ShowLoginView()
        {
            _autoSyncTimer.Stop();
            _countdownTimer.Stop();
            PnlMainShell.Visibility = Visibility.Collapsed;
            WebOverlay.HideOverlay();
            BtnBack.Visibility = Visibility.Collapsed;
            BtnForward.Visibility = Visibility.Collapsed;
            TxtSearch.Visibility = Visibility.Collapsed;
            LoginScreen.Visibility = Visibility.Visible;
            RefreshTitleBarPassthrough();
        }

        private void EnterAuthenticatedShell()
        {
            LoginScreen.Visibility = Visibility.Collapsed;
            WebOverlay.HideOverlay();
            PnlMainShell.Visibility = Visibility.Visible;
            BtnBack.Visibility = Visibility.Visible;
            BtnForward.Visibility = Visibility.Visible;
            TxtSearch.Visibility = Visibility.Visible;

            if (_coordinator.CurrentCredentials is not null)
            {
                _suppressAutoSyncEvent = true;
                TglAutoSync.IsOn = _coordinator.CurrentCredentials.AutoSyncEnabled;
                _suppressAutoSyncEvent = false;
            }

            if (TglAutoSync.IsOn) _autoSyncTimer.Start();
            _countdownTimer.Start();
            _navHistory.Reset("Dashboard");
            RefreshTitleBarPassthrough();
            SwitchSection("Dashboard", recordHistory: false);
        }

        private void OpenDocumentInNativeViewer(DocumentItem doc)
        {
            SwitchSection("PDFs & Dokumente");
            _ = _documentsView.OpenDocumentAsync(doc);
        }

        private void OpenMailInNativeReader(MailSummary mail)
        {
            SwitchSection("TU-Webmail");
            _ = _webmailView.OpenMailAsync(mail);
        }

        private void SwitchSection(string section, bool recordHistory = true)
        {
            if (recordHistory)
            {
                _navHistory.NavigateTo(section);
            }

            _activeSection = section;
            UpdateNavButtons();
            TuDashboardData data = _coordinator.CurrentData;

            switch (section)
            {
                case "Dashboard":
                    SectionHost.Content = _dashboardView;
                    _dashboardView.Render(data, _searchQuery);
                    break;
                case "Stundenplan & MOSES":
                    SectionHost.Content = _timetableView;
                    _timetableView.Render(data, _searchQuery);
                    break;
                case "Kurse & ISIS":
                    SectionHost.Content = _coursesView;
                    _coursesView.Render(data, _searchQuery);
                    break;
                case "Abgaben & Aufgaben":
                    SectionHost.Content = _assignmentsView;
                    _assignmentsView.Render(data, _searchQuery);
                    break;
                case "Prüfungen & Klausuren":
                    SectionHost.Content = _examsView;
                    _examsView.Render(data, _searchQuery);
                    break;
                case "ECTS & Fortschritt":
                    SectionHost.Content = _ectsView;
                    _ectsView.Render(data, _searchQuery);
                    break;
                case "PDFs & Dokumente":
                    SectionHost.Content = _documentsView;
                    _documentsView.Render(data, _searchQuery);
                    break;
                case "TU-Webmail":
                    SectionHost.Content = _webmailView;
                    _webmailView.Render(data, _searchQuery);
                    break;
                case "Einstellungen":
                    SectionHost.Content = _settingsHelpView;
                    _settingsHelpView.RenderSettings(_coordinator);
                    break;
                case "Hilfe":
                    SectionHost.Content = _settingsHelpView;
                    _settingsHelpView.RenderHelp(_coordinator);
                    break;
            }
        }

        private void RenderAll()
        {
            UpdateHeaderAndSidebar();
            UpdateSyncStatusInfoBar();
            SwitchSection(_activeSection, recordHistory: false);
        }

        private void UpdateNavButtons()
        {
            BtnBack.IsEnabled = _navHistory.CanGoBack || WebOverlay.Visibility == Visibility.Visible;
            BtnForward.IsEnabled = _navHistory.CanGoForward || WebOverlay.Visibility == Visibility.Visible;
        }

        private void NavigateBack()
        {
            if (LoginScreen.Visibility == Visibility.Visible) return;
            if (WebOverlay.TryGoBackOrClose())
            {
                UpdateNavButtons();
                return;
            }

            if (_navHistory.TryGoBack(out string prev))
            {
                SwitchSection(prev, recordHistory: false);
            }
        }

        private void NavigateForward()
        {
            if (LoginScreen.Visibility == Visibility.Visible) return;
            if (WebOverlay.TryGoForward())
            {
                UpdateNavButtons();
                return;
            }

            if (_navHistory.TryGoForward(out string next))
            {
                SwitchSection(next, recordHistory: false);
            }
        }

        private void BtnBack_Click(object sender, RoutedEventArgs e) => NavigateBack();
        private void BtnForward_Click(object sender, RoutedEventArgs e) => NavigateForward();

        private void AccelBack_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
        {
            NavigateBack();
            args.Handled = true;
        }

        private void AccelForward_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
        {
            NavigateForward();
            args.Handled = true;
        }

        private void RootGrid_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            var props = e.GetCurrentPoint(RootGrid).Properties;
            if (props.IsXButton1Pressed)
            {
                NavigateBack();
                e.Handled = true;
            }
            else if (props.IsXButton2Pressed)
            {
                NavigateForward();
                e.Handled = true;
            }
        }

        private void UpdateHeaderAndSidebar()
        {
            TuDashboardData data = _coordinator.CurrentData;
            string name = string.IsNullOrWhiteSpace(data.DisplayName) ? "TU-Nutzer" : data.DisplayName;
            string first = name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? name;
            TxtGreeting.Text = $"Willkommen zurück, {first}!";

            string lastSync = data.LastSyncedAt.HasValue ? $"{data.LastSyncedAt.Value.ToLocalTime():HH:mm} Uhr" : "noch nicht";
            TxtSubtitle.Text = $"{data.CurrentSemester.DisplayName} • Technische Universität Berlin • Letzter Sync: {lastSync}";
            TxtSemesterPill.Text = data.CurrentSemester.ShortCode;
            TxtSidebarUserProfile.Text = string.IsNullOrWhiteSpace(data.StudyProgram) ? name : $"{name} • {data.StudyProgram}";

            int openAssign = data.Assignments.Count(a => !a.IsSubmitted);
            BdgAssignments.Visibility = openAssign > 0 ? Visibility.Visible : Visibility.Collapsed;
            TxtBadgeAssignments.Text = $"{openAssign} offen";

            BdgExams.Visibility = data.RegisteredExams.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            TxtBadgeExams.Text = $"{data.RegisteredExams.Count} angemeldet";

            BdgEcts.Visibility = data.EctsSummary.TargetCredits > 0 ? Visibility.Visible : Visibility.Collapsed;
            TxtBadgeEcts.Text = $"{data.EctsSummary.EarnedCredits}/{data.EctsSummary.TargetCredits} LP";

            BdgWebmail.Visibility = data.UnreadMailCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            TxtBadgeWebmail.Text = $"{data.UnreadMailCount} neu";
        }

        private void UpdateSyncStatusInfoBar()
        {
            TuDashboardData data = _coordinator.CurrentData;
            if (!TglAutoSync.IsOn) { SetStatus(InfoBarSeverity.Warning, "Sync pausiert", "Auto-Sync deaktiviert"); return; }

            List<string> connected = new();
            if (data.IsisConnected) connected.Add("ISIS");
            if (data.MosesConnected) connected.Add("MOSES");
            if (data.WebmailConnected) connected.Add("Webmail");

            if (connected.Count == 3) SetStatus(InfoBarSeverity.Success, "Verbunden", "ISIS • MOSES • Webmail");
            else if (connected.Count > 0) SetStatus(InfoBarSeverity.Warning, "Teilweise verbunden", string.Join(" • ", connected));
            else SetStatus(InfoBarSeverity.Error, "Nicht verbunden", "Bitte erneut anmelden");
        }

        private void SetStatus(InfoBarSeverity severity, string title, string message)
        {
            InfSyncStatus.Severity = severity;
            InfSyncStatus.Title = title;
            InfSyncStatus.Message = message;
        }

        private async void BtnSyncNow_Click(object sender, RoutedEventArgs e) => await RunSyncAsync(showSpinner: true);

        private async Task RunSyncAsync(bool showSpinner)
        {
            if (_isSyncing) return;
            _isSyncing = true;
            _syncCts?.Cancel();
            _syncCts?.Dispose();
            _syncCts = new CancellationTokenSource();

            EnqueueOnUiThread(() =>
            {
                BtnSyncNow.IsEnabled = false;
                BtnSidebarSync.IsEnabled = false;
                if (showSpinner) { PrgSyncBusy.IsActive = true; PrgSyncBusy.Visibility = Visibility.Visible; }
                SetStatus(InfoBarSeverity.Informational, "Synchronisiere…", "ISIS • MOSES • Webmail");
            });

            try
            {
                await _coordinator.SyncAllAsync(_syncCts.Token);
                EnqueueOnUiThread(RenderAll);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { EnqueueOnUiThread(() => SetStatus(InfoBarSeverity.Error, "Sync-Fehler", ex.Message)); }
            finally
            {
                _isSyncing = false;
                EnqueueOnUiThread(() =>
                {
                    BtnSyncNow.IsEnabled = true;
                    BtnSidebarSync.IsEnabled = true;
                    PrgSyncBusy.IsActive = false;
                    PrgSyncBusy.Visibility = Visibility.Collapsed;
                });
            }
        }

        private void BtnToggleSidebar_Click(object sender, RoutedEventArgs e)
        {
            bool collapse = PnlSidebarContent.Visibility == Visibility.Visible;
            PnlSidebarContent.Visibility = collapse ? Visibility.Collapsed : Visibility.Visible;
            ColSidebar.MinWidth = collapse ? 0 : 220;
            ColSidebar.Width = collapse ? GridLength.Auto : new GridLength(2, GridUnitType.Star);
        }

        private void NavButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string section) SwitchSection(section);
        }

        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isInitialized) return;
            _searchQuery = TxtSearch.Text.Trim();
            SwitchSection(_activeSection, recordHistory: false);
            if (!string.IsNullOrEmpty(_searchQuery)) SetStatus(InfoBarSeverity.Informational, "Suche aktiv", $"Filter: \"{_searchQuery}\"");
            else UpdateSyncStatusInfoBar();
        }

        private async void TglAutoSync_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isInitialized || _suppressAutoSyncEvent || InfSyncStatus is null || _autoSyncTimer is null) return;
            if (TglAutoSync.IsOn) _autoSyncTimer.Start();
            else _autoSyncTimer.Stop();
            await _coordinator.SaveAutoSyncAsync(TglAutoSync.IsOn);
            UpdateSyncStatusInfoBar();
        }

        private async void BtnLogout_Click(object sender, RoutedEventArgs e)
        {
            ContentDialog dialog = new()
            {
                XamlRoot = Content.XamlRoot,
                Title = "Abmelden?",
                Content = "Möchtest du dich wirklich abmelden? Alle gespeicherten TU-Zugangsdaten und Sitzungscookies werden lokal gelöscht.",
                PrimaryButtonText = "Abmelden",
                CloseButtonText = "Abbrechen",
                DefaultButton = ContentDialogButton.Close
            };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            _autoSyncTimer.Stop();
            _countdownTimer.Stop();
            _syncCts?.Cancel();
            await _coordinator.LogoutAsync();
            WebOverlay.ClearCookies();

            EnqueueOnUiThread(() =>
            {
                LoginScreen.ClearSensitiveFields();
                TxtSearch.Text = string.Empty;
                _searchQuery = string.Empty;
                _activeSection = "Dashboard";
                _navHistory.Reset("Dashboard");
                ShowLoginView();
                LoginScreen.ShowStatus(InfoBarSeverity.Success, "Abgemeldet", "Deine Sitzung und gespeicherten Daten wurden entfernt.");
            });
        }
    }
}
