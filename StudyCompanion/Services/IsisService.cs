using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using StudyCompanion.Helpers;
using StudyCompanion.Models;

namespace StudyCompanion.Services
{
    public sealed class IsisService
    {
        private const string IsisBaseUrl = "https://isis.tu-berlin.de";
        private const string IsisDashboardUrl = "https://isis.tu-berlin.de/my/";
        private const string IsisMyCoursesUrl = "https://isis.tu-berlin.de/my/courses.php";
        private readonly ShibbolethAuthService _auth;

        public IsisService(ShibbolethAuthService auth)
        {
            _auth = auth ?? throw new ArgumentNullException(nameof(auth));
        }

        public sealed record IsisFetchResult(
            bool Connected,
            string? DisplayName,
            string? StudyProgramHint,
            string? SessKey,
            List<CourseItem> Courses,
            List<AssignmentItem> Assignments,
            List<DocumentItem> Documents,
            List<TimetableEntry> CalendarEvents,
            List<ExamItem> CourseExamCandidates,
            string? Warning);

        public async Task<IsisFetchResult> FetchIsisDataAsync(
            SemesterInfo currentSemester,
            string? downloadsDirectory = null,
            CancellationToken ct = default)
        {
            List<CourseItem> courses = new();
            List<AssignmentItem> assignments = new();
            List<DocumentItem> documents = new();
            List<TimetableEntry> calendarEvents = new();
            List<ExamItem> examCandidates = new();
            List<string> warnings = new();

            try
            {
                using HttpResponseMessage dashboardResp = await _auth.Client.GetAsync(IsisDashboardUrl, ct).ConfigureAwait(false);
                Uri finalUri = dashboardResp.RequestMessage?.RequestUri ?? new Uri(IsisDashboardUrl);
                string html = await dashboardResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

                if (!ShibbolethAuthService.IsAuthenticatedAtTarget(finalUri, ShibbolethAuthService.IsisExpectedHost, html))
                {
                    return new IsisFetchResult(false, null, null, null, courses, assignments, documents,
                        calendarEvents, examCandidates, "ISIS-Sitzung nicht aktiv oder abgelaufen.");
                }

                string? sessKey = ExtractSessKey(html);
                string? displayName = ExtractDisplayName(html);
                string? studyProgramHint = await TryFetchStudyProgramFromProfileAsync(ct).ConfigureAwait(false);

                if (string.IsNullOrWhiteSpace(sessKey))
                {
                    warnings.Add("ISIS sesskey nicht gefunden – Kurse/Fristen konnten nicht per AJAX geladen werden.");
                }
                else
                {
                    // Fetch all enrolled courses (paginated) + inprogress IDs for accurate current-semester detection
                    List<CourseItem> inProgress = await FetchAllCoursesByClassificationAsync(sessKey, "inprogress", currentSemester, null, ct).ConfigureAwait(false);
                    HashSet<long> inProgressIds = inProgress.Select(c => c.Id).ToHashSet();

                    courses = await FetchAllCoursesByClassificationAsync(sessKey, "all", currentSemester, inProgressIds, ct).ConfigureAwait(false);
                    if (courses.Count == 0)
                    {
                        courses = inProgress;
                    }

                    assignments = await FetchActionEventsAsync(sessKey, ct).ConfigureAwait(false);
                    calendarEvents = await FetchUpcomingCalendarEventsAsync(sessKey, ct).ConfigureAwait(false);
                }

                // Merge HTML course links from /my/ and /my/courses.php as deterministic fallback
                MergeHtmlCourses(courses, html, currentSemester);
                try
                {
                    string myCoursesHtml = await _auth.Client.GetStringAsync(IsisMyCoursesUrl, ct).ConfigureAwait(false);
                    MergeHtmlCourses(courses, myCoursesHtml, currentSemester);
                }
                catch
                {
                    // Optional page
                }

                // Deterministic course sorting
                courses = courses
                    .OrderByDescending(c => c.IsCurrentSemester)
                    .ThenBy(c => c.FullName, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(c => c.Id)
                    .ToList();

                // Deterministic study program fallback from enrolled courses
                studyProgramHint ??= StudyProgramDetector.DetectFromCourses(courses);

                // Deterministic per-course & folder scanning (all current-semester courses, no racing global cap)
                IsisCourseScanner scanner = new(_auth.Client);
                (documents, examCandidates) = await scanner
                    .ScanCoursesAsync(courses, currentSemester, downloadsDirectory, ct)
                    .ConfigureAwait(false);

                return new IsisFetchResult(
                    true,
                    displayName,
                    studyProgramHint,
                    sessKey,
                    courses,
                    assignments,
                    documents,
                    calendarEvents,
                    examCandidates,
                    warnings.Count > 0 ? string.Join(" ", warnings) : null);
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                return new IsisFetchResult(false, null, null, null, courses, assignments, documents,
                    calendarEvents, examCandidates, "ISIS-Abruf: Zeitüberschreitung.");
            }
            catch (Exception ex)
            {
                return new IsisFetchResult(false, null, null, null, courses, assignments, documents,
                    calendarEvents, examCandidates, $"ISIS-Fehler: {ex.Message}");
            }
        }

        public async Task<string> DownloadDocumentAsync(
            DocumentItem document,
            string downloadsDirectory,
            CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(document);
            if (string.IsNullOrWhiteSpace(document.DownloadUrl))
            {
                throw new InvalidOperationException("Dokument hat keine Download-URL.");
            }

            Directory.CreateDirectory(downloadsDirectory);

            string targetUrl = document.DownloadUrl;
            if (targetUrl.Contains("/mod/resource/view.php", StringComparison.OrdinalIgnoreCase) &&
                !targetUrl.Contains("redirect=", StringComparison.OrdinalIgnoreCase))
            {
                targetUrl += targetUrl.Contains('?') ? "&redirect=1" : "?redirect=1";
            }

            using HttpResponseMessage firstResp = await _auth.Client
                .GetAsync(targetUrl, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            firstResp.EnsureSuccessStatusCode();

            Uri finalUri = firstResp.RequestMessage?.RequestUri ?? new Uri(targetUrl);
            string mediaType = firstResp.Content.Headers.ContentType?.MediaType ?? string.Empty;

            if (mediaType.Contains("text/html", StringComparison.OrdinalIgnoreCase))
            {
                string html = await firstResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (finalUri.Host.Contains("shibboleth", StringComparison.OrdinalIgnoreCase) ||
                    finalUri.AbsolutePath.Contains("/login/", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("ISIS-Sitzung abgelaufen. Bitte erneut anmelden.");
                }

                string? embeddedFileUrl = ExtractEmbeddedPluginFileUrl(html, finalUri);
                if (string.IsNullOrWhiteSpace(embeddedFileUrl))
                {
                    throw new InvalidOperationException("ISIS hat eine HTML-Seite statt der Datei geliefert.");
                }

                using HttpResponseMessage fileResp = await _auth.Client
                    .GetAsync(embeddedFileUrl, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(false);
                fileResp.EnsureSuccessStatusCode();

                string fileMedia = fileResp.Content.Headers.ContentType?.MediaType ?? string.Empty;
                if (fileMedia.Contains("text/html", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("Datei konnte nicht direkt heruntergeladen werden (HTML-Antwort).");
                }

                Uri fileFinalUri = fileResp.RequestMessage?.RequestUri ?? new Uri(embeddedFileUrl);
                return await SaveResponseToFileAsync(fileResp, fileFinalUri, document, downloadsDirectory, ct).ConfigureAwait(false);
            }

            return await SaveResponseToFileAsync(firstResp, finalUri, document, downloadsDirectory, ct).ConfigureAwait(false);
        }

        private async Task<List<CourseItem>> FetchAllCoursesByClassificationAsync(
            string sessKey,
            string classification,
            SemesterInfo currentSemester,
            HashSet<long>? inProgressIds,
            CancellationToken ct)
        {
            List<CourseItem> all = new();
            HashSet<long> seenIds = new();
            const int pageSize = 100;

            for (int page = 0; page < 5; page++)
            {
                int offset = page * pageSize;
                MoodleAjaxRequest<EnrolledCoursesArgs>[] payload =
                {
                    new()
                    {
                        Index = 0,
                        MethodName = "core_course_get_enrolled_courses_by_timeline_classification",
                        Args = new EnrolledCoursesArgs
                        {
                            Offset = offset,
                            Limit = pageSize,
                            Classification = classification,
                            Sort = "fullname",
                            CustomFieldName = string.Empty,
                            CustomFieldValue = string.Empty
                        }
                    }
                };

                JsonDocument? doc = await PostAjaxAsync(
                    sessKey,
                    "core_course_get_enrolled_courses_by_timeline_classification",
                    payload,
                    AppJsonContext.Default.MoodleAjaxRequestEnrolledCoursesArgsArray,
                    ct).ConfigureAwait(false);
                if (doc is null)
                {
                    break;
                }

                int received = 0;
                using (doc)
                {
                    if (!TryGetAjaxData(doc.RootElement, out JsonElement data) ||
                        !data.TryGetProperty("courses", out JsonElement coursesElem) ||
                        coursesElem.ValueKind != JsonValueKind.Array)
                    {
                        break;
                    }

                    foreach (JsonElement item in coursesElem.EnumerateArray())
                    {
                        received++;
                        long id = item.TryGetProperty("id", out JsonElement idElem) ? idElem.GetInt64() : 0;
                        if (id <= 0 || !seenIds.Add(id))
                        {
                            continue;
                        }

                        string shortName = GetString(item, "shortname");
                        string fullName = WebUtility.HtmlDecode(GetString(item, "fullname"));
                        string category = WebUtility.HtmlDecode(GetString(item, "coursecategory"));
                        string viewUrl = GetString(item, "viewurl");
                        if (string.IsNullOrWhiteSpace(viewUrl))
                        {
                            viewUrl = $"{IsisBaseUrl}/course/view.php?id={id}";
                        }

                        bool hasProgress = item.TryGetProperty("hasprogress", out JsonElement hp) && hp.ValueKind == JsonValueKind.True;
                        int progress = item.TryGetProperty("progress", out JsonElement pElem) && pElem.ValueKind == JsonValueKind.Number
                            ? (int)Math.Round(pElem.GetDouble())
                            : 0;

                        DateTimeOffset? startDate = item.TryGetProperty("startdate", out JsonElement sdElem) &&
                                                    sdElem.ValueKind == JsonValueKind.Number &&
                                                    sdElem.GetInt64() > 0
                            ? DateTimeOffset.FromUnixTimeSeconds(sdElem.GetInt64()).ToLocalTime()
                            : null;

                        string displayTitle = string.IsNullOrWhiteSpace(fullName) ? shortName : fullName;
                        bool defaultCurrent = inProgressIds is not null
                            ? inProgressIds.Contains(id)
                            : classification.Equals("inprogress", StringComparison.OrdinalIgnoreCase);

                        bool isCurrent = SemesterHelper.IsCurrentSemester(
                            $"{displayTitle} {shortName} {category}",
                            startDate,
                            currentSemester,
                            defaultIfUnknown: defaultCurrent);

                        all.Add(new CourseItem
                        {
                            Id = id,
                            ShortName = shortName,
                            FullName = displayTitle,
                            Category = category,
                            CourseUrl = viewUrl,
                            ProgressPercent = Math.Clamp(progress, 0, 100),
                            HasProgress = hasProgress,
                            IsCurrentSemester = isCurrent,
                            DetectedEcts = HtmlParsingHelper.TryExtractEcts($"{displayTitle} {category}"),
                            Source = "ISIS"
                        });
                    }
                }

                if (received < pageSize)
                {
                    break;
                }
            }

            return all;
        }

        private static void MergeHtmlCourses(List<CourseItem> courses, string html, SemesterInfo currentSemester)
        {
            if (string.IsNullOrWhiteSpace(html))
            {
                return;
            }

            HashSet<long> existingIds = courses.Select(c => c.Id).ToHashSet();
            MatchCollection matches = Regex.Matches(
                html,
                @"<a\b[^>]*href\s*=\s*[""']([^""']*/course/view\.php\?id=(\d+)[^""']*)[""'][^>]*>(.*?)</a>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);

            foreach (Match m in matches)
            {
                if (!long.TryParse(m.Groups[2].Value, out long id) || id <= 1 || !existingIds.Add(id))
                {
                    continue;
                }

                string title = HtmlParsingHelper.StripHtml(m.Groups[3].Value);
                if (title.Length < 3 || title.Length > 160)
                {
                    continue;
                }

                bool isCurrent = SemesterHelper.IsCurrentSemester(title, null, currentSemester, defaultIfUnknown: false);
                courses.Add(new CourseItem
                {
                    Id = id,
                    ShortName = title.Length > 35 ? title[..35].Trim() + "…" : title,
                    FullName = title,
                    CourseUrl = $"{IsisBaseUrl}/course/view.php?id={id}",
                    IsCurrentSemester = isCurrent,
                    DetectedEcts = HtmlParsingHelper.TryExtractEcts(title),
                    Source = "ISIS"
                });
            }
        }

        private async Task<string?> TryFetchStudyProgramFromProfileAsync(CancellationToken ct)
        {
            try
            {
                string html = await _auth.Client.GetStringAsync($"{IsisBaseUrl}/user/profile.php", ct).ConfigureAwait(false);
                return StudyProgramDetector.ExtractFromHtml(html);
            }
            catch
            {
                return null;
            }
        }

        private async Task<List<AssignmentItem>> FetchActionEventsAsync(string sessKey, CancellationToken ct)
        {
            List<AssignmentItem> result = new();
            MoodleAjaxRequest<ActionEventsArgs>[] payload =
            {
                new()
                {
                    Index = 0,
                    MethodName = "core_calendar_get_action_events_by_timesort",
                    Args = new ActionEventsArgs
                    {
                        LimitNum = 30,
                        TimeSortFrom = DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds(),
                        TimeSortTo = DateTimeOffset.UtcNow.AddDays(90).ToUnixTimeSeconds(),
                        LimitToNonSuspendedEvents = true
                    }
                }
            };

            JsonDocument? doc = await PostAjaxAsync(
                sessKey,
                "core_calendar_get_action_events_by_timesort",
                payload,
                AppJsonContext.Default.MoodleAjaxRequestActionEventsArgsArray,
                ct).ConfigureAwait(false);
            if (doc is null) return result;

            using (doc)
            {
                if (!TryGetAjaxData(doc.RootElement, out JsonElement data) ||
                    !data.TryGetProperty("events", out JsonElement eventsElem) ||
                    eventsElem.ValueKind != JsonValueKind.Array)
                {
                    return result;
                }

                foreach (JsonElement ev in eventsElem.EnumerateArray())
                {
                    string id = ev.TryGetProperty("id", out JsonElement idElem) ? idElem.ToString() : Guid.NewGuid().ToString("N");
                    string name = WebUtility.HtmlDecode(GetString(ev, "name"));
                    string description = HtmlParsingHelper.StripHtml(GetString(ev, "description"));
                    string courseName = string.Empty;
                    if (ev.TryGetProperty("course", out JsonElement courseObj) && courseObj.ValueKind == JsonValueKind.Object)
                    {
                        courseName = WebUtility.HtmlDecode(GetString(courseObj, "fullname"));
                        if (string.IsNullOrWhiteSpace(courseName))
                        {
                            courseName = WebUtility.HtmlDecode(GetString(courseObj, "shortname"));
                        }
                    }

                    DateTimeOffset? dueDate = ev.TryGetProperty("timesort", out JsonElement tsElem) && tsElem.ValueKind == JsonValueKind.Number
                        ? DateTimeOffset.FromUnixTimeSeconds(tsElem.GetInt64()).ToLocalTime()
                        : null;

                    string url = GetString(ev, "url");
                    string actionLabel = "Öffnen";
                    if (ev.TryGetProperty("action", out JsonElement actionObj) && actionObj.ValueKind == JsonValueKind.Object)
                    {
                        string actionUrl = GetString(actionObj, "url");
                        if (!string.IsNullOrWhiteSpace(actionUrl)) url = actionUrl;
                        string actionName = WebUtility.HtmlDecode(GetString(actionObj, "name"));
                        if (!string.IsNullOrWhiteSpace(actionName)) actionLabel = actionName;
                    }

                    result.Add(new AssignmentItem
                    {
                        Id = id,
                        Title = string.IsNullOrWhiteSpace(name) ? "ISIS-Aufgabe" : name,
                        CourseName = courseName,
                        Description = description,
                        DueDate = dueDate,
                        DueText = dueDate.HasValue ? FormatGermanDueDate(dueDate.Value) : "Kein Datum",
                        StatusText = "Offen",
                        Url = url,
                        ActionLabel = actionLabel
                    });
                }
            }

            return result;
        }

        private async Task<List<TimetableEntry>> FetchUpcomingCalendarEventsAsync(string sessKey, CancellationToken ct)
        {
            List<TimetableEntry> result = new();
            MoodleAjaxRequest<UpcomingViewArgs>[] payload =
            {
                new()
                {
                    Index = 0,
                    MethodName = "core_calendar_get_calendar_upcoming_view",
                    Args = new UpcomingViewArgs
                    {
                        CourseId = 1,
                        CategoryId = 0
                    }
                }
            };

            JsonDocument? doc = await PostAjaxAsync(
                sessKey,
                "core_calendar_get_calendar_upcoming_view",
                payload,
                AppJsonContext.Default.MoodleAjaxRequestUpcomingViewArgsArray,
                ct).ConfigureAwait(false);
            if (doc is null) return result;

            using (doc)
            {
                if (!TryGetAjaxData(doc.RootElement, out JsonElement data) ||
                    !data.TryGetProperty("events", out JsonElement eventsElem) ||
                    eventsElem.ValueKind != JsonValueKind.Array)
                {
                    return result;
                }

                CultureInfo de = CultureInfo.GetCultureInfo("de-DE");
                foreach (JsonElement ev in eventsElem.EnumerateArray())
                {
                    string moduleName = GetString(ev, "modulename");
                    if (moduleName.Equals("assign", StringComparison.OrdinalIgnoreCase) ||
                        moduleName.Equals("quiz", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (!ev.TryGetProperty("timestart", out JsonElement tsElem) || tsElem.ValueKind != JsonValueKind.Number)
                    {
                        continue;
                    }

                    DateTimeOffset start = DateTimeOffset.FromUnixTimeSeconds(tsElem.GetInt64()).ToLocalTime();
                    long durationSeconds = ev.TryGetProperty("timeduration", out JsonElement durElem) && durElem.ValueKind == JsonValueKind.Number
                        ? durElem.GetInt64()
                        : 5400;
                    if (durationSeconds <= 0) durationSeconds = 5400;

                    DateTimeOffset end = start.AddSeconds(durationSeconds);
                    string url = GetString(ev, "viewurl");
                    if (string.IsNullOrWhiteSpace(url)) url = GetString(ev, "url");

                    result.Add(new TimetableEntry
                    {
                        Title = WebUtility.HtmlDecode(GetString(ev, "name")),
                        EventType = string.IsNullOrWhiteSpace(moduleName) ? "Termin" : moduleName,
                        DayLabel = start.ToString("ddd, dd.MM.", de),
                        DayOfWeek = start.DayOfWeek,
                        StartMinutes = (start.Hour * 60) + start.Minute,
                        EndMinutes = (end.Hour * 60) + end.Minute,
                        StartTimeText = start.ToString("HH:mm"),
                        EndTimeText = end.ToString("HH:mm"),
                        NextStart = start,
                        NextEnd = end,
                        Room = WebUtility.HtmlDecode(GetString(ev, "location")),
                        CourseUrl = url,
                        Source = "ISIS",
                        IsRecurringWeekly = false
                    });
                }
            }

            return result;
        }

        private async Task<string> SaveResponseToFileAsync(
            HttpResponseMessage response,
            Uri finalUri,
            DocumentItem document,
            string downloadsDirectory,
            CancellationToken ct)
        {
            string fileName = ResolveFileName(response, finalUri, document);
            string targetPath = Path.Combine(downloadsDirectory, SanitizeFileName(fileName));

            await using Stream networkStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using FileStream fileStream = new(targetPath, FileMode.Create, FileAccess.Write, FileShare.None);
            await networkStream.CopyToAsync(fileStream, ct).ConfigureAwait(false);

            long length = new FileInfo(targetPath).Length;
            if (length == 0)
            {
                throw new InvalidOperationException("Die heruntergeladene Datei ist leer (0 Bytes).");
            }

            document.LocalPath = targetPath;
            document.FileName = Path.GetFileName(targetPath);
            document.Extension = Path.GetExtension(targetPath).ToLowerInvariant();
            document.FileSizeText = FormatFileSize(length);
            document.IsDownloaded = true;
            return targetPath;
        }

        private static string? ExtractEmbeddedPluginFileUrl(string html, Uri baseUri)
        {
            Match m = Regex.Match(html, @"(?:href|src|data)\s*=\s*[""']([^""']*/pluginfile\.php/[^""']+)[""']", RegexOptions.IgnoreCase);
            if (m.Success && Uri.TryCreate(baseUri, WebUtility.HtmlDecode(m.Groups[1].Value), out Uri? resolved))
            {
                return resolved.ToString();
            }
            return null;
        }

        private async Task<JsonDocument?> PostAjaxAsync<T>(
            string sessKey,
            string info,
            T payload,
            JsonTypeInfo<T> typeInfo,
            CancellationToken ct)
        {
            string url = $"{IsisBaseUrl}/lib/ajax/service.php?sesskey={Uri.EscapeDataString(sessKey)}&info={Uri.EscapeDataString(info)}";
            using StringContent content = new(JsonSerializer.Serialize(payload, typeInfo), Encoding.UTF8, "application/json");
            using HttpResponseMessage response = await _auth.Client.PostAsync(url, content, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            try { return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false)); }
            catch { return null; }
        }

        private static bool TryGetAjaxData(JsonElement root, out JsonElement data)
        {
            data = default;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0) return false;
            JsonElement first = root[0];
            if (first.TryGetProperty("error", out JsonElement errElem) && errElem.ValueKind == JsonValueKind.True) return false;
            return first.TryGetProperty("data", out data) && data.ValueKind == JsonValueKind.Object;
        }

        private static string? ExtractSessKey(string html)
        {
            Match m = Regex.Match(html, @"""sesskey""\s*:\s*""([^""]+)""", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value : null;
        }

        private static string? ExtractDisplayName(string html)
        {
            string[] patterns =
            {
                @"data-userfullname\s*=\s*""([^""]+)""",
                @"<span\b[^>]*class\s*=\s*""[^""']*usertext[^""']*""[^>]*>(.*?)</span>",
                @"<span\b[^>]*class\s*=\s*""[^""']*userinitials[^""']*""[^>]*aria-label\s*=\s*""([^""]+)"""
            };

            foreach (string pattern in patterns)
            {
                Match m = Regex.Match(html, pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline);
                if (m.Success)
                {
                    string candidate = HtmlParsingHelper.StripHtml(m.Groups[1].Value);
                    if (candidate.Length > 1) return candidate;
                }
            }
            return null;
        }

        private static string ResolveFileName(HttpResponseMessage response, Uri finalUri, DocumentItem doc)
        {
            string? fileName = response.Content.Headers.ContentDisposition?.FileNameStar
                               ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"');
            if (string.IsNullOrWhiteSpace(fileName))
            {
                string pathName = Uri.UnescapeDataString(Path.GetFileName(finalUri.AbsolutePath));
                if (!string.IsNullOrWhiteSpace(pathName) && !pathName.Equals("view.php", StringComparison.OrdinalIgnoreCase))
                {
                    fileName = pathName;
                }
            }
            if (string.IsNullOrWhiteSpace(fileName))
            {
                fileName = !string.IsNullOrWhiteSpace(doc.FileName) ? doc.FileName : doc.Title;
            }
            if (!Path.HasExtension(fileName))
            {
                fileName += response.Content.Headers.ContentType?.MediaType switch
                {
                    "application/pdf" => ".pdf",
                    "application/zip" => ".zip",
                    "text/plain" => ".txt",
                    "image/png" => ".png",
                    "image/jpeg" => ".jpg",
                    "application/vnd.openxmlformats-officedocument.presentationml.presentation" => ".pptx",
                    "application/vnd.openxmlformats-officedocument.wordprocessingml.document" => ".docx",
                    _ => ".pdf"
                };
            }
            return fileName;
        }

        private static string SanitizeFileName(string name)
        {
            char[] invalid = Path.GetInvalidFileNameChars();
            string cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
            return string.IsNullOrWhiteSpace(cleaned) ? "isis_dokument.pdf" : cleaned;
        }

        private static string FormatFileSize(long bytes)
        {
            CultureInfo de = CultureInfo.GetCultureInfo("de-DE");
            if (bytes < 1024) return $"{bytes} B";
            double kb = bytes / 1024.0;
            if (kb < 1024) return $"{kb.ToString("F0", de)} KB";
            return $"{(kb / 1024.0).ToString("F1", de)} MB";
        }

        private static string FormatGermanDueDate(DateTimeOffset due)
        {
            CultureInfo de = CultureInfo.GetCultureInfo("de-DE");
            if (due.Date == DateTime.Today) return $"Heute, {due:HH:mm}";
            if (due.Date == DateTime.Today.AddDays(1)) return $"Morgen, {due:HH:mm}";
            return due.ToString("ddd, dd. MMM • HH:mm", de);
        }

        private static string GetString(JsonElement obj, string property) =>
            obj.TryGetProperty(property, out JsonElement elem) && elem.ValueKind == JsonValueKind.String
                ? elem.GetString() ?? string.Empty
                : string.Empty;
    }
}
