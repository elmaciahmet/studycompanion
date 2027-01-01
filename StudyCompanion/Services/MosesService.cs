using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using StudyCompanion.Helpers;
using StudyCompanion.Models;

namespace StudyCompanion.Services
{
    public sealed class MosesService
    {
        private const string MosesBaseUrl = "https://moseskonto.tu-berlin.de";
        private const string MosesIndexUrl = "https://moseskonto.tu-berlin.de/moses/index.html";
        private readonly ShibbolethAuthService _auth;

        public MosesService(ShibbolethAuthService auth)
        {
            _auth = auth ?? throw new ArgumentNullException(nameof(auth));
        }

        public sealed record MosesFetchResult(
            bool Connected,
            string? DisplayName,
            string? StudyProgram,
            List<TimetableEntry> Timetable,
            List<ExamItem> CurrentSemesterRegisteredExams,
            List<ExamItem> HistoricalPassedExams,
            string? DetectedIcsUrl,
            string? Warning);

        public static string NormalizeIcsUrl(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return string.Empty;
            }

            string candidate = raw.Trim().Trim('"', '\'');
            if (candidate.StartsWith("webcals://", StringComparison.OrdinalIgnoreCase))
            {
                candidate = "https://" + candidate["webcals://".Length..];
            }
            else if (candidate.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase))
            {
                candidate = "https://" + candidate["webcal://".Length..];
            }

            if (Uri.TryCreate(candidate, UriKind.Absolute, out Uri? uri) &&
                (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
            {
                return uri.ToString();
            }

            return string.Empty;
        }

        public async Task<MosesFetchResult> FetchMosesDataAsync(
            SemesterInfo currentSemester,
            string? configuredIcsUrl = null,
            CancellationToken ct = default)
        {
            List<TimetableEntry> timetable = new();
            List<ExamItem> allExams = new();
            string? detectedIcsUrl = null;
            string? icsWarning = null;

            // Priority 1: User-configured personal MOSES ICS-Link (works even if HTML session expired)
            string normalizedConfigured = NormalizeIcsUrl(configuredIcsUrl);
            if (!string.IsNullOrWhiteSpace(normalizedConfigured))
            {
                try
                {
                    string icalText = await FetchRawIcsAsync(new Uri(normalizedConfigured), ct).ConfigureAwait(false);
                    if (icalText.Contains("BEGIN:VEVENT", StringComparison.OrdinalIgnoreCase))
                    {
                        timetable = ParseIcal(icalText, currentSemester);
                        detectedIcsUrl = normalizedConfigured;
                    }
                    else
                    {
                        icsWarning = "Der hinterlegte MOSES-ICS-Link enthält keine Termine.";
                    }
                }
                catch (Exception ex)
                {
                    icsWarning = $"MOSES-ICS-Abruf fehlgeschlagen: {ex.Message}";
                }
            }

            try
            {
                using HttpResponseMessage indexResp = await _auth.Client.GetAsync(MosesIndexUrl, ct).ConfigureAwait(false);
                Uri indexUri = indexResp.RequestMessage?.RequestUri ?? new Uri(MosesIndexUrl);
                string indexHtml = await indexResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

                if (!ShibbolethAuthService.IsAuthenticatedAtTarget(indexUri, ShibbolethAuthService.MosesExpectedHost, indexHtml))
                {
                    return new MosesFetchResult(false, null, null, DeduplicateTimetable(timetable), new List<ExamItem>(),
                        new List<ExamItem>(), detectedIcsUrl,
                        icsWarning ?? "MOSES-Sitzung nicht aktiv oder abgelaufen.");
                }

                string indexPlain = HtmlParsingHelper.StripHtml(indexHtml);
                TryExtractLectureWeekInfo(indexPlain, currentSemester);
                string? displayName = ExtractProfileName(indexPlain);
                string? studyProgram = null;
                string? indexProgram = StudyProgramDetector.ExtractFromHtml(indexHtml);

                List<Uri> allLinks = ExtractLinks(indexHtml, indexUri);

                // Check stammblatt.html first (most authoritative), then index, pruefungen, noten
                string? stammblattProgram = null;
                Uri[] profileCandidates = new[] { new Uri($"{MosesBaseUrl}/moses/konto/stammblatt.html") }
                    .Concat(allLinks.Where(u => HtmlParsingHelper.ContainsAny(u.PathAndQuery, "stammblatt", "profil")))
                    .Distinct()
                    .Take(2)
                    .ToArray();

                foreach (Uri pUrl in profileCandidates)
                {
                    try
                    {
                        string pHtml = await _auth.Client.GetStringAsync(pUrl, ct).ConfigureAwait(false);
                        stammblattProgram = StudyProgramDetector.ExtractFromHtml(pHtml);
                        if (!string.IsNullOrWhiteSpace(stammblattProgram))
                        {
                            break;
                        }
                    }
                    catch
                    {
                        // Ignore
                    }
                }

                studyProgram = stammblattProgram ?? indexProgram;

                // Priority 2: Timetable discovery on MOSES HTML pages (auto-detect ICS link if not configured)
                if (timetable.Count == 0)
                {
                    List<Uri> timetableCandidates = allLinks
                        .Where(u => HtmlParsingHelper.ContainsAny(u.PathAndQuery, "stundenplan", "kalender", "termine"))
                        .Append(new Uri($"{MosesBaseUrl}/moses/konto/stundenplan.html"))
                        .Append(new Uri($"{MosesBaseUrl}/moses/verzeichnis/stundenplan.html"))
                        .Append(new Uri($"{MosesBaseUrl}/moses/verzeichnis/stundenplan/index.html"))
                        .Append(new Uri($"{MosesBaseUrl}/moses/stundenplan/index.html"))
                        .Distinct()
                        .Take(6)
                        .ToList();

                    foreach (Uri candidate in timetableCandidates)
                    {
                        try
                        {
                            using HttpResponseMessage resp = await _auth.Client.GetAsync(candidate, ct).ConfigureAwait(false);
                            if (!resp.IsSuccessStatusCode) continue;

                            Uri finalUri = resp.RequestMessage?.RequestUri ?? candidate;
                            if (!finalUri.Host.Equals(ShibbolethAuthService.MosesExpectedHost, StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }

                            string pageHtml = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                            TryExtractLectureWeekInfo(HtmlParsingHelper.StripHtml(pageHtml), currentSemester);
                            Uri? icalUrl = FindIcalLink(pageHtml, finalUri);
                            if (icalUrl is not null)
                            {
                                string icalText = await FetchRawIcsAsync(icalUrl, ct).ConfigureAwait(false);
                                if (icalText.Contains("BEGIN:VEVENT", StringComparison.OrdinalIgnoreCase))
                                {
                                    List<TimetableEntry> parsedIcal = ParseIcal(icalText, currentSemester);
                                    if (parsedIcal.Count > 0)
                                    {
                                        timetable = parsedIcal;
                                        detectedIcsUrl ??= icalUrl.ToString();
                                        break;
                                    }
                                }
                            }

                            List<TimetableEntry> htmlEntries = ParseHtmlTimetable(pageHtml, finalUri.ToString());
                            if (htmlEntries.Count > 0)
                            {
                                timetable.AddRange(htmlEntries);
                                break;
                            }
                        }
                        catch
                        {
                            // Try next candidate
                        }
                    }
                }

                // Exam & grades discovery
                List<Uri> examCandidates = allLinks
                    .Where(u => HtmlParsingHelper.ContainsAny(u.PathAndQuery, "pruefung", "klausur", "noten", "anmeldung"))
                    .Append(new Uri($"{MosesBaseUrl}/moses/konto/pruefungen.html"))
                    .Append(new Uri($"{MosesBaseUrl}/moses/konto/noten.html"))
                    .Distinct()
                    .Take(4)
                    .ToList();

                foreach (Uri candidate in examCandidates)
                {
                    try
                    {
                        using HttpResponseMessage resp = await _auth.Client.GetAsync(candidate, ct).ConfigureAwait(false);
                        if (!resp.IsSuccessStatusCode) continue;

                        Uri finalUri = resp.RequestMessage?.RequestUri ?? candidate;
                        if (!finalUri.Host.Equals(ShibbolethAuthService.MosesExpectedHost, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        string pageHtml = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        studyProgram ??= StudyProgramDetector.ExtractFromHtml(pageHtml);
                        allExams.AddRange(ParseHtmlExams(pageHtml, finalUri.ToString()));
                    }
                    catch
                    {
                        // Try next candidate
                    }
                }

                // Deduplicate
                timetable = DeduplicateTimetable(timetable);

                allExams = allExams
                    .GroupBy(e => $"{HtmlParsingHelper.NormalizeTitleKey(e.Title)}|{e.DateText}", StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.First())
                    .ToList();

                // Split into CURRENT SEMESTER registered vs HISTORICAL passed exams
                List<ExamItem> currentRegistered = new();
                List<ExamItem> historicalPassed = new();

                foreach (ExamItem exam in allExams)
                {
                    if (exam.IsPassed)
                    {
                        historicalPassed.Add(exam);
                    }

                    bool isCurrent = SemesterHelper.IsCurrentSemester(
                        $"{exam.SemesterLabel} {exam.Title}",
                        exam.ExamDate,
                        currentSemester,
                        defaultIfUnknown: false);

                    if (isCurrent && !exam.IsPassed &&
                        !HtmlParsingHelper.ContainsAny(exam.Status, "abgemeldet", "nicht bestanden"))
                    {
                        exam.IsRegistered = true;
                        currentRegistered.Add(exam);
                    }
                }

                return new MosesFetchResult(true, displayName, studyProgram, timetable, currentRegistered, historicalPassed, detectedIcsUrl, icsWarning);
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                return new MosesFetchResult(false, null, null, DeduplicateTimetable(timetable), new List<ExamItem>(),
                    new List<ExamItem>(), detectedIcsUrl, icsWarning ?? "MOSES-Abruf: Zeitüberschreitung.");
            }
            catch (Exception ex)
            {
                return new MosesFetchResult(false, null, null, DeduplicateTimetable(timetable), new List<ExamItem>(),
                    new List<ExamItem>(), detectedIcsUrl, icsWarning ?? $"MOSES-Fehler: {ex.Message}");
            }
        }

        private async Task<string> FetchRawIcsAsync(Uri icsUri, CancellationToken ct)
        {
            try
            {
                string withAuth = await _auth.Client.GetStringAsync(icsUri, ct).ConfigureAwait(false);
                if (withAuth.Contains("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase) ||
                    withAuth.Contains("BEGIN:VEVENT", StringComparison.OrdinalIgnoreCase))
                {
                    return withAuth;
                }
            }
            catch
            {
                // Fall back to cookie-less fetch for personal token-authenticated feeds
            }

            using HttpClient plainClient = new() { Timeout = TimeSpan.FromSeconds(20) };
            return await plainClient.GetStringAsync(icsUri, ct).ConfigureAwait(false);
        }

        private static List<TimetableEntry> DeduplicateTimetable(List<TimetableEntry> entries)
        {
            return entries
                .GroupBy(t =>
                {
                    string dateKey = t.IsRecurringWeekly
                        ? (t.DayOfWeek?.ToString() ?? string.Empty)
                        : (t.NextStart?.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? t.DayLabel);
                    return $"{t.Title}|{dateKey}|{t.StartTimeText}|{t.Room}";
                }, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();
        }

        private static List<TimetableEntry> ParseIcal(string ical, SemesterInfo currentSemester)
        {
            List<TimetableEntry> entries = new();
            CultureInfo de = CultureInfo.GetCultureInfo("de-DE");
            string unfolded = Regex.Replace(ical, @"\r?\n[ \t]", string.Empty);
            MatchCollection blocks = Regex.Matches(unfolded, @"BEGIN:VEVENT(.*?)END:VEVENT", RegexOptions.Singleline | RegexOptions.IgnoreCase);

            DateTime windowStart = currentSemester.StartDate.ToLocalTime().Date.AddDays(-30);
            DateTime windowEnd = currentSemester.EndDate.ToLocalTime().Date.AddDays(45);

            foreach (Match block in blocks)
            {
                string body = block.Groups[1].Value;
                string summary = UnescapeIcalText(GetIcalField(body, "SUMMARY"));
                string location = UnescapeIcalText(GetIcalField(body, "LOCATION"));
                string description = UnescapeIcalText(GetIcalField(body, "DESCRIPTION"));
                string rrule = GetIcalField(body, "RRULE");

                if (string.IsNullOrWhiteSpace(summary) || !TryParseIcalDate(GetIcalField(body, "DTSTART"), out DateTimeOffset start))
                {
                    continue;
                }

                TimeSpan duration = TimeSpan.FromMinutes(90);
                if (TryParseIcalDate(GetIcalField(body, "DTEND"), out DateTimeOffset end) && end > start)
                {
                    duration = end - start;
                }

                string eventType = GuessEventType(summary + " " + description);
                string lecturer = Regex.Match(
                    description,
                    @"(?:Prof\.|Dr\.|Dozent(?:in)?|Tutor(?:ium)?)\s*[:\-]?\s*([^,;\n]{2,40})",
                    RegexOptions.IgnoreCase).Value.Trim();

                HashSet<DateTime> excludedDates = ParseExDates(body);

                if (rrule.Contains("FREQ=WEEKLY", StringComparison.OrdinalIgnoreCase))
                {
                    int interval = 1;
                    Match intMatch = Regex.Match(rrule, @"INTERVAL=(\d+)", RegexOptions.IgnoreCase);
                    if (intMatch.Success && int.TryParse(intMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int iv) && iv >= 1)
                    {
                        interval = iv;
                    }

                    int? maxCount = null;
                    Match cntMatch = Regex.Match(rrule, @"COUNT=(\d+)", RegexOptions.IgnoreCase);
                    if (cntMatch.Success && int.TryParse(cntMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int cnt) && cnt >= 1)
                    {
                        maxCount = cnt;
                    }

                    DateTime limitDate = windowEnd;
                    Match untilMatch = Regex.Match(rrule, @"UNTIL=([0-9TZ]+)", RegexOptions.IgnoreCase);
                    if (untilMatch.Success && TryParseIcalDate(untilMatch.Groups[1].Value, out DateTimeOffset untilDto))
                    {
                        DateTime untilLocal = untilDto.ToLocalTime().Date;
                        if (untilLocal < limitDate) limitDate = untilLocal;
                    }

                    int emitted = 0;
                    DateTimeOffset occ = start.ToLocalTime();
                    for (int step = 0; step < 120; step++)
                    {
                        if (occ.Date > limitDate) break;
                        if (maxCount.HasValue && emitted >= maxCount.Value) break;

                        if (!excludedDates.Contains(occ.Date) && occ.Date >= windowStart)
                        {
                            entries.Add(CreateIcalEntry(summary, eventType, occ, occ.Add(duration), location, lecturer, de));
                        }

                        emitted++;
                        occ = occ.AddDays(7 * interval);
                    }
                }
                else
                {
                    DateTimeOffset localStart = start.ToLocalTime();
                    if (localStart.Date >= windowStart && localStart.Date <= windowEnd && !excludedDates.Contains(localStart.Date))
                    {
                        entries.Add(CreateIcalEntry(summary, eventType, localStart, localStart.Add(duration), location, lecturer, de));
                    }
                }
            }

            return entries;
        }

        private static TimetableEntry CreateIcalEntry(
            string summary,
            string eventType,
            DateTimeOffset start,
            DateTimeOffset end,
            string location,
            string lecturer,
            CultureInfo de)
        {
            return new TimetableEntry
            {
                Title = summary,
                EventType = eventType,
                DayLabel = start.ToString("ddd, dd.MM.", de),
                DayOfWeek = start.DayOfWeek,
                StartMinutes = (start.Hour * 60) + start.Minute,
                EndMinutes = (end.Hour * 60) + end.Minute,
                StartTimeText = start.ToString("HH:mm", de),
                EndTimeText = end.ToString("HH:mm", de),
                NextStart = start,
                NextEnd = end,
                Room = location,
                Lecturer = lecturer,
                CourseUrl = MosesIndexUrl,
                Source = "MOSES",
                IsRecurringWeekly = false
            };
        }

        private static HashSet<DateTime> ParseExDates(string body)
        {
            HashSet<DateTime> dates = new();
            foreach (Match m in Regex.Matches(body, @"^EXDATE(?:;[^:]*)?:(.*)$", RegexOptions.Multiline | RegexOptions.IgnoreCase))
            {
                string[] parts = m.Groups[1].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                foreach (string part in parts)
                {
                    if (TryParseIcalDate(part, out DateTimeOffset dto))
                    {
                        dates.Add(dto.ToLocalTime().Date);
                    }
                }
            }

            return dates;
        }

        private static List<TimetableEntry> ParseHtmlTimetable(string html, string sourceUrl)
        {
            List<TimetableEntry> entries = new();
            CultureInfo de = CultureInfo.GetCultureInfo("de-DE");
            Regex timeRangeRegex = new(@"\b([01]?\d|2[0-3]):([0-5]\d)\s*(?:[-–—]|bis)\s*([01]?\d|2[0-3]):([0-5]\d)\b", RegexOptions.IgnoreCase);
            Regex roomRegex = new(@"\b(?:Audimax|H\s*\d{3,4}|MA\s*\d{3}|TEL\s*\d{3}|MAR\s*[\d\.]+|EMH\s*\d{3}|EW\s*\d{3}|ER\s*\d{3}|EB\s*\d{3}|TC\s*\d{3}|FH\s*\d{3}|BH-N\s*\d{3}|BH-S\s*\d{3}|EN\s*\d{3}|MS\s*\d{3}|A\s*\d{3})\b", RegexOptions.IgnoreCase);

            foreach (Match row in Regex.Matches(html, @"<tr\b[^>]*>(.*?)</tr>", RegexOptions.IgnoreCase | RegexOptions.Singleline))
            {
                string rowText = HtmlParsingHelper.StripHtml(row.Groups[1].Value);
                if (rowText.Length < 10 || rowText.Length > 400) continue;

                Match timeMatch = timeRangeRegex.Match(rowText);
                if (!timeMatch.Success || !TryParseGermanDayOfWeek(rowText, out DayOfWeek dayOfWeek, out string dayLabel))
                {
                    continue;
                }

                int sh = int.Parse(timeMatch.Groups[1].Value, CultureInfo.InvariantCulture);
                int sm = int.Parse(timeMatch.Groups[2].Value, CultureInfo.InvariantCulture);
                int eh = int.Parse(timeMatch.Groups[3].Value, CultureInfo.InvariantCulture);
                int em = int.Parse(timeMatch.Groups[4].Value, CultureInfo.InvariantCulture);

                DateTimeOffset nextStart = ComputeNextOccurrence(dayOfWeek, sh, sm);
                DateTimeOffset nextEnd = nextStart.Date.AddHours(eh).AddMinutes(em);
                if (nextEnd <= nextStart) nextEnd = nextStart.AddMinutes(90);

                string room = roomRegex.Match(rowText).Value.Trim();
                string title = timeRangeRegex.Replace(rowText, " ");
                title = Regex.Replace(title, @"\b(Montag|Dienstag|Mittwoch|Donnerstag|Freitag|Samstag|Sonntag|Mo|Di|Mi|Do|Fr|Sa|So)\b\.?", " ", RegexOptions.IgnoreCase);
                if (!string.IsNullOrWhiteSpace(room)) title = title.Replace(room, " ", StringComparison.OrdinalIgnoreCase);
                title = Regex.Replace(title, @"\s+", " ").Trim(' ', '-', '–', '•', ',', '|');
                if (title.Length < 3) continue;
                if (title.Length > 80) title = title[..80].Trim() + "…";

                entries.Add(new TimetableEntry
                {
                    Title = title,
                    EventType = GuessEventType(rowText),
                    DayLabel = $"{dayLabel}, {nextStart.ToString("dd.MM.", de)}",
                    DayOfWeek = dayOfWeek,
                    StartMinutes = (sh * 60) + sm,
                    EndMinutes = (eh * 60) + em,
                    StartTimeText = $"{sh:D2}:{sm:D2}",
                    EndTimeText = $"{eh:D2}:{em:D2}",
                    NextStart = nextStart,
                    NextEnd = nextEnd,
                    Room = room,
                    CourseUrl = sourceUrl,
                    Source = "MOSES",
                    IsRecurringWeekly = true
                });
            }

            return entries;
        }

        private static List<ExamItem> ParseHtmlExams(string html, string sourceUrl)
        {
            List<ExamItem> exams = new();
            CultureInfo de = CultureInfo.GetCultureInfo("de-DE");
            Regex dateRegex = new(@"\b(\d{2})\.(\d{2})\.(\d{4})\b");
            Regex gradeRegex = new(@"\b([1-5],[037])\b");

            foreach (Match row in Regex.Matches(html, @"<tr\b[^>]*>(.*?)</tr>", RegexOptions.IgnoreCase | RegexOptions.Singleline))
            {
                string rowHtml = row.Groups[1].Value;
                if (!rowHtml.Contains("<td", StringComparison.OrdinalIgnoreCase)) continue;

                List<string> cells = Regex.Matches(rowHtml, @"<td\b[^>]*>(.*?)</td>", RegexOptions.IgnoreCase | RegexOptions.Singleline)
                    .Select(c => HtmlParsingHelper.StripHtml(c.Groups[1].Value))
                    .Where(t => !string.IsNullOrWhiteSpace(t))
                    .ToList();
                if (cells.Count < 2) continue;

                string combined = string.Join(" | ", cells);
                Match dateMatch = dateRegex.Match(combined);
                bool hasKeyword = HtmlParsingHelper.ContainsAny(combined,
                    "klausur", "prüfung", "pruefung", "e-prüfung", "angemeldet", "bestätigt", "bestanden", "mündlich");
                if (!dateMatch.Success && !hasKeyword) continue;

                DateTimeOffset? examDate = null;
                string dateText = "Kein Prüfungsdatum gefunden";
                if (dateMatch.Success && DateTime.TryParseExact(dateMatch.Value, "dd.MM.yyyy", de, DateTimeStyles.None, out DateTime dt))
                {
                    examDate = new DateTimeOffset(dt, DateTimeOffset.Now.Offset);
                    dateText = dt.ToString("ddd, dd.MM.yyyy", de);
                }

                var withdraw = HtmlParsingHelper.ExtractDateNearKeywords(combined, "Abmeldefrist", "Rücktritt", "Abmeldung");
                var second = HtmlParsingHelper.ExtractDateNearKeywords(combined, "Zweittermin", "Nachklausur", "2. Termin");
                var semTag = SemesterHelper.TryExtractSemesterTag(combined);
                string semesterLabel = semTag.HasValue
                    ? (semTag.Value.IsWinter
                        ? $"WiSe {semTag.Value.StartYear}/{(semTag.Value.StartYear + 1) % 100:D2}"
                        : $"SoSe {semTag.Value.StartYear}")
                    : string.Empty;

                string gradeStr = gradeRegex.Match(combined).Value;
                bool hasGrade = double.TryParse(gradeStr.Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out double gradeVal);
                bool isPassed = HtmlParsingHelper.ContainsAny(combined, "bestanden") && !HtmlParsingHelper.ContainsAny(combined, "nicht bestanden")
                                || (hasGrade && gradeVal <= 4.0);

                string status = cells.FirstOrDefault(t =>
                    HtmlParsingHelper.ContainsAny(t, "bestätigt", "angemeldet", "zugelassen", "offen", "abgemeldet", "bestanden", "nicht bestanden"))
                    ?? (isPassed ? "Bestanden" : "Angemeldet");

                string title = cells.FirstOrDefault(t =>
                                   !dateRegex.IsMatch(t) &&
                                   t.Length >= 3 &&
                                   !HtmlParsingHelper.ContainsAny(t, "angemeldet", "bestätigt", "bestanden"))
                               ?? cells.FirstOrDefault()
                               ?? "Prüfung";

                string room = Regex.Match(combined, @"\b(?:Audimax|H\s*\d{3,4}|MA\s*\d{3}|TEL\s*\d{3}|MAR\s*[\d\.]+|EMH\s*\d{3}|EW\s*\d{3})\b",
                    RegexOptions.IgnoreCase).Value.Trim();

                exams.Add(new ExamItem
                {
                    Title = title.Length > 90 ? title[..90].Trim() + "…" : title,
                    CourseName = title,
                    ExamType = HtmlParsingHelper.ContainsAny(combined, "e-prüfung", "e-klausur") ? "E-Prüfung"
                        : HtmlParsingHelper.ContainsAny(combined, "mündlich") ? "Mündliche Prüfung"
                        : "Klausur",
                    ExamDate = examDate,
                    DateText = dateText,
                    WithdrawDeadlineText = withdraw.Text ?? "Keine Abmeldefrist gefunden",
                    SecondAttemptDateText = second.Text ?? "Kein Zweittermin gefunden",
                    SemesterLabel = semesterLabel,
                    Status = status,
                    Room = room,
                    EctsCredits = HtmlParsingHelper.TryExtractEcts(combined),
                    Grade = hasGrade ? gradeStr : null,
                    IsPassed = isPassed,
                    IsRegistered = !isPassed,
                    Url = sourceUrl,
                    Source = "MOSES"
                });
            }

            return exams;
        }

        private static List<Uri> ExtractLinks(string html, Uri baseUri)
        {
            List<Uri> result = new();
            foreach (Match m in Regex.Matches(html, @"<a\b[^>]*href\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase))
            {
                string href = WebUtility.HtmlDecode(m.Groups[1].Value);
                if (Uri.TryCreate(baseUri, href, out Uri? resolved) &&
                    resolved.Host.Equals(ShibbolethAuthService.MosesExpectedHost, StringComparison.OrdinalIgnoreCase))
                {
                    result.Add(resolved);
                }
            }

            return result;
        }

        private static Uri? FindIcalLink(string html, Uri baseUri)
        {
            foreach (Match m in Regex.Matches(html, @"<a\b[^>]*href\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase))
            {
                string href = NormalizeIcsUrl(WebUtility.HtmlDecode(m.Groups[1].Value));
                if (!string.IsNullOrWhiteSpace(href) &&
                    HtmlParsingHelper.ContainsAny(href, ".ics", "ical", "icalendar") &&
                    Uri.TryCreate(href, UriKind.Absolute, out Uri? resolved))
                {
                    return resolved;
                }

                string rawHref = WebUtility.HtmlDecode(m.Groups[1].Value);
                if (HtmlParsingHelper.ContainsAny(rawHref, ".ics", "ical", "icalendar") &&
                    Uri.TryCreate(baseUri, rawHref, out Uri? relResolved))
                {
                    return relResolved;
                }
            }

            // JSF/PrimeFaces copy-to-clipboard inputs often hold the personal ICS feed URL
            foreach (Match m in Regex.Matches(html, @"(?:value|data-clipboard-text)\s*=\s*[""']([^""']*(?:\.ics|ical|icalendar|webcal://)[^""']*)[""']", RegexOptions.IgnoreCase))
            {
                string candidate = NormalizeIcsUrl(WebUtility.HtmlDecode(m.Groups[1].Value));
                if (!string.IsNullOrWhiteSpace(candidate) && Uri.TryCreate(candidate, UriKind.Absolute, out Uri? inputResolved))
                {
                    return inputResolved;
                }
            }

            Match rawUrlMatch = Regex.Match(
                html,
                @"(?:https?|webcals?)://moseskonto\.tu-berlin\.de/[^\s""'<>]*(?:ics|ical)[^\s""'<>]*",
                RegexOptions.IgnoreCase);
            if (rawUrlMatch.Success)
            {
                string candidate = NormalizeIcsUrl(WebUtility.HtmlDecode(rawUrlMatch.Value));
                if (!string.IsNullOrWhiteSpace(candidate) && Uri.TryCreate(candidate, UriKind.Absolute, out Uri? directResolved))
                {
                    return directResolved;
                }
            }

            return null;
        }

        private static void TryExtractLectureWeekInfo(string plainText, SemesterInfo currentSemester)
        {
            if (string.IsNullOrWhiteSpace(plainText))
            {
                return;
            }

            if (!currentSemester.CurrentLectureWeek.HasValue)
            {
                Match weekMatch = Regex.Match(
                    plainText,
                    @"\b(?:(\d{1,2})\.\s*Vorlesungswoche|Vorlesungswoche\s*(\d{1,2}))\b",
                    RegexOptions.IgnoreCase);
                if (weekMatch.Success)
                {
                    string raw = weekMatch.Groups[1].Success ? weekMatch.Groups[1].Value : weekMatch.Groups[2].Value;
                    if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int week) &&
                        week is >= 1 and <= 20)
                    {
                        currentSemester.CurrentLectureWeek = week;
                        currentSemester.FirstLectureMonday ??= SemesterHelper.GetMonday(DateTimeOffset.Now).AddDays(-(week - 1) * 7);
                    }
                }
            }

            if (!currentSemester.LecturePeriodEnd.HasValue || !currentSemester.FirstLectureMonday.HasValue)
            {
                Match rangeMatch = Regex.Match(
                    plainText,
                    @"Vorlesungszeit\s*:?\s*(\d{2}\.\d{2}\.\d{4})\s*(?:[-–—]|bis)\s*(\d{2}\.\d{2}\.\d{4})",
                    RegexOptions.IgnoreCase);
                if (rangeMatch.Success)
                {
                    CultureInfo de = CultureInfo.GetCultureInfo("de-DE");
                    if (DateTime.TryParseExact(rangeMatch.Groups[1].Value, "dd.MM.yyyy", de, DateTimeStyles.None, out DateTime startDt) &&
                        DateTime.TryParseExact(rangeMatch.Groups[2].Value, "dd.MM.yyyy", de, DateTimeStyles.None, out DateTime endDt))
                    {
                        DateTimeOffset startOffset = new(startDt, DateTimeOffset.Now.Offset);
                        DateTimeOffset endOffset = new(endDt, DateTimeOffset.Now.Offset);
                        currentSemester.FirstLectureMonday ??= SemesterHelper.GetMonday(startOffset);
                        currentSemester.LecturePeriodEnd ??= endOffset;
                        if (!currentSemester.CurrentLectureWeek.HasValue)
                        {
                            currentSemester.CurrentLectureWeek = SemesterHelper.GetLectureWeekForDate(currentSemester, DateTimeOffset.Now);
                        }
                    }
                }
            }
        }

        private static string? ExtractProfileName(string plainText)
        {
            Match m = Regex.Match(plainText, @"(?:Willkommen|Angemeldet als|Benutzer)\s*:?\s*([A-ZÄÖÜa-zäöüß\-]+\s+[A-ZÄÖÜa-zäöüß\-]+)", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.Trim() : null;
        }

        private static string GetIcalField(string block, string fieldName)
        {
            Match m = Regex.Match(block, $@"^{Regex.Escape(fieldName)}(?:;[^:]*)?:(.*)$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.Trim() : string.Empty;
        }

        private static bool TryParseIcalDate(string raw, out DateTimeOffset result)
        {
            result = default;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string clean = raw.Trim();
            if (clean.EndsWith('Z') && DateTime.TryParseExact(clean, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime utc))
            {
                result = new DateTimeOffset(utc, TimeSpan.Zero).ToLocalTime();
                return true;
            }
            if (DateTime.TryParseExact(clean, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime local))
            {
                result = new DateTimeOffset(local, DateTimeOffset.Now.Offset);
                return true;
            }
            if (DateTime.TryParseExact(clean, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime dateOnly))
            {
                result = new DateTimeOffset(dateOnly, DateTimeOffset.Now.Offset);
                return true;
            }
            return false;
        }

        private static string UnescapeIcalText(string text) => text
            .Replace(@"\n", " ", StringComparison.Ordinal)
            .Replace(@"\N", " ", StringComparison.Ordinal)
            .Replace(@"\,", ",", StringComparison.Ordinal)
            .Replace(@"\;", ";", StringComparison.Ordinal)
            .Replace(@"\\", @"\", StringComparison.Ordinal)
            .Trim();

        private static string GuessEventType(string text) =>
            HtmlParsingHelper.ContainsAny(text, "vorlesung", " vl ", "(vl)") ? "Vorlesung"
            : HtmlParsingHelper.ContainsAny(text, "tutorium", " tu ", "(tu)") ? "Tutorium"
            : HtmlParsingHelper.ContainsAny(text, "übung", "uebung", " ue ", "(ue)") ? "Übung"
            : HtmlParsingHelper.ContainsAny(text, "integrierte veranstaltung", " iv ", "(iv)") ? "IV"
            : HtmlParsingHelper.ContainsAny(text, "seminar", "praktikum") ? "Seminar/Praktikum"
            : "Lehrveranstaltung";

        private static bool TryParseGermanDayOfWeek(string text, out DayOfWeek day, out string shortLabel)
        {
            (string Pattern, DayOfWeek Day, string Label)[] map =
            {
                (@"\b(Montag|Mo\.?)\b", DayOfWeek.Monday, "Mo"),
                (@"\b(Dienstag|Di\.?)\b", DayOfWeek.Tuesday, "Di"),
                (@"\b(Mittwoch|Mi\.?)\b", DayOfWeek.Wednesday, "Mi"),
                (@"\b(Donnerstag|Do\.?)\b", DayOfWeek.Thursday, "Do"),
                (@"\b(Freitag|Fr\.?)\b", DayOfWeek.Friday, "Fr"),
                (@"\b(Samstag|Sa\.?)\b", DayOfWeek.Saturday, "Sa"),
                (@"\b(Sonntag|So\.?)\b", DayOfWeek.Sunday, "So")
            };

            foreach (var item in map)
            {
                if (Regex.IsMatch(text, item.Pattern, RegexOptions.IgnoreCase))
                {
                    day = item.Day;
                    shortLabel = item.Label;
                    return true;
                }
            }

            day = DayOfWeek.Monday;
            shortLabel = "Mo";
            return false;
        }

        private static DateTimeOffset ComputeNextOccurrence(DayOfWeek targetDay, int hour, int minute)
        {
            DateTime now = DateTime.Now;
            int daysAhead = ((int)targetDay - (int)now.DayOfWeek + 7) % 7;
            DateTime candidate = now.Date.AddDays(daysAhead).AddHours(hour).AddMinutes(minute);
            if (candidate.AddMinutes(90) < now) candidate = candidate.AddDays(7);
            return new DateTimeOffset(candidate, DateTimeOffset.Now.Offset);
        }
    }
}
