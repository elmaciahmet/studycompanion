using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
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
        private readonly BackdropHelper _backdropHelper = new();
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

        private readonly OverlappedPresenter? _windowPresenter;
        private OverlappedPresenterState _currentWindowState;

        private bool _isInitialized;
        private bool _isSyncing;
        private bool _suppressAutoSyncEvent;
        private bool _suppressNavSelectionEvent;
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

            // Apply saved theme & navigation mode synchronously BEFORE first paint
            UiPreferences savedPrefs = _coordinator.LoadUiPreferencesSync();
            ApplyTheme(savedPrefs.Theme);
            ApplyNavigationMode(savedPrefs.NavigationMode);

            ExtendsContentIntoTitleBar = true;
            SetTitleBar(AppTitleBar);
            AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;

            _backdropHelper.Attach(this, RootGrid);

            string appIconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
            if (File.Exists(appIconPath))
            {
                AppWindow.SetIcon(appIconPath);
            }

            if (AppWindow.Presenter is OverlappedPresenter presenter)
            {
                _windowPresenter = presenter;
                _currentWindowState = presenter.State;
                AdjustNavigationViewMargin(force: true);
                AppWindow.Changed += (_, _) => AdjustNavigationViewMargin();
            }

            RootGrid.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(RootGrid_PointerPressed), handledEventsToo: true);

            TryLoadCustomTuLogo();
            WireChildViews();
            _isInitialized = true;

            Closed += (_, _) =>
            {
                _autoSyncTimer.Stop();
                _countdownTimer.Stop();
                _syncCts?.Cancel();
                _syncCts?.Dispose();
                _backdropHelper.Dispose();
                _coordinator.Dispose();
            };

            _ = InitializeSessionAsync();
        }

        private void RootGrid_Loaded(object sender, RoutedEventArgs e)
        {
            _backdropHelper.UpdateTheme(RootGrid.ActualTheme);
        }

        // Workaround from WinUI-Gallery for WinUI issue #9934 (seamless TitleBar -> NavigationView border)
        private void AdjustNavigationViewMargin(bool force = false)
        {
            if (_windowPresenter is null || (_windowPresenter.State == _currentWindowState && !force))
            {
                return;
            }

            NavView.Margin = _windowPresenter.State == OverlappedPresenterState.Maximized
                ? new Thickness(0, -1, 0, 0)
                : new Thickness(0, -2, 0, 0);
            _currentWindowState = _windowPresenter.State;
        }

        private void WireChildViews()
        {
            _documentsView.Initialize(_coordinator);
            _webmailView.Initialize(_coordinator);
            _ectsView.Initialize(_coordinator);

            LoginScreen.DirectLoginRequested += async creds => await HandleDirectLoginAsync(creds);
            LoginScreen.WebViewLoginRequested += async creds => await OpenWebViewLoginAsync(creds);
            WebOverlay.CookiesCaptured += HandleWebViewCookiesAsync;
            WebOverlay.ClosedRequested += UpdateNavigationChrome;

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
            _settingsHelpView.ThemeChanged += async theme =>
            {
                ApplyTheme(theme);
                await _coordinator.SaveUiPreferencesAsync(theme, GetCurrentNavModeString());
            };
            _settingsHelpView.NavigationModeChanged += async mode =>
            {
                ApplyNavigationMode(mode);
                await _coordinator.SaveUiPreferencesAsync(GetCurrentThemeString(), mode);
            };
        }

        private void ApplyTheme(string theme)
        {
            RootGrid.RequestedTheme = theme switch
            {
                "Dark" => ElementTheme.Dark,
                "Light" => ElementTheme.Light,
                _ => ElementTheme.Default
            };
            _backdropHelper.UpdateTheme(RootGrid.ActualTheme);
        }

        private string GetCurrentThemeString() => RootGrid.RequestedTheme switch
        {
            ElementTheme.Dark => "Dark",
            ElementTheme.Light => "Light",
            _ => "Default"
        };

        private void ApplyNavigationMode(string mode)
        {
            NavView.PaneDisplayMode = mode.Equals("Top", StringComparison.OrdinalIgnoreCase)
                ? NavigationViewPaneDisplayMode.Top
                : NavigationViewPaneDisplayMode.Auto;
            UpdatePaneToggleVisibility();
        }

        private string GetCurrentNavModeString() =>
            NavView.PaneDisplayMode == NavigationViewPaneDisplayMode.Top ? "Top" : "Left";

        private void UpdatePaneToggleVisibility()
        {
            AppTitleBar.IsPaneToggleButtonVisible =
                NavView.Visibility == Visibility.Visible &&
                NavView.PaneDisplayMode != NavigationViewPaneDisplayMode.Top;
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
                    TitleBarIcon.ImageSource = bmp;
                    LoginScreen.SetLogo(bmp);
                    return;
                }
                catch { }
            }

            string ico = Path.Combine(assetsDir, "AppIcon.ico");
            if (File.Exists(ico))
            {
                TitleBarIcon.ImageSource = new BitmapImage(new Uri(ico));
            }
        }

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
                UpdateNavigationChrome();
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
            NavView.Visibility = Visibility.Collapsed;
            WebOverlay.HideOverlay();
            SearchBox.Visibility = Visibility.Collapsed;
            AppTitleBar.IsBackButtonVisible = false;
            AppTitleBar.IsPaneToggleButtonVisible = false;
            BtnForward.Visibility = Visibility.Collapsed;
            LoginScreen.Visibility = Visibility.Visible;
        }

        private void EnterAuthenticatedShell()
        {
            LoginScreen.Visibility = Visibility.Collapsed;
            WebOverlay.HideOverlay();
            NavView.Visibility = Visibility.Visible;
            SearchBox.Visibility = Visibility.Visible;

            if (_coordinator.CurrentCredentials is { } creds)
            {
                _suppressAutoSyncEvent = true;
                TglAutoSync.IsOn = creds.AutoSyncEnabled;
                _suppressAutoSyncEvent = false;
                ApplyTheme(creds.PreferredTheme);
                ApplyNavigationMode(creds.PreferredNavigationMode);
            }

            UpdatePaneToggleVisibility();
            if (TglAutoSync.IsOn) _autoSyncTimer.Start();
            _countdownTimer.Start();
            _navHistory.Reset("Dashboard");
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
            SyncNavViewSelection(section);
            UpdateNavigationChrome();

            TuDashboardData data = _coordinator.CurrentData;
            if (section == "Dashboard")
            {
                string first = (string.IsNullOrWhiteSpace(data.DisplayName) ? "TU-Nutzer" : data.DisplayName)
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "TU-Nutzer";
                TxtPageTitle.Text = $"Willkommen zurück, {first}";
            }
            else
            {
                TxtPageTitle.Text = section;
            }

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
                    _settingsHelpView.RenderSettings(_coordinator, GetCurrentThemeString(), GetCurrentNavModeString());
                    break;
                case "Hilfe":
                    SectionHost.Content = _settingsHelpView;
                    _settingsHelpView.RenderHelp(_coordinator);
                    break;
            }
        }

        private void SyncNavViewSelection(string section)
        {
            _suppressNavSelectionEvent = true;
            try
            {
                NavView.SelectedItem = section switch
                {
                    "Dashboard" => NavDashboard,
                    "Stundenplan & MOSES" => NavTimetable,
                    "Kurse & ISIS" => NavCourses,
                    "Abgaben & Aufgaben" => NavAssignments,
                    "Prüfungen & Klausuren" => NavExams,
                    "ECTS & Fortschritt" => NavEcts,
                    "PDFs & Dokumente" => NavDocuments,
                    "TU-Webmail" => NavWebmail,
                    "Hilfe" => NavHelp,
                    "Einstellungen" => NavView.SettingsItem,
                    _ => NavDashboard
                };
            }
            finally
            {
                _suppressNavSelectionEvent = false;
            }
        }

        private void RenderAll()
        {
            UpdateHeaderAndSidebar();
            UpdateSyncStatusInfoBar();
            SwitchSection(_activeSection, recordHistory: false);
        }

        private void UpdateHeaderAndSidebar()
        {
            TuDashboardData data = _coordinator.CurrentData;
            string name = string.IsNullOrWhiteSpace(data.DisplayName) ? "TU-Nutzer" : data.DisplayName;
            string lastSync = data.LastSyncedAt.HasValue ? $"{data.LastSyncedAt.Value.ToLocalTime():HH:mm} Uhr" : "noch nicht";

            TxtSubtitle.Text = $"{data.CurrentSemester.DisplayName} • Letzter Sync: {lastSync}";
            TxtSemesterPill.Text = data.CurrentSemester.ShortCode;
            TxtSidebarUserName.Text = name;
            TxtSidebarStudyProgram.Text = string.IsNullOrWhiteSpace(data.StudyProgram) ? "TU Berlin" : data.StudyProgram;
            ProfileAvatar.DisplayName = name;

            int openAssign = data.Assignments.Count(a => !a.IsSubmitted);
            BdgAssignments.Value = openAssign;
            BdgAssignments.Visibility = openAssign > 0 ? Visibility.Visible : Visibility.Collapsed;

            BdgExams.Value = data.RegisteredExams.Count;
            BdgExams.Visibility = data.RegisteredExams.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            BdgEcts.Value = data.EctsSummary.EarnedCredits;
            BdgEcts.Visibility = data.EctsSummary.EarnedCredits > 0 ? Visibility.Visible : Visibility.Collapsed;

            BdgWebmail.Value = data.UnreadMailCount;
            BdgWebmail.Visibility = data.UnreadMailCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateSyncStatusInfoBar()
        {
            TuDashboardData data = _coordinator.CurrentData;
            if (!TglAutoSync.IsOn)
            {
                ShowInfoBar(InfoBarSeverity.Warning, "Sync pausiert", "Auto-Sync ist deaktiviert.");
                return;
            }

            List<string> connected = new();
            if (data.IsisConnected) connected.Add("ISIS");
            if (data.MosesConnected) connected.Add("MOSES");
            if (data.WebmailConnected) connected.Add("Webmail");

            if (connected.Count == 3)
            {
                InfSyncStatus.IsOpen = false;
            }
            else if (connected.Count > 0)
            {
                ShowInfoBar(InfoBarSeverity.Warning, "Teilweise verbunden", $"Aktiv: {string.Join(" • ", connected)}");
            }
            else if (data.LastSyncedAt.HasValue)
            {
                ShowInfoBar(InfoBarSeverity.Error, "Nicht verbunden", "Bitte erneut anmelden.");
            }
        }

        private void ShowInfoBar(InfoBarSeverity severity, string title, string message)
        {
            InfSyncStatus.Severity = severity;
            InfSyncStatus.Title = title;
            InfSyncStatus.Message = message;
            InfSyncStatus.IsOpen = true;
        }

        private void UpdateNavigationChrome()
        {
            bool overlayOpen = WebOverlay.Visibility == Visibility.Visible;
            AppTitleBar.IsBackButtonVisible = NavView.Visibility == Visibility.Visible && (_navHistory.CanGoBack || overlayOpen);
            BtnForward.Visibility = NavView.Visibility == Visibility.Visible && (_navHistory.CanGoForward || overlayOpen)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void NavigateBack()
        {
            if (LoginScreen.Visibility == Visibility.Visible) return;
            if (WebOverlay.TryGoBackOrClose()) { UpdateNavigationChrome(); return; }
            if (_navHistory.TryGoBack(out string prev)) SwitchSection(prev, recordHistory: false);
        }

        private void NavigateForward()
        {
            if (LoginScreen.Visibility == Visibility.Visible) return;
            if (WebOverlay.TryGoForward()) { UpdateNavigationChrome(); return; }
            if (_navHistory.TryGoForward(out string next)) SwitchSection(next, recordHistory: false);
        }

        private void AppTitleBar_BackRequested(TitleBar sender, object args) => NavigateBack();
        private void AppTitleBar_PaneToggleRequested(TitleBar sender, object args) => NavView.IsPaneOpen = !NavView.IsPaneOpen;
        private void NavView_DisplayModeChanged(NavigationView sender, NavigationViewDisplayModeChangedEventArgs args) => UpdatePaneToggleVisibility();
        private void BtnForward_Click(object sender, RoutedEventArgs e) => NavigateForward();

        private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
        {
            if (!_isInitialized || _suppressNavSelectionEvent) return;
            if (args.IsSettingsSelected)
            {
                SwitchSection("Einstellungen");
                return;
            }
            if (args.SelectedItemContainer is NavigationViewItem item && item.Tag is string tag && !tag.StartsWith("Action", StringComparison.Ordinal))
            {
                SwitchSection(tag);
            }
        }

        private async void NavView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
        {
            if (args.InvokedItemContainer?.Tag is not string tag) return;
            if (tag == "ActionSync") await RunSyncAsync(showSpinner: true);
            else if (tag == "ActionLogout") BtnLogout_Click(this, new RoutedEventArgs());
        }

        private void CtrlF_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
        {
            if (SearchBox.Visibility == Visibility.Visible)
            {
                SearchBox.Focus(FocusState.Keyboard);
                args.Handled = true;
            }
        }

        private void AccelBack_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { NavigateBack(); args.Handled = true; }
        private void AccelForward_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { NavigateForward(); args.Handled = true; }

        private void RootGrid_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            var props = e.GetCurrentPoint(RootGrid).Properties;
            if (props.IsXButton1Pressed) { NavigateBack(); e.Handled = true; }
            else if (props.IsXButton2Pressed) { NavigateForward(); e.Handled = true; }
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
                if (showSpinner) { PrgSyncBusy.IsActive = true; PrgSyncBusy.Visibility = Visibility.Visible; }
            });

            try
            {
                await _coordinator.SyncAllAsync(_syncCts.Token);
                EnqueueOnUiThread(RenderAll);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { EnqueueOnUiThread(() => ShowInfoBar(InfoBarSeverity.Error, "Sync-Fehler", ex.Message)); }
            finally
            {
                _isSyncing = false;
                EnqueueOnUiThread(() =>
                {
                    BtnSyncNow.IsEnabled = true;
                    PrgSyncBusy.IsActive = false;
                    PrgSyncBusy.Visibility = Visibility.Collapsed;
                });
            }
        }

        private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            if (!_isInitialized) return;
            _searchQuery = sender.Text.Trim();
            SwitchSection(_activeSection, recordHistory: false);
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
                SearchBox.Text = string.Empty;
                _searchQuery = string.Empty;
                _activeSection = "Dashboard";
                _navHistory.Reset("Dashboard");
                ShowLoginView();
                LoginScreen.ShowStatus(InfoBarSeverity.Success, "Abgemeldet", "Deine Sitzung und gespeicherten Daten wurden entfernt.");
            });
        }
    }
}
