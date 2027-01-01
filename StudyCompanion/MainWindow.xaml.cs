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
        private readonly DispatcherQueueTimer _clockTimer;

        private readonly DashboardView _dashboardView = new();
        private readonly TimetableView _timetableView = new();
        private readonly CoursesView _coursesView = new();
        private readonly AssignmentsView _assignmentsView = new();
        private readonly ExamsView _examsView = new();
        private readonly WebmailView _webmailView = new();
        private readonly EctsView _ectsView = new();
        private readonly SettingsHelpView _settingsHelpView = new();

        private readonly OverlappedPresenter? _windowPresenter;
        private OverlappedPresenterState _currentWindowState;

        private bool _isInitialized;
        private bool _isSyncing;
        private bool _autoSyncEnabled = true;
        private bool _suppressNavSelectionEvent;
        private string _activeSection = NavKeys.Heute;
        private string _searchQuery = string.Empty;
        private ExternalLinkMode _defaultLinkMode = ExternalLinkMode.WebView;
        private PdfViewMode _pdfViewMode = PdfViewMode.Continuous;
        private CancellationTokenSource? _syncCts;

        public MainWindow()
        {
            _dispatcherQueue = DispatcherQueue.GetForCurrentThread();

            _autoSyncTimer = _dispatcherQueue.CreateTimer();
            _autoSyncTimer.Interval = TimeSpan.FromMinutes(60);
            _autoSyncTimer.Tick += async (_, _) =>
            {
                if (_coordinator.CurrentCredentials is not null && _autoSyncEnabled && !_isSyncing)
                {
                    await RunSyncAsync();
                }
            };

            _clockTimer = _dispatcherQueue.CreateTimer();
            _clockTimer.Interval = TimeSpan.FromMinutes(1);
            _clockTimer.Tick += (_, _) =>
            {
                if (_activeSection == NavKeys.Plan)
                {
                    _timetableView.RefreshCurrentTimeLine();
                }
            };

            InitializeComponent();

            // Apply saved preferences synchronously before first paint
            UiPreferences savedPrefs = _coordinator.LoadUiPreferencesSync();
            ApplyTheme(savedPrefs.Theme);
            ApplyNavigationMode(savedPrefs.NavigationMode);
            _defaultLinkMode = ParseLinkMode(savedPrefs.LinkTarget);
            _pdfViewMode = ParsePdfViewMode(savedPrefs.PdfViewMode);
            _coursesView.SetPdfViewMode(_pdfViewMode);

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
                _clockTimer.Stop();
                _syncCts?.Cancel();
                _syncCts?.Dispose();
                _backdropHelper.Dispose();
                _coordinator.Dispose();
            };

            _ = InitializeSessionAsync();
        }

        private void RootGrid_Loaded(object sender, RoutedEventArgs e)
        {
            if (NavView.SettingsItem is NavigationViewItem settingsItem)
            {
                settingsItem.Content = "Einstellungen";
                ToolTipService.SetToolTip(settingsItem, "Einstellungen");
            }

            _backdropHelper.UpdateTheme(RootGrid.ActualTheme);
        }

        // Seamless TitleBar -> NavigationView border alignment (WinUI-Gallery workaround)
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
            WebOverlay.Initialize(_coordinator);
            _timetableView.Initialize(_coordinator);
            _coursesView.Initialize(_coordinator);
            _webmailView.Initialize(_coordinator);
            _ectsView.Initialize(_coordinator);

            LoginScreen.DirectLoginRequested += async creds => await HandleDirectLoginAsync(creds);
            LoginScreen.WebViewLoginRequested += async creds => await OpenWebViewLoginAsync(creds);
            WebOverlay.CookiesCaptured += HandleWebViewCookiesAsync;
            WebOverlay.ClosedRequested += UpdateNavigationChrome;

            _dashboardView.NavigateRequested += s => SwitchSection(s);
            _dashboardView.OpenExternalLinkRequested += OpenExternalLink;
            _dashboardView.AssignmentCompletedToggled += async (id, completed) =>
            {
                await _coordinator.SetAssignmentCompletedAsync(id, completed);
                EnqueueOnUiThread(() =>
                {
                    UpdateBadgesAndSyncStatus();
                    _dashboardView.Render(_coordinator.CurrentData, _searchQuery);
                });
            };

            _timetableView.OpenExternalLinkRequested += OpenExternalLink;
            _timetableView.TimetableChanged += RenderAll;

            _coursesView.OpenExternalLinkRequested += OpenExternalLink;
            _coursesView.ViewerStateChanged += UpdateNavigationChrome;

            _assignmentsView.OpenExternalLinkRequested += OpenExternalLink;
            _assignmentsView.CompletedToggled += async (id, completed) =>
            {
                await _coordinator.SetAssignmentCompletedAsync(id, completed);
                EnqueueOnUiThread(() =>
                {
                    UpdateBadgesAndSyncStatus();
                    _assignmentsView.Render(_coordinator.CurrentData, _searchQuery);
                });
            };

            _examsView.OpenExternalLinkRequested += OpenExternalLink;

            _webmailView.OpenExternalLinkRequested += OpenExternalLink;
            _webmailView.DetailStateChanged += UpdateNavigationChrome;

            _ectsView.EctsDataChanged += UpdateBadgesAndSyncStatus;

            _settingsHelpView.ReauthRequested += async () =>
                await OpenWebViewLoginAsync(_coordinator.CurrentCredentials ?? new UserCredentials());
            _settingsHelpView.LogoutRequested += () => Logout_Click();
            _settingsHelpView.ThemeChanged += async theme =>
            {
                ApplyTheme(theme);
                await _coordinator.SaveUiPreferencesAsync(theme, GetCurrentNavModeString(), GetCurrentLinkTargetString(), GetCurrentPdfViewModeString());
            };
            _settingsHelpView.NavigationModeChanged += async mode =>
            {
                ApplyNavigationMode(mode);
                await _coordinator.SaveUiPreferencesAsync(GetCurrentThemeString(), mode, GetCurrentLinkTargetString(), GetCurrentPdfViewModeString());
            };
            _settingsHelpView.LinkTargetChanged += async target =>
            {
                _defaultLinkMode = ParseLinkMode(target);
                await _coordinator.SaveUiPreferencesAsync(GetCurrentThemeString(), GetCurrentNavModeString(), target, GetCurrentPdfViewModeString());
            };
            _settingsHelpView.PdfViewModeChanged += async mode =>
            {
                _pdfViewMode = ParsePdfViewMode(mode);
                _coursesView.SetPdfViewMode(_pdfViewMode);
                await _coordinator.SaveUiPreferencesAsync(GetCurrentThemeString(), GetCurrentNavModeString(), GetCurrentLinkTargetString(), GetCurrentPdfViewModeString());
            };
            _settingsHelpView.AutoSyncChanged += async enabled =>
            {
                _autoSyncEnabled = enabled;
                if (enabled) _autoSyncTimer.Start();
                else _autoSyncTimer.Stop();
                await _coordinator.SaveAutoSyncAsync(enabled);
                UpdateSyncInfoBar();
            };
            _settingsHelpView.IcsUrlUpdated += RenderAll;
        }

        private void OpenExternalLink(string url, string title, ExternalLinkMode? modeOverride = null)
        {
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
            {
                return;
            }

            ExternalLinkMode effective = modeOverride ?? _defaultLinkMode;
            if (effective == ExternalLinkMode.SystemBrowser)
            {
                _ = Windows.System.Launcher.LaunchUriAsync(uri);
            }
            else
            {
                _ = WebOverlay.OpenUrlAsync(url, title);
                UpdateNavigationChrome();
            }
        }

        private static ExternalLinkMode ParseLinkMode(string? raw) =>
            string.Equals(raw, "SystemBrowser", StringComparison.OrdinalIgnoreCase)
                ? ExternalLinkMode.SystemBrowser
                : ExternalLinkMode.WebView;

        private string GetCurrentLinkTargetString() =>
            _defaultLinkMode == ExternalLinkMode.SystemBrowser ? "SystemBrowser" : "WebView";

        private static PdfViewMode ParsePdfViewMode(string? raw) =>
            string.Equals(raw, "SinglePage", StringComparison.OrdinalIgnoreCase)
                ? PdfViewMode.SinglePage
                : PdfViewMode.Continuous;

        private string GetCurrentPdfViewModeString() =>
            _pdfViewMode == PdfViewMode.SinglePage ? "SinglePage" : "Continuous";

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
            _clockTimer.Stop();
            NavView.Visibility = Visibility.Collapsed;
            WebOverlay.HideOverlay();
            SearchBox.Visibility = Visibility.Collapsed;
            AppTitleBar.IsBackButtonVisible = false;
            AppTitleBar.IsPaneToggleButtonVisible = false;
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
                _autoSyncEnabled = creds.AutoSyncEnabled;
                ApplyTheme(creds.PreferredTheme);
                ApplyNavigationMode(creds.PreferredNavigationMode);
                _defaultLinkMode = ParseLinkMode(creds.PreferredLinkTarget);
                _pdfViewMode = ParsePdfViewMode(creds.PreferredPdfViewMode);
                _coursesView.SetPdfViewMode(_pdfViewMode);
            }

            UpdatePaneToggleVisibility();
            if (_autoSyncEnabled) _autoSyncTimer.Start();
            _clockTimer.Start();
            _navHistory.Reset(NavKeys.Heute);
            SwitchSection(NavKeys.Heute, recordHistory: false);
        }

        private void SwitchSection(string sectionKey, bool recordHistory = true)
        {
            if (recordHistory)
            {
                _navHistory.NavigateTo(sectionKey);
            }

            _activeSection = sectionKey;
            SyncNavViewSelection(sectionKey);
            UpdateNavigationChrome();

            TuDashboardData data = _coordinator.CurrentData;
            CourseColorHelper.RebuildMap(data);

            switch (sectionKey)
            {
                case NavKeys.Heute:
                    SectionHost.Content = _dashboardView;
                    _dashboardView.Render(data, _searchQuery);
                    break;
                case NavKeys.Plan:
                    SectionHost.Content = _timetableView;
                    _timetableView.Render(data, _searchQuery);
                    break;
                case NavKeys.Abgaben:
                    SectionHost.Content = _assignmentsView;
                    _assignmentsView.Render(data, _searchQuery);
                    break;
                case NavKeys.Kurse:
                    SectionHost.Content = _coursesView;
                    _coursesView.Render(data, _searchQuery);
                    break;
                case NavKeys.Pruefungen:
                    SectionHost.Content = _examsView;
                    _examsView.Render(data, _searchQuery);
                    break;
                case NavKeys.Lp:
                    SectionHost.Content = _ectsView;
                    _ectsView.Render(data, _searchQuery);
                    break;
                case NavKeys.Mail:
                    SectionHost.Content = _webmailView;
                    _webmailView.Render(data, _searchQuery);
                    break;
                case NavKeys.Einstellungen:
                    SectionHost.Content = _settingsHelpView;
                    _settingsHelpView.RenderSettings(
                        _coordinator,
                        GetCurrentThemeString(),
                        GetCurrentNavModeString(),
                        GetCurrentLinkTargetString(),
                        GetCurrentPdfViewModeString(),
                        _autoSyncEnabled);
                    break;
            }
        }

        private void SyncNavViewSelection(string sectionKey)
        {
            _suppressNavSelectionEvent = true;
            try
            {
                NavView.SelectedItem = sectionKey switch
                {
                    NavKeys.Heute => NavHeute,
                    NavKeys.Plan => NavPlan,
                    NavKeys.Abgaben => NavAbgaben,
                    NavKeys.Kurse => NavKurse,
                    NavKeys.Pruefungen => NavPruefungen,
                    NavKeys.Lp => NavLp,
                    NavKeys.Mail => NavMail,
                    NavKeys.Einstellungen => NavView.SettingsItem,
                    _ => NavHeute
                };
            }
            finally
            {
                _suppressNavSelectionEvent = false;
            }
        }

        private void RenderAll()
        {
            CourseColorHelper.RebuildMap(_coordinator.CurrentData);
            UpdateBadgesAndSyncStatus();
            UpdateSyncInfoBar();
            SwitchSection(_activeSection, recordHistory: false);
        }

        private void UpdateBadgesAndSyncStatus()
        {
            TuDashboardData data = _coordinator.CurrentData;

            int openAssign = data.Assignments.Count(a => a.IsOpen);
            BdgAssignments.Value = openAssign;
            BdgAssignments.Visibility = openAssign > 0 ? Visibility.Visible : Visibility.Collapsed;

            BdgWebmail.Value = data.UnreadMailCount;
            BdgWebmail.Visibility = data.UnreadMailCount > 0 ? Visibility.Visible : Visibility.Collapsed;

            if (_isSyncing)
            {
                NavSync.Content = "Wird abgeglichen…";
                ToolTipService.SetToolTip(NavSync, "Daten werden abgeglichen…");
            }
            else if (data.LastSyncedAt.HasValue)
            {
                string label = $"Aktualisiert {data.LastSyncedAt.Value.ToLocalTime():HH:mm} Uhr";
                NavSync.Content = label;
                ToolTipService.SetToolTip(NavSync, $"{label} – klicken zum erneuten Abgleich");
            }
            else
            {
                NavSync.Content = "Jetzt abgleichen";
                ToolTipService.SetToolTip(NavSync, "Daten von ISIS, MOSES und Mail abgleichen");
            }
        }

        private void UpdateSyncInfoBar()
        {
            TuDashboardData data = _coordinator.CurrentData;
            List<string> connected = new();
            if (data.IsisConnected) connected.Add("ISIS");
            if (data.MosesConnected) connected.Add("MOSES");
            if (data.WebmailConnected) connected.Add("Mail");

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
                ShowInfoBar(InfoBarSeverity.Error, "Nicht verbunden", "Bitte in den Einstellungen erneut anmelden.");
            }
            else
            {
                InfSyncStatus.IsOpen = false;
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
            bool pdfOpen = _activeSection == NavKeys.Kurse && _coursesView.IsPdfViewerOpen;
            bool mailDetailOpen = _activeSection == NavKeys.Mail && _webmailView.IsMobileDetailOpen;

            AppTitleBar.IsBackButtonVisible =
                NavView.Visibility == Visibility.Visible &&
                (_navHistory.CanGoBack || overlayOpen || pdfOpen || mailDetailOpen);
        }

        private void NavigateBack()
        {
            if (LoginScreen.Visibility == Visibility.Visible) return;
            if (WebOverlay.TryGoBackOrClose()) { UpdateNavigationChrome(); return; }
            if (_activeSection == NavKeys.Kurse && _coursesView.TryNavigateBackInViewerOrClose()) { UpdateNavigationChrome(); return; }
            if (_activeSection == NavKeys.Mail && _webmailView.TryCloseMobileDetail()) { UpdateNavigationChrome(); return; }
            if (_navHistory.TryGoBack(out string prev)) SwitchSection(prev, recordHistory: false);
        }

        private void NavigateForward()
        {
            if (LoginScreen.Visibility == Visibility.Visible) return;
            if (WebOverlay.TryGoForward()) { UpdateNavigationChrome(); return; }
            if (_activeSection == NavKeys.Kurse && _coursesView.TryNavigateForwardInViewer()) { UpdateNavigationChrome(); return; }
            if (_navHistory.TryGoForward(out string next)) SwitchSection(next, recordHistory: false);
        }

        private void AppTitleBar_BackRequested(TitleBar sender, object args) => NavigateBack();
        private void AppTitleBar_PaneToggleRequested(TitleBar sender, object args) => NavView.IsPaneOpen = !NavView.IsPaneOpen;
        private void NavView_DisplayModeChanged(NavigationView sender, NavigationViewDisplayModeChangedEventArgs args) => UpdatePaneToggleVisibility();

        private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
        {
            if (!_isInitialized || _suppressNavSelectionEvent) return;
            if (args.IsSettingsSelected)
            {
                SwitchSection(NavKeys.Einstellungen);
                return;
            }
            if (args.SelectedItemContainer is NavigationViewItem item &&
                item.Tag is string tag &&
                !tag.StartsWith("Action", StringComparison.Ordinal))
            {
                SwitchSection(tag);
            }
        }

        private async void NavView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
        {
            if (args.InvokedItemContainer?.Tag is string tag && tag == "ActionSync")
            {
                await RunSyncAsync();
            }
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

        private async Task RunSyncAsync()
        {
            if (_isSyncing) return;
            _isSyncing = true;
            _syncCts?.Cancel();
            _syncCts?.Dispose();
            _syncCts = new CancellationTokenSource();

            EnqueueOnUiThread(() =>
            {
                UpdateBadgesAndSyncStatus();
                SyncSpinStoryboard.Begin();
            });

            try
            {
                await _coordinator.SyncAllAsync(_syncCts.Token);
                EnqueueOnUiThread(RenderAll);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                EnqueueOnUiThread(() => ShowInfoBar(InfoBarSeverity.Error, "Abgleich fehlgeschlagen", ex.Message));
            }
            finally
            {
                _isSyncing = false;
                EnqueueOnUiThread(() =>
                {
                    SyncSpinStoryboard.Stop();
                    SyncIconRotate.Angle = 0;
                    UpdateBadgesAndSyncStatus();
                });
            }
        }

        private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            if (!_isInitialized) return;
            _searchQuery = sender.Text.Trim();
            SwitchSection(_activeSection, recordHistory: false);
        }

        private async void Logout_Click()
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
            _clockTimer.Stop();
            _syncCts?.Cancel();
            await _coordinator.LogoutAsync();
            await WebOverlay.ClearSessionAndStorageAsync();
            _coursesView.ResetSelection();

            EnqueueOnUiThread(() =>
            {
                LoginScreen.ClearSensitiveFields();
                SearchBox.Text = string.Empty;
                _searchQuery = string.Empty;
                _activeSection = NavKeys.Heute;
                _navHistory.Reset(NavKeys.Heute);
                ShowLoginView();
                LoginScreen.ShowStatus(InfoBarSeverity.Success, "Abgemeldet", "Deine Sitzung und gespeicherten Daten wurden entfernt.");
            });
        }
    }
}
