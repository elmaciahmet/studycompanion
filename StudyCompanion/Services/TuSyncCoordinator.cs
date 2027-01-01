using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StudyCompanion.Helpers;
using StudyCompanion.Models;

namespace StudyCompanion.Services
{
    public sealed class TuSyncCoordinator : IDisposable
    {
        private readonly CredentialStore _store = new();
        private readonly ShibbolethAuthService _auth = new();
        private readonly IsisService _isis;
        private readonly MosesService _moses;
        private readonly WebmailService _webmail = new();
        private readonly EctsService _ects;

        private string? _lastIsisSessKey;
        private UserCredentials? _currentCredentials;
        private TuDashboardData _currentData = new();

        public UserCredentials? CurrentCredentials => _currentCredentials;
        public TuDashboardData CurrentData => _currentData;
        public EctsService Ects => _ects;
        public string AppDataDirectory => _store.AppDataDirectory;
        public string DownloadsDirectory => _store.DownloadsDirectory;
        public string WebViewDataDirectory => _store.WebViewDataDirectory;

        public sealed record LoginResult(
            bool Success,
            bool RequiresInteractiveLogin,
            string Message,
            TuDashboardData? Data);

        public TuSyncCoordinator()
        {
            _isis = new IsisService(_auth);
            _moses = new MosesService(_auth);
            _ects = new EctsService(_store);
        }

        public async Task<LoginResult> LoginDirectAsync(UserCredentials credentials, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(credentials);
            _currentCredentials = credentials;
            _currentCredentials.PreferredAuthMode = AuthMode.DirectShibboleth;

            ShibbolethAuthResult isisAuth = await _auth.AuthenticateServiceAsync(
                ShibbolethAuthService.IsisShibbolethEntryUrl,
                ShibbolethAuthService.IsisExpectedHost,
                credentials.Username,
                credentials.Password,
                ct).ConfigureAwait(false);

            if (!isisAuth.Success)
            {
                return new LoginResult(false, isisAuth.RequiresInteractiveLogin, isisAuth.Message, null);
            }

            ShibbolethAuthResult mosesAuth = await _auth.AuthenticateServiceAsync(
                ShibbolethAuthService.MosesEntryUrl,
                ShibbolethAuthService.MosesExpectedHost,
                credentials.Username,
                credentials.Password,
                ct).ConfigureAwait(false);

            if (credentials.RememberCredentials)
            {
                await _store.SaveCredentialsAsync(_currentCredentials).ConfigureAwait(false);
                await _store.SaveCookiesAsync(_auth.ExportCookies()).ConfigureAwait(false);
            }

            TuDashboardData data = await SyncAllAsync(ct).ConfigureAwait(false);
            if (!mosesAuth.Success && !data.MosesConnected)
            {
                data.SyncWarnings.Add(mosesAuth.Message);
            }

            return new LoginResult(true, false, "Anmeldung erfolgreich.", data);
        }

        public async Task<LoginResult> CompleteWebViewLoginAsync(
            UserCredentials profileDraft,
            IEnumerable<StoredCookie> webViewCookies,
            CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(profileDraft);
            _currentCredentials = profileDraft;
            _currentCredentials.PreferredAuthMode = AuthMode.WebViewShibboleth;

            List<StoredCookie> cookieList = webViewCookies.ToList();
            _auth.ImportCookies(cookieList);

            if (_currentCredentials.RememberCredentials)
            {
                await _store.SaveCredentialsAsync(_currentCredentials).ConfigureAwait(false);
                await _store.SaveCookiesAsync(cookieList).ConfigureAwait(false);
            }

            TuDashboardData data = await SyncAllAsync(ct).ConfigureAwait(false);
            if (!data.IsisConnected && !data.MosesConnected)
            {
                return new LoginResult(
                    false,
                    true,
                    "Keine aktive ISIS- oder MOSES-Sitzung erkannt. Bitte vollständig anmelden.",
                    data);
            }

            return new LoginResult(true, false, "Browser-Sitzung erfolgreich übernommen.", data);
        }

        public async Task<LoginResult> TryRestoreSessionAsync(CancellationToken ct = default)
        {
            UserCredentials? saved = await _store.LoadCredentialsAsync().ConfigureAwait(false);
            if (saved is null)
            {
                return new LoginResult(false, false, "Keine gespeicherten Anmeldedaten.", null);
            }

            _currentCredentials = saved;
            List<StoredCookie> cookies = await _store.LoadCookiesAsync().ConfigureAwait(false);
            if (cookies.Count > 0)
            {
                _auth.ImportCookies(cookies);
            }

            TuDashboardData data = await SyncAllAsync(ct).ConfigureAwait(false);
            if (data.IsisConnected || data.MosesConnected)
            {
                return new LoginResult(true, false, "Sitzung wiederhergestellt.", data);
            }

            if (!string.IsNullOrWhiteSpace(saved.Username) && !string.IsNullOrWhiteSpace(saved.Password))
            {
                return await LoginDirectAsync(saved, ct).ConfigureAwait(false);
            }

            return new LoginResult(
                false,
                saved.PreferredAuthMode == AuthMode.WebViewShibboleth,
                "Gespeicherte TU-Sitzung ist abgelaufen. Bitte erneut anmelden.",
                null);
        }

        public async Task<TuDashboardData> SyncAllAsync(CancellationToken ct = default)
        {
            UserCredentials creds = _currentCredentials ?? new UserCredentials();
            SemesterInfo currentSemester = SemesterHelper.GetCurrentSemester();
            Dictionary<string, int> progressMap = await _store.LoadAssignmentProgressAsync().ConfigureAwait(false);

            Task<IsisService.IsisFetchResult> isisTask = _isis.FetchIsisDataAsync(currentSemester, _store.DownloadsDirectory, ct);
            Task<MosesService.MosesFetchResult> mosesTask = _moses.FetchMosesDataAsync(currentSemester, creds.MosesIcsUrl, ct);
            bool canFetchMail = !string.IsNullOrWhiteSpace(creds.Username) && !string.IsNullOrWhiteSpace(creds.Password);
            Task<WebmailService.WebmailFetchResult>? mailTask = canFetchMail
                ? _webmail.FetchInboxSummaryAsync(creds.Username, creds.Password, 20, ct)
                : null;

            await Task.WhenAll(
                mailTask is null ? new Task[] { isisTask, mosesTask } : new Task[] { isisTask, mosesTask, mailTask }
            ).ConfigureAwait(false);

            var isisResult = await isisTask.ConfigureAwait(false);
            var mosesResult = await mosesTask.ConfigureAwait(false);
            var mailResult = mailTask is null ? null : await mailTask.ConfigureAwait(false);

            _lastIsisSessKey = isisResult.SessKey ?? _lastIsisSessKey;

            List<string> warnings = new();
            if (!string.IsNullOrWhiteSpace(isisResult.Warning)) warnings.Add(isisResult.Warning);
            if (!string.IsNullOrWhiteSpace(mosesResult.Warning)) warnings.Add(mosesResult.Warning);
            if (mailResult is not null && !string.IsNullOrWhiteSpace(mailResult.Warning)) warnings.Add(mailResult.Warning);

            // Auto-detect display name & study program
            string displayName = !string.IsNullOrWhiteSpace(creds.DisplayName)
                ? creds.DisplayName.Trim()
                : !string.IsNullOrWhiteSpace(isisResult.DisplayName)
                    ? isisResult.DisplayName.Trim()
                    : !string.IsNullOrWhiteSpace(mosesResult.DisplayName)
                        ? mosesResult.DisplayName.Trim()
                        : creds.GetEffectiveDisplayName();

            string? validatedMosesProgram = StudyProgramDetector.NormalizeAndValidate(mosesResult.StudyProgram);
            string? validatedIsisProgram = StudyProgramDetector.NormalizeAndValidate(isisResult.StudyProgramHint);
            string studyProgram = validatedMosesProgram
                                  ?? validatedIsisProgram
                                  ?? string.Empty;

            creds.DisplayName = displayName;
            creds.DetectedStudyProgram = studyProgram;
            if (string.IsNullOrWhiteSpace(creds.MosesIcsUrl) && !string.IsNullOrWhiteSpace(mosesResult.DetectedIcsUrl))
            {
                creds.MosesIcsUrl = mosesResult.DetectedIcsUrl;
            }

            // Merge persisted local completion state without overwriting ISIS IsSubmitted
            foreach (AssignmentItem a in isisResult.Assignments)
            {
                if (progressMap.TryGetValue(a.Id, out int savedPct))
                {
                    a.ProgressPercent = Math.Clamp(savedPct, 0, 100);
                    a.IsCompleted = a.ProgressPercent >= 100;
                    a.StatusText = a.IsSubmitted ? "Abgegeben"
                        : a.IsCompleted ? "Erledigt"
                        : a.ProgressPercent > 0 ? $"In Bearbeitung ({a.ProgressPercent}%)"
                        : "Offen";
                }
            }

            // Compute unregistered exams from current ISIS courses not already in MOSES registered exams
            HashSet<string> registeredKeys = mosesResult.CurrentSemesterRegisteredExams
                .Select(e => HtmlParsingHelper.NormalizeTitleKey(e.Title))
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            List<ExamItem> unregisteredExams = isisResult.CourseExamCandidates
                .Where(c => !IsMatchingAny(c.Title, registeredKeys))
                .OrderBy(c => c.ExamDate ?? DateTimeOffset.MaxValue)
                .ToList();

            // Build ECTS state
            var (ectsPlan, ectsSummary) = await _ects.BuildEctsStateAsync(
                studyProgram,
                currentSemester,
                mosesResult.HistoricalPassedExams,
                mosesResult.CurrentSemesterRegisteredExams,
                isisResult.Courses).ConfigureAwait(false);

            List<TimetableEntry> timetable = mosesResult.Timetable
                .Concat(isisResult.CalendarEvents)
                .OrderBy(t => t.NextStart ?? DateTimeOffset.MaxValue)
                .ToList();

            string email = string.IsNullOrWhiteSpace(creds.Username)
                ? string.Empty
                : creds.Username.Contains('@') ? creds.Username.Trim() : $"{creds.Username.Trim()}@tu-berlin.de";

            _currentData = new TuDashboardData
            {
                DisplayName = displayName,
                Username = creds.Username,
                StudyProgram = studyProgram,
                CurrentSemester = currentSemester,
                Email = email,
                Courses = isisResult.Courses,
                Timetable = timetable,
                Assignments = isisResult.Assignments.OrderBy(a => a.DueDate ?? DateTimeOffset.MaxValue).ToList(),
                RegisteredExams = mosesResult.CurrentSemesterRegisteredExams.OrderBy(e => e.ExamDate ?? DateTimeOffset.MaxValue).ToList(),
                UnregisteredCourseExams = unregisteredExams,
                HistoricalPassedExams = mosesResult.HistoricalPassedExams,
                Documents = isisResult.Documents,
                Mails = mailResult?.Mails ?? new List<MailSummary>(),
                UnreadMailCount = mailResult?.UnreadCount ?? 0,
                EctsPlan = ectsPlan,
                EctsSummary = ectsSummary,
                LastSyncedAt = DateTimeOffset.Now,
                IsisConnected = isisResult.Connected,
                MosesConnected = mosesResult.Connected,
                WebmailConnected = mailResult?.Connected ?? false,
                SyncWarnings = warnings
            };

            if (creds.RememberCredentials)
            {
                await _store.SaveCredentialsAsync(creds).ConfigureAwait(false);
                if (isisResult.Connected || mosesResult.Connected)
                {
                    await _store.SaveCookiesAsync(_auth.ExportCookies()).ConfigureAwait(false);
                }
            }

            return _currentData;
        }

        public async Task SaveAutoSyncAsync(bool enabled)
        {
            if (_currentCredentials is null) return;
            _currentCredentials.AutoSyncEnabled = enabled;
            if (_currentCredentials.RememberCredentials)
            {
                await _store.SaveCredentialsAsync(_currentCredentials).ConfigureAwait(false);
            }
        }

        public UiPreferences LoadUiPreferencesSync() => _store.LoadUiPreferencesSync();

        public async Task SaveUiPreferencesAsync(
            string theme,
            string navigationMode,
            string? linkTarget = null,
            string? pdfViewMode = null)
        {
            string effectiveLinkTarget = string.IsNullOrWhiteSpace(linkTarget)
                ? (_currentCredentials?.PreferredLinkTarget ?? LoadUiPreferencesSync().LinkTarget)
                : linkTarget;
            string effectivePdfViewMode = string.IsNullOrWhiteSpace(pdfViewMode)
                ? (_currentCredentials?.PreferredPdfViewMode ?? LoadUiPreferencesSync().PdfViewMode)
                : pdfViewMode;

            UiPreferences prefs = new()
            {
                Theme = string.IsNullOrWhiteSpace(theme) ? "Default" : theme,
                NavigationMode = string.IsNullOrWhiteSpace(navigationMode) ? "Left" : navigationMode,
                LinkTarget = string.IsNullOrWhiteSpace(effectiveLinkTarget) ? "WebView" : effectiveLinkTarget,
                PdfViewMode = string.IsNullOrWhiteSpace(effectivePdfViewMode) ? "Continuous" : effectivePdfViewMode
            };
            await _store.SaveUiPreferencesAsync(prefs).ConfigureAwait(false);

            if (_currentCredentials is null) return;
            _currentCredentials.PreferredTheme = prefs.Theme;
            _currentCredentials.PreferredNavigationMode = prefs.NavigationMode;
            _currentCredentials.PreferredLinkTarget = prefs.LinkTarget;
            _currentCredentials.PreferredPdfViewMode = prefs.PdfViewMode;
            if (_currentCredentials.RememberCredentials)
            {
                await _store.SaveCredentialsAsync(_currentCredentials).ConfigureAwait(false);
            }
        }

        public Task SetAssignmentCompletedAsync(string assignmentId, bool completed)
        {
            return SaveAssignmentProgressAsync(assignmentId, completed ? 100 : 0);
        }

        public string GetMosesIcsUrl() => _currentCredentials?.MosesIcsUrl ?? string.Empty;

        public async Task<(bool Success, string Message)> SaveAndLoadMosesIcsUrlAsync(string? rawUrl, CancellationToken ct = default)
        {
            if (_currentCredentials is null)
            {
                return (false, "Bitte zuerst anmelden.");
            }

            if (string.IsNullOrWhiteSpace(rawUrl))
            {
                _currentCredentials.MosesIcsUrl = string.Empty;
                if (_currentCredentials.RememberCredentials)
                {
                    await _store.SaveCredentialsAsync(_currentCredentials).ConfigureAwait(false);
                }

                await SyncAllAsync(ct).ConfigureAwait(false);
                return (true, "ICS-Link entfernt.");
            }

            string normalized = MosesService.NormalizeIcsUrl(rawUrl);
            if (string.IsNullOrWhiteSpace(normalized))
            {
                return (false, "Bitte eine gültige http(s):// oder webcal:// Adresse eingeben.");
            }

            _currentCredentials.MosesIcsUrl = normalized;
            if (_currentCredentials.RememberCredentials)
            {
                await _store.SaveCredentialsAsync(_currentCredentials).ConfigureAwait(false);
            }

            TuDashboardData data = await SyncAllAsync(ct).ConfigureAwait(false);
            return (true, data.Timetable.Count > 0
                ? $"{data.Timetable.Count} Termine geladen."
                : "Link gespeichert, aber es wurden keine Termine gefunden.");
        }

        public async Task<List<StoredCookie>> GetActiveCookiesForWebViewAsync()
        {
            List<StoredCookie> live = _auth.ExportCookies();
            List<StoredCookie> persisted = await _store.LoadCookiesAsync().ConfigureAwait(false);

            List<StoredCookie> merged = new();
            HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

            foreach (StoredCookie c in live.Concat(persisted))
            {
                string key = $"{c.Domain}|{c.Path}|{c.Name}";
                if (seen.Add(key))
                {
                    merged.Add(c);
                }
            }

            return merged;
        }

        public async Task SyncCookiesFromWebViewAsync(IReadOnlyCollection<StoredCookie> webViewCookies)
        {
            if (webViewCookies is null || webViewCookies.Count == 0)
            {
                return;
            }

            _auth.ImportCookies(webViewCookies);
            if (_currentCredentials?.RememberCredentials == true)
            {
                await _store.SaveCookiesAsync(_auth.ExportCookies()).ConfigureAwait(false);
            }
        }

        public Task SaveAssignmentProgressAsync(string assignmentId, int percent)
        {
            AssignmentItem? item = _currentData.Assignments.FirstOrDefault(a => a.Id == assignmentId);
            if (item is not null)
            {
                item.ProgressPercent = Math.Clamp(percent, 0, 100);
                item.IsCompleted = item.ProgressPercent >= 100;
                item.StatusText = item.IsSubmitted ? "Abgegeben"
                    : item.IsCompleted ? "Erledigt"
                    : item.ProgressPercent > 0 ? $"In Bearbeitung ({item.ProgressPercent}%)"
                    : "Offen";
            }

            return _store.SaveAssignmentProgressAsync(assignmentId, percent);
        }

        public Task<string> FetchMailBodyAsync(uint uid, CancellationToken ct = default)
        {
            if (_currentCredentials is null ||
                string.IsNullOrWhiteSpace(_currentCredentials.Username) ||
                string.IsNullOrWhiteSpace(_currentCredentials.Password))
            {
                return Task.FromResult("Für das Lesen von E-Mails per IMAP wird das gespeicherte TU-Passwort benötigt.");
            }

            return _webmail.FetchMessageBodyAsync(_currentCredentials.Username, _currentCredentials.Password, uid, ct);
        }

        public Task<string> DownloadDocumentAsync(DocumentItem doc, CancellationToken ct = default)
        {
            return _isis.DownloadDocumentAsync(doc, _store.DownloadsDirectory, ct);
        }

        public async Task LogoutAsync()
        {
            await _auth.SignOutAsync(_lastIsisSessKey).ConfigureAwait(false);
            await _store.ClearAllAsync().ConfigureAwait(false);
            _lastIsisSessKey = null;
            _currentCredentials = null;
            _currentData = new TuDashboardData();
        }

        private static bool IsMatchingAny(string candidateTitle, HashSet<string> registeredKeys)
        {
            string key = HtmlParsingHelper.NormalizeTitleKey(candidateTitle);
            if (string.IsNullOrWhiteSpace(key)) return false;
            return registeredKeys.Any(rk => rk == key || rk.Contains(key) || key.Contains(rk));
        }

        public void Dispose() => _auth.Dispose();
    }
}
