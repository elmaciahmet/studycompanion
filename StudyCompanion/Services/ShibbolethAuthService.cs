using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using StudyCompanion.Models;

namespace StudyCompanion.Services
{
    public sealed class ShibbolethAuthService : IDisposable
    {
        public const string IsisShibbolethEntryUrl = "https://isis.tu-berlin.de/auth/shibboleth/index.php";
        public const string IsisExpectedHost = "isis.tu-berlin.de";
        public const string MosesEntryUrl = "https://moseskonto.tu-berlin.de/moses/index.html";
        public const string MosesExpectedHost = "moseskonto.tu-berlin.de";
        public const string ShibbolethLogoutUrl = "https://shibboleth.tubit.tu-berlin.de/idp/profile/Logout";

        private static readonly string[] CookieDomains =
        {
            "https://isis.tu-berlin.de/",
            "https://moseskonto.tu-berlin.de/",
            "https://shibboleth.tubit.tu-berlin.de/",
            "https://idp.tu-berlin.de/",
            "https://tu-berlin.de/"
        };

        private const string BrowserUserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

        private CookieContainer _cookies = new();
        private HttpClientHandler _handler = null!;
        private HttpClient _client = null!;

        public CookieContainer Cookies => _cookies;
        public HttpClient Client => _client;

        public ShibbolethAuthService()
        {
            RecreateHttpClient();
        }

        private void RecreateHttpClient()
        {
            _client?.Dispose();
            _handler?.Dispose();

            _cookies = new CookieContainer();
            _handler = new HttpClientHandler
            {
                CookieContainer = _cookies,
                UseCookies = true,
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 15,
                AutomaticDecompression = DecompressionMethods.All
            };

            _client = new HttpClient(_handler)
            {
                Timeout = TimeSpan.FromSeconds(30)
            };
            _client.DefaultRequestHeaders.UserAgent.ParseAdd(BrowserUserAgent);
            _client.DefaultRequestHeaders.Accept.ParseAdd(
                "text/html,application/xhtml+xml,application/xml;q=0.9,image/webp,*/*;q=0.8");
            _client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("de-DE,de;q=0.9,en;q=0.8");
        }

        public async Task<ShibbolethAuthResult> AuthenticateServiceAsync(
            string spEntryUrl,
            string expectedHost,
            string username,
            string password,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
            {
                return new ShibbolethAuthResult
                {
                    Success = false,
                    InvalidCredentials = true,
                    Message = "Bitte TU-Benutzername und Passwort eingeben."
                };
            }

            string normalizedUser = NormalizeUsername(username);
            bool credentialsSubmitted = false;
            bool followedMosesLoginLink = false;
            Uri currentUri = new(spEntryUrl);

            try
            {
                using HttpResponseMessage initialResponse = await _client.GetAsync(currentUri, ct).ConfigureAwait(false);
                currentUri = initialResponse.RequestMessage?.RequestUri ?? currentUri;
                string html = await initialResponse.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

                for (int step = 0; step < 14; step++)
                {
                    ct.ThrowIfCancellationRequested();

                    // 1. Check if authenticated at target SP
                    if (IsAuthenticatedAtTarget(currentUri, expectedHost, html))
                    {
                        return new ShibbolethAuthResult
                        {
                            Success = true,
                            FinalUri = currentUri,
                            Message = $"Erfolgreich bei {expectedHost} angemeldet."
                        };
                    }

                    // 2. Check for Entra ID / 2FA / MFA / WebAuthn
                    if (RequiresInteractiveMfa(currentUri, html))
                    {
                        return new ShibbolethAuthResult
                        {
                            Success = false,
                            RequiresInteractiveLogin = true,
                            FinalUri = currentUri,
                            Message = "2FA / interaktive TU-Anmeldung erforderlich. Bitte im Shibboleth-Browser anmelden."
                        };
                    }

                    // 3. Check for Shibboleth attribute release consent page
                    if (html.Contains("_shib_idp_consentIds", StringComparison.OrdinalIgnoreCase) &&
                        !HasCredentialFields(html))
                    {
                        return new ShibbolethAuthResult
                        {
                            Success = false,
                            RequiresInteractiveLogin = true,
                            FinalUri = currentUri,
                            Message = "Bitte die Datenfreigabe (Shibboleth-Consent) einmalig im Browser bestätigen."
                        };
                    }

                    // 4. Shibboleth LocalStorage interstitial
                    if (html.Contains("shib_idp_ls_supported", StringComparison.OrdinalIgnoreCase))
                    {
                        ParsedForm? lsForm = ParseForm(html, currentUri, "shib_idp_ls_supported");
                        if (lsForm is null)
                        {
                            return new ShibbolethAuthResult
                            {
                                Success = false,
                                RequiresInteractiveLogin = true,
                                FinalUri = currentUri,
                                Message = "Shibboleth-Zwischenseite konnte nicht verarbeitet werden."
                            };
                        }

                        lsForm.Fields["shib_idp_ls_supported"] = "false";
                        foreach (string key in lsForm.Fields.Keys
                            .Where(k => k.StartsWith("shib_idp_ls_success", StringComparison.OrdinalIgnoreCase))
                            .ToList())
                        {
                            lsForm.Fields[key] = "false";
                        }

                        (currentUri, html) = await SubmitFormAsync(lsForm, ct).ConfigureAwait(false);
                        continue;
                    }

                    // 5. SAML 2.0 auto-POST form (SAMLResponse / SAMLRequest)
                    if (Regex.IsMatch(html, @"name\s*=\s*[""']SAML(Response|Request)[""']", RegexOptions.IgnoreCase))
                    {
                        ParsedForm? samlForm = ParseForm(html, currentUri, "SAMLResponse")
                                               ?? ParseForm(html, currentUri, "SAMLRequest");
                        if (samlForm is null)
                        {
                            return new ShibbolethAuthResult
                            {
                                Success = false,
                                RequiresInteractiveLogin = true,
                                FinalUri = currentUri,
                                Message = "SAML-Weiterleitungsformular konnte nicht gelesen werden."
                            };
                        }

                        (currentUri, html) = await SubmitFormAsync(samlForm, ct).ConfigureAwait(false);
                        continue;
                    }

                    // 6. Shibboleth / ADFS login form
                    if (HasCredentialFields(html))
                    {
                        if (credentialsSubmitted)
                        {
                            string extractedError = ExtractLoginError(html);
                            return new ShibbolethAuthResult
                            {
                                Success = false,
                                InvalidCredentials = true,
                                FinalUri = currentUri,
                                Message = string.IsNullOrWhiteSpace(extractedError)
                                    ? "TU-Anmeldung fehlgeschlagen. Bitte Benutzername und Passwort prüfen."
                                    : extractedError
                            };
                        }

                        bool isAdfs = Regex.IsMatch(html, @"name\s*=\s*[""']UserName[""']", RegexOptions.IgnoreCase) &&
                                      !Regex.IsMatch(html, @"name\s*=\s*[""']j_username[""']", RegexOptions.IgnoreCase);

                        ParsedForm? loginForm = isAdfs
                            ? ParseForm(html, currentUri, "UserName")
                            : ParseForm(html, currentUri, "j_username");

                        if (loginForm is null)
                        {
                            return new ShibbolethAuthResult
                            {
                                Success = false,
                                RequiresInteractiveLogin = true,
                                FinalUri = currentUri,
                                Message = "TU-Login-Formular wurde nicht erkannt. Bitte im Shibboleth-Browser anmelden."
                            };
                        }

                        if (isAdfs)
                        {
                            loginForm.Fields["UserName"] = normalizedUser.Contains('@')
                                ? normalizedUser
                                : $"{normalizedUser}@tu-berlin.de";
                            loginForm.Fields["Password"] = password;
                        }
                        else
                        {
                            loginForm.Fields["j_username"] = normalizedUser;
                            loginForm.Fields["j_password"] = password;
                            loginForm.Fields["_eventId_proceed"] = "";
                        }

                        credentialsSubmitted = true;
                        (currentUri, html) = await SubmitFormAsync(loginForm, ct).ConfigureAwait(false);
                        continue;
                    }

                    // 7. MOSES public landing page -> follow login link once
                    if (expectedHost.Equals(MosesExpectedHost, StringComparison.OrdinalIgnoreCase) &&
                        currentUri.Host.Equals(MosesExpectedHost, StringComparison.OrdinalIgnoreCase) &&
                        !followedMosesLoginLink)
                    {
                        Uri? loginLink = FindShibbolethLoginLink(html, currentUri);
                        if (loginLink is not null)
                        {
                            followedMosesLoginLink = true;
                            using HttpResponseMessage nextResp = await _client.GetAsync(loginLink, ct).ConfigureAwait(false);
                            currentUri = nextResp.RequestMessage?.RequestUri ?? loginLink;
                            html = await nextResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                            continue;
                        }
                    }

                    // Unknown intermediate page
                    break;
                }

                if (IsAuthenticatedAtTarget(currentUri, expectedHost, html))
                {
                    return new ShibbolethAuthResult
                    {
                        Success = true,
                        FinalUri = currentUri,
                        Message = $"Erfolgreich bei {expectedHost} angemeldet."
                    };
                }

                return new ShibbolethAuthResult
                {
                    Success = false,
                    RequiresInteractiveLogin = true,
                    FinalUri = currentUri,
                    Message = $"Anmeldung bei {expectedHost} nicht abgeschlossen. Bitte im Shibboleth-Browser anmelden."
                };
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                return new ShibbolethAuthResult
                {
                    Success = false,
                    Message = "Zeitüberschreitung bei der Verbindung zu TU Berlin (Shibboleth)."
                };
            }
            catch (HttpRequestException ex)
            {
                return new ShibbolethAuthResult
                {
                    Success = false,
                    Message = $"Netzwerkfehler bei der TU-Anmeldung: {ex.Message}"
                };
            }
        }

        public void ImportCookies(IEnumerable<StoredCookie> cookies)
        {
            ArgumentNullException.ThrowIfNull(cookies);

            foreach (StoredCookie sc in cookies)
            {
                if (string.IsNullOrWhiteSpace(sc.Name) || string.IsNullOrWhiteSpace(sc.Domain))
                {
                    continue;
                }

                if (sc.ExpiresUtc.HasValue && sc.ExpiresUtc.Value <= DateTimeOffset.UtcNow)
                {
                    continue;
                }

                try
                {
                    string domain = sc.Domain.Trim();
                    string host = domain.TrimStart('.');
                    string path = string.IsNullOrWhiteSpace(sc.Path) ? "/" : sc.Path;
                    Cookie cookie = new(sc.Name, sc.Value ?? string.Empty, path, domain)
                    {
                        Secure = sc.Secure,
                        HttpOnly = sc.HttpOnly
                    };

                    if (sc.ExpiresUtc.HasValue)
                    {
                        cookie.Expires = sc.ExpiresUtc.Value.UtcDateTime;
                    }

                    Uri target = new($"https://{host}/");
                    _cookies.Add(target, cookie);
                }
                catch
                {
                    // Skip malformed cookies
                }
            }
        }

        public List<StoredCookie> ExportCookies()
        {
            List<StoredCookie> result = new();
            HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

            foreach (string domainUrl in CookieDomains)
            {
                try
                {
                    CookieCollection collection = _cookies.GetCookies(new Uri(domainUrl));
                    foreach (Cookie c in collection)
                    {
                        if (string.IsNullOrWhiteSpace(c.Name) || c.Expired)
                        {
                            continue;
                        }

                        string key = $"{c.Domain}|{c.Path}|{c.Name}";
                        if (!seen.Add(key))
                        {
                            continue;
                        }

                        result.Add(new StoredCookie
                        {
                            Name = c.Name,
                            Value = c.Value,
                            Domain = c.Domain,
                            Path = string.IsNullOrWhiteSpace(c.Path) ? "/" : c.Path,
                            Secure = c.Secure,
                            HttpOnly = c.HttpOnly,
                            ExpiresUtc = c.Expires == DateTime.MinValue
                                ? null
                                : new DateTimeOffset(DateTime.SpecifyKind(c.Expires, DateTimeKind.Utc))
                        });
                    }
                }
                catch
                {
                    // Ignore invalid cookie lookups
                }
            }

            return result;
        }

        public async Task SignOutAsync(string? isisSessKey = null)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(isisSessKey))
                {
                    string isisLogout =
                        $"https://isis.tu-berlin.de/login/logout.php?sesskey={Uri.EscapeDataString(isisSessKey)}";
                    using HttpResponseMessage _ = await _client.GetAsync(isisLogout).ConfigureAwait(false);
                }
            }
            catch
            {
                // Best effort logout
            }

            try
            {
                using HttpResponseMessage _ = await _client.GetAsync(ShibbolethLogoutUrl).ConfigureAwait(false);
            }
            catch
            {
                // Best effort logout
            }

            RecreateHttpClient();
        }

        public static bool IsAuthenticatedAtTarget(Uri currentUri, string expectedHost, string html)
        {
            if (!currentUri.Host.Equals(expectedHost, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (expectedHost.Equals(IsisExpectedHost, StringComparison.OrdinalIgnoreCase))
            {
                string path = currentUri.AbsolutePath;
                if (path.StartsWith("/login/", StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith("/auth/shibboleth", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                return html.Contains("\"sesskey\"", StringComparison.OrdinalIgnoreCase) ||
                       html.Contains("logout.php", StringComparison.OrdinalIgnoreCase);
            }

            if (expectedHost.Equals(MosesExpectedHost, StringComparison.OrdinalIgnoreCase))
            {
                if (currentUri.AbsolutePath.Contains("Shibboleth.sso", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                bool hasLogout = html.Contains("abmelden", StringComparison.OrdinalIgnoreCase) ||
                                 html.Contains("logout", StringComparison.OrdinalIgnoreCase);
                bool hasAccountArea = html.Contains("stundenplan", StringComparison.OrdinalIgnoreCase) ||
                                      html.Contains("moses/konto", StringComparison.OrdinalIgnoreCase);
                bool hasOnlyLoginPrompt = html.Contains("Shibboleth.sso/Login", StringComparison.OrdinalIgnoreCase) && !hasLogout;

                return (hasLogout || hasAccountArea) && !hasOnlyLoginPrompt;
            }

            return true;
        }

        private static bool RequiresInteractiveMfa(Uri currentUri, string html)
        {
            if (currentUri.Host.Contains("login.microsoftonline.com", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (HasCredentialFields(html))
            {
                return false;
            }

            string[] mfaMarkers =
            {
                "tokencode",
                "totp",
                "webauthn",
                "fido2",
                "authenticator",
                "zweiter faktor",
                "multi-faktor",
                "einmalpasswort",
                "name=\"otp\"",
                "name='otp'",
                "name=\"mfa\"",
                "name='mfa'"
            };

            return mfaMarkers.Any(m => html.Contains(m, StringComparison.OrdinalIgnoreCase));
        }

        private static bool HasCredentialFields(string html)
        {
            bool shib = Regex.IsMatch(html, @"name\s*=\s*[""']j_username[""']", RegexOptions.IgnoreCase) &&
                        Regex.IsMatch(html, @"name\s*=\s*[""']j_password[""']", RegexOptions.IgnoreCase);
            bool adfs = Regex.IsMatch(html, @"name\s*=\s*[""']UserName[""']", RegexOptions.IgnoreCase) &&
                        Regex.IsMatch(html, @"name\s*=\s*[""']Password[""']", RegexOptions.IgnoreCase);
            return shib || adfs;
        }

        private async Task<(Uri FinalUri, string Html)> SubmitFormAsync(ParsedForm form, CancellationToken ct)
        {
            using FormUrlEncodedContent content = new(form.Fields);
            using HttpResponseMessage response = await _client.PostAsync(form.ActionUri, content, ct).ConfigureAwait(false);
            Uri finalUri = response.RequestMessage?.RequestUri ?? form.ActionUri;
            string html = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return (finalUri, html);
        }

        private static ParsedForm? ParseForm(string html, Uri baseUri, string requiredFieldName)
        {
            MatchCollection forms = Regex.Matches(
                html,
                @"<form\b([^>]*)>(.*?)</form>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);

            foreach (Match formMatch in forms)
            {
                string formAttrs = formMatch.Groups[1].Value;
                string formBody = formMatch.Groups[2].Value;

                if (!Regex.IsMatch(
                        formBody,
                        $@"name\s*=\s*[""']{Regex.Escape(requiredFieldName)}[""']",
                        RegexOptions.IgnoreCase))
                {
                    continue;
                }

                string actionRaw = GetAttributeValue(formAttrs, "action") ?? string.Empty;
                actionRaw = WebUtility.HtmlDecode(actionRaw);
                Uri actionUri = string.IsNullOrWhiteSpace(actionRaw) ? baseUri : new Uri(baseUri, actionRaw);

                Dictionary<string, string> fields = new(StringComparer.Ordinal);
                MatchCollection inputs = Regex.Matches(formBody, @"<input\b([^>]*)/?>", RegexOptions.IgnoreCase);
                foreach (Match input in inputs)
                {
                    string attrs = input.Groups[1].Value;
                    string? name = GetAttributeValue(attrs, "name");
                    if (string.IsNullOrEmpty(name))
                    {
                        continue;
                    }

                    string decodedName = WebUtility.HtmlDecode(name);
                    string type = (GetAttributeValue(attrs, "type") ?? "text").ToLowerInvariant();
                    if (type is "checkbox" or "radio")
                    {
                        bool isChecked = Regex.IsMatch(attrs, @"\bchecked\b", RegexOptions.IgnoreCase);
                        if (!isChecked)
                        {
                            continue;
                        }
                    }

                    string value = WebUtility.HtmlDecode(GetAttributeValue(attrs, "value") ?? string.Empty);
                    fields[decodedName] = value;
                }

                return new ParsedForm(actionUri, fields);
            }

            return null;
        }

        private static Uri? FindShibbolethLoginLink(string html, Uri baseUri)
        {
            MatchCollection anchors = Regex.Matches(
                html,
                @"<a\b[^>]*href\s*=\s*[""']([^""']+)[""'][^>]*>(.*?)</a>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);

            foreach (Match anchor in anchors)
            {
                string href = WebUtility.HtmlDecode(anchor.Groups[1].Value);
                string text = StripHtml(anchor.Groups[2].Value);

                if (href.Contains("Shibboleth.sso", StringComparison.OrdinalIgnoreCase) ||
                    href.Contains("shibboleth", StringComparison.OrdinalIgnoreCase) ||
                    text.Contains("anmelden", StringComparison.OrdinalIgnoreCase) ||
                    text.Contains("login", StringComparison.OrdinalIgnoreCase))
                {
                    if (Uri.TryCreate(baseUri, href, out Uri? resolved) &&
                        !resolved.Scheme.Equals("javascript", StringComparison.OrdinalIgnoreCase))
                    {
                        return resolved;
                    }
                }
            }

            return null;
        }

        private static string ExtractLoginError(string html)
        {
            string[] patterns =
            {
                @"<[^>]*class\s*=\s*[""'][^""']*(?:form-error|output--error|alert-danger|error-message)[^""']*[""'][^>]*>(.*?)</[^>]+>",
                @"<[^>]*id\s*=\s*[""']errorText[""'][^>]*>(.*?)</[^>]+>"
            };

            foreach (string pattern in patterns)
            {
                Match m = Regex.Match(html, pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline);
                if (m.Success)
                {
                    string cleaned = StripHtml(m.Groups[1].Value).Trim();
                    if (!string.IsNullOrWhiteSpace(cleaned))
                    {
                        return cleaned;
                    }
                }
            }

            return string.Empty;
        }

        private static string? GetAttributeValue(string attrs, string attributeName)
        {
            Match m = Regex.Match(
                attrs,
                $@"\b{Regex.Escape(attributeName)}\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s""'=<>`]+))",
                RegexOptions.IgnoreCase);
            if (!m.Success)
            {
                return null;
            }

            if (m.Groups[1].Success)
            {
                return m.Groups[1].Value;
            }

            if (m.Groups[2].Success)
            {
                return m.Groups[2].Value;
            }

            return m.Groups[3].Value;
        }

        private static string StripHtml(string input)
        {
            string noTags = Regex.Replace(input, @"<[^>]+>", " ");
            string decoded = WebUtility.HtmlDecode(noTags);
            return Regex.Replace(decoded, @"\s+", " ").Trim();
        }

        private static string NormalizeUsername(string username)
        {
            string trimmed = username.Trim();
            if (trimmed.EndsWith("@tu-berlin.de", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed[..trimmed.IndexOf('@')];
            }

            return trimmed;
        }

        public void Dispose()
        {
            _client.Dispose();
            _handler.Dispose();
        }

        private sealed record ParsedForm(Uri ActionUri, Dictionary<string, string> Fields);
    }
}

