using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using StudyCompanion.Models;
using StudyCompanion.Services;
using Windows.Foundation;

namespace StudyCompanion.Views
{
    public sealed partial class WebViewOverlay : UserControl
    {
        private static readonly string[] CookieOrigins =
        {
            "https://isis.tu-berlin.de/",
            "https://moseskonto.tu-berlin.de/",
            "https://shibboleth.tubit.tu-berlin.de/",
            "https://idp.tu-berlin.de/",
            "https://webmail.tu-berlin.de/"
        };

        private TuSyncCoordinator? _coordinator;
        private WebView2? _activeWebView;
        private bool _isLoginMode;
        private bool _mosesHopDone;
        private int _lifecycleGen;
        private UserCredentials? _pendingProfile;

        private TypedEventHandler<CoreWebView2, CoreWebView2NavigationCompletedEventArgs>? _navCompletedHandler;
        private TypedEventHandler<CoreWebView2, CoreWebView2SourceChangedEventArgs>? _sourceChangedHandler;

        public event Func<UserCredentials, List<StoredCookie>, Task>? CookiesCaptured;
        public event Action? ClosedRequested;

        public WebViewOverlay()
        {
            InitializeComponent();
        }

        public void Initialize(TuSyncCoordinator coordinator)
        {
            _coordinator = coordinator;
            try
            {
                Directory.CreateDirectory(coordinator.WebViewDataDirectory);
                Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", coordinator.WebViewDataDirectory);
            }
            catch
            {
                // Fall back to default WebView2 profile folder if unavailable
            }
        }

        public async Task OpenForLoginAsync(UserCredentials profileDraft)
        {
            _pendingProfile = profileDraft;
            _isLoginMode = true;
            _mosesHopDone = false;

            TxtTitle.Text = "Shibboleth-Anmeldung (TU Berlin)";
            TxtUrl.Text = ShibbolethAuthService.IsisShibbolethEntryUrl;
            BtnCapture.Visibility = Visibility.Visible;
            Visibility = Visibility.Visible;

            await EnsureInitializedAsync(restoreCookies: false);
            _activeWebView?.CoreWebView2?.Navigate(ShibbolethAuthService.IsisShibbolethEntryUrl);
        }

        public async Task OpenUrlAsync(string url, string title)
        {
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out _))
            {
                return;
            }

            _isLoginMode = false;
            TxtTitle.Text = title;
            TxtUrl.Text = url;
            BtnCapture.Visibility = Visibility.Collapsed;
            Visibility = Visibility.Visible;

            await EnsureInitializedAsync(restoreCookies: true);
            _activeWebView?.CoreWebView2?.Navigate(url);
        }

        public void SetTitle(string title) => TxtTitle.Text = title;

        public void SetCaptureEnabled(bool enabled) => BtnCapture.IsEnabled = enabled;

        public void HideOverlay()
        {
            bool saveCookies = !_isLoginMode;
            _ = CloseAndTeardownAsync(saveCookies);
        }

        public bool TryGoBackOrClose()
        {
            if (Visibility != Visibility.Visible)
            {
                return false;
            }

            if (_activeWebView?.CoreWebView2 is not null && _activeWebView.CoreWebView2.CanGoBack)
            {
                _activeWebView.CoreWebView2.GoBack();
                return true;
            }

            HideOverlay();
            ClosedRequested?.Invoke();
            return true;
        }

        public bool TryGoForward()
        {
            if (Visibility != Visibility.Visible)
            {
                return false;
            }

            if (_activeWebView?.CoreWebView2 is not null && _activeWebView.CoreWebView2.CanGoForward)
            {
                _activeWebView.CoreWebView2.GoForward();
                return true;
            }

            return true;
        }

        public async Task ClearSessionAndStorageAsync()
        {
            try
            {
                _activeWebView?.CoreWebView2?.CookieManager.DeleteAllCookies();
            }
            catch
            {
                // Ignore WebView cleanup errors
            }

            await CloseAndTeardownAsync(saveCookies: false);

            if (_coordinator is not null)
            {
                string dataDir = _coordinator.WebViewDataDirectory;
                _ = Task.Run(async () =>
                {
                    await Task.Delay(400).ConfigureAwait(false);
                    try
                    {
                        if (Directory.Exists(dataDir))
                        {
                            Directory.Delete(dataDir, recursive: true);
                        }
                    }
                    catch
                    {
                        // Locked files will be cleared on next logout/launch
                    }
                });
            }
        }

        private async Task EnsureInitializedAsync(bool restoreCookies)
        {
            if (_activeWebView is not null && _activeWebView.CoreWebView2 is not null)
            {
                return;
            }

            int gen = Interlocked.Increment(ref _lifecycleGen);
            PnlStarting.Visibility = Visibility.Visible;
            PrgStarting.IsActive = true;

            try
            {
                if (_coordinator is not null)
                {
                    Directory.CreateDirectory(_coordinator.WebViewDataDirectory);
                    Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", _coordinator.WebViewDataDirectory);
                }

                WebView2 wv = new();
                _activeWebView = wv;
                WebViewHost.Child = wv;

                await wv.EnsureCoreWebView2Async();

                if (gen != Volatile.Read(ref _lifecycleGen) || _activeWebView != wv || wv.CoreWebView2 is null)
                {
                    wv.Close();
                    return;
                }

                _navCompletedHandler = CoreWebView2_NavigationCompleted;
                _sourceChangedHandler = (_, _) =>
                {
                    if (_activeWebView?.CoreWebView2 is { } core)
                    {
                        TxtUrl.Text = core.Source;
                    }
                };
                wv.CoreWebView2.NavigationCompleted += _navCompletedHandler;
                wv.CoreWebView2.SourceChanged += _sourceChangedHandler;

                if (restoreCookies && _coordinator is not null)
                {
                    List<StoredCookie> cookies = await _coordinator.GetActiveCookiesForWebViewAsync();
                    InjectCookiesIntoManager(wv.CoreWebView2.CookieManager, cookies);
                }
            }
            finally
            {
                if (gen == Volatile.Read(ref _lifecycleGen))
                {
                    PrgStarting.IsActive = false;
                    PnlStarting.Visibility = Visibility.Collapsed;
                }
            }
        }

        private async Task CloseAndTeardownAsync(bool saveCookies)
        {
            int gen = Interlocked.Increment(ref _lifecycleGen);
            _isLoginMode = false;
            Visibility = Visibility.Collapsed;
            PnlStarting.Visibility = Visibility.Collapsed;
            PrgStarting.IsActive = false;

            WebView2? wv = _activeWebView;
            _activeWebView = null;
            WebViewHost.Child = null;

            if (wv is null)
            {
                return;
            }

            try
            {
                if (saveCookies && _coordinator is not null && wv.CoreWebView2 is not null)
                {
                    List<StoredCookie> cookies = await ExtractCookiesFromManagerAsync(wv.CoreWebView2);
                    await _coordinator.SyncCookiesFromWebViewAsync(cookies);
                }
            }
            catch
            {
                // Best-effort cookie preservation before teardown
            }

            try
            {
                if (wv.CoreWebView2 is not null)
                {
                    if (_navCompletedHandler is not null)
                    {
                        wv.CoreWebView2.NavigationCompleted -= _navCompletedHandler;
                    }
                    if (_sourceChangedHandler is not null)
                    {
                        wv.CoreWebView2.SourceChanged -= _sourceChangedHandler;
                    }
                }
            }
            catch
            {
                // CoreWebView2 may already be closing
            }
            finally
            {
                _navCompletedHandler = null;
                _sourceChangedHandler = null;
            }

            try
            {
                wv.Close();
            }
            catch
            {
                // Ignore teardown errors
            }

            // Prompt finalization of WebView2 COM controller RCWs so msedgewebview2.exe exits promptly
            _ = Task.Run(async () =>
            {
                await Task.Delay(350).ConfigureAwait(false);
                if (gen != Volatile.Read(ref _lifecycleGen)) return;
                GC.Collect(2, GCCollectionMode.Forced, blocking: false);
                GC.WaitForPendingFinalizers();
                if (gen != Volatile.Read(ref _lifecycleGen)) return;
                GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
            });
        }

        private async void CoreWebView2_NavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
        {
            TxtUrl.Text = sender.Source;
            if (!_isLoginMode || !args.IsSuccess || !Uri.TryCreate(sender.Source, UriKind.Absolute, out Uri? uri))
            {
                return;
            }

            bool onIsisAuthed =
                uri.Host.Equals(ShibbolethAuthService.IsisExpectedHost, StringComparison.OrdinalIgnoreCase) &&
                !uri.AbsolutePath.StartsWith("/login/", StringComparison.OrdinalIgnoreCase) &&
                !uri.AbsolutePath.StartsWith("/auth/shibboleth", StringComparison.OrdinalIgnoreCase);

            if (onIsisAuthed && !_mosesHopDone)
            {
                _mosesHopDone = true;
                TxtTitle.Text = "ISIS erkannt – hole MOSES-Sitzung...";
                sender.Navigate(ShibbolethAuthService.MosesEntryUrl);
                return;
            }

            bool onMoses = uri.Host.Equals(ShibbolethAuthService.MosesExpectedHost, StringComparison.OrdinalIgnoreCase) &&
                           !uri.AbsolutePath.Contains("Shibboleth.sso", StringComparison.OrdinalIgnoreCase);

            if (_mosesHopDone && onMoses)
            {
                await CaptureCookiesAsync();
            }
        }

        private async void BtnCapture_Click(object sender, RoutedEventArgs e) => await CaptureCookiesAsync();

        private async Task CaptureCookiesAsync()
        {
            if (_activeWebView?.CoreWebView2 is null)
            {
                return;
            }

            BtnCapture.IsEnabled = false;
            TxtTitle.Text = "Cookies & TU-Daten werden geladen...";

            try
            {
                List<StoredCookie> collected = await ExtractCookiesFromManagerAsync(_activeWebView.CoreWebView2);
                if (CookiesCaptured is not null)
                {
                    await CookiesCaptured.Invoke(_pendingProfile ?? new UserCredentials(), collected);
                }
            }
            finally
            {
                BtnCapture.IsEnabled = true;
            }
        }

        private static async Task<List<StoredCookie>> ExtractCookiesFromManagerAsync(CoreWebView2 core)
        {
            List<StoredCookie> collected = new();
            HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

            foreach (string origin in CookieOrigins)
            {
                var cookies = await core.CookieManager.GetCookiesAsync(origin);
                foreach (CoreWebView2Cookie c in cookies)
                {
                    string key = $"{c.Domain}|{c.Path}|{c.Name}";
                    if (!seen.Add(key)) continue;

                    DateTimeOffset? expiresUtc = !c.IsSession && c.Expires > 0
                        ? DateTimeOffset.FromUnixTimeSeconds((long)Math.Floor(c.Expires))
                        : null;

                    collected.Add(new StoredCookie
                    {
                        Name = c.Name,
                        Value = c.Value,
                        Domain = c.Domain,
                        Path = c.Path,
                        Secure = c.IsSecure,
                        HttpOnly = c.IsHttpOnly,
                        ExpiresUtc = expiresUtc
                    });
                }
            }

            return collected;
        }

        private static void InjectCookiesIntoManager(CoreWebView2CookieManager manager, IEnumerable<StoredCookie> cookies)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            foreach (StoredCookie sc in cookies)
            {
                if (string.IsNullOrWhiteSpace(sc.Name) || string.IsNullOrWhiteSpace(sc.Domain))
                {
                    continue;
                }

                if (sc.ExpiresUtc.HasValue && sc.ExpiresUtc.Value <= now)
                {
                    continue;
                }

                try
                {
                    string path = string.IsNullOrWhiteSpace(sc.Path) ? "/" : sc.Path;
                    CoreWebView2Cookie wvCookie = manager.CreateCookie(sc.Name, sc.Value ?? string.Empty, sc.Domain.Trim(), path);
                    wvCookie.IsSecure = sc.Secure;
                    wvCookie.IsHttpOnly = sc.HttpOnly;
                    if (sc.ExpiresUtc.HasValue)
                    {
                        wvCookie.Expires = sc.ExpiresUtc.Value.ToUnixTimeSeconds();
                    }

                    manager.AddOrUpdateCookie(wvCookie);
                }
                catch
                {
                    // Skip cookies rejected by Chromium domain rules
                }
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            HideOverlay();
            ClosedRequested?.Invoke();
        }
    }
}
