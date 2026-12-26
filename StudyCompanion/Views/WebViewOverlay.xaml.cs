using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using StudyCompanion.Models;
using StudyCompanion.Services;

namespace StudyCompanion.Views
{
    public sealed partial class WebViewOverlay : UserControl
    {
        private static readonly string[] CookieOrigins =
        {
            "https://isis.tu-berlin.de/",
            "https://moseskonto.tu-berlin.de/",
            "https://shibboleth.tubit.tu-berlin.de/",
            "https://idp.tu-berlin.de/"
        };

        private bool _isLoginMode;
        private bool _mosesHopDone;
        private bool _eventsAttached;
        private UserCredentials? _pendingProfile;

        public event Func<UserCredentials, List<StoredCookie>, Task>? CookiesCaptured;
        public event Action? ClosedRequested;

        public WebViewOverlay()
        {
            InitializeComponent();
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

            await EnsureInitializedAsync();
            TuWebView.CoreWebView2.Navigate(ShibbolethAuthService.IsisShibbolethEntryUrl);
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

            await EnsureInitializedAsync();
            TuWebView.CoreWebView2.Navigate(url);
        }

        public void SetTitle(string title) => TxtTitle.Text = title;

        public void SetCaptureEnabled(bool enabled) => BtnCapture.IsEnabled = enabled;

        public void HideOverlay()
        {
            _isLoginMode = false;
            Visibility = Visibility.Collapsed;
        }

        public bool TryGoBackOrClose()
        {
            if (Visibility != Visibility.Visible)
            {
                return false;
            }

            if (TuWebView.CoreWebView2 is not null && TuWebView.CoreWebView2.CanGoBack)
            {
                TuWebView.CoreWebView2.GoBack();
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

            if (TuWebView.CoreWebView2 is not null && TuWebView.CoreWebView2.CanGoForward)
            {
                TuWebView.CoreWebView2.GoForward();
                return true;
            }

            return true;
        }

        public void ClearCookies()
        {
            try
            {
                if (TuWebView.CoreWebView2 is not null)
                {
                    TuWebView.CoreWebView2.CookieManager.DeleteAllCookies();
                    TuWebView.CoreWebView2.Navigate("about:blank");
                }
            }
            catch
            {
                // Ignore WebView cleanup errors
            }
        }

        private async Task EnsureInitializedAsync()
        {
            if (TuWebView.CoreWebView2 is null)
            {
                await TuWebView.EnsureCoreWebView2Async();
            }

            if (!_eventsAttached && TuWebView.CoreWebView2 is not null)
            {
                TuWebView.CoreWebView2.NavigationCompleted += CoreWebView2_NavigationCompleted;
                TuWebView.CoreWebView2.SourceChanged += (_, _) => TxtUrl.Text = TuWebView.CoreWebView2.Source;
                _eventsAttached = true;
            }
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
            if (TuWebView.CoreWebView2 is null)
            {
                return;
            }

            BtnCapture.IsEnabled = false;
            TxtTitle.Text = "Cookies & TU-Daten werden geladen...";

            try
            {
                List<StoredCookie> collected = new();
                HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

                foreach (string origin in CookieOrigins)
                {
                    var cookies = await TuWebView.CoreWebView2.CookieManager.GetCookiesAsync(origin);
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

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            HideOverlay();
            ClosedRequested?.Invoke();
        }
    }
}

