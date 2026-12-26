using System;
using System.Collections.Generic;
using System.IO;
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
    public sealed class IsisCourseScanner
    {
        private static readonly string[] IgnoredUrlFragments =
        {
            "/theme/", "/pix/", "/user/icon/", "/lib/", "/core/"
        };

        private static readonly string[] IgnoredExtensions =
        {
            ".css", ".js", ".svg", ".ico", ".woff", ".woff2", ".ttf"
        };

        private static readonly Regex ResourceLinkRegex = new(
            @"<a\b[^>]*href\s*=\s*[""']([^""']*(?:/mod/resource/view\.php\?id=\d+|/pluginfile\.php/[^""']+))[""'][^>]*>(.*?)</a>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

        private static readonly Regex FolderLinkRegex = new(
            @"<a\b[^>]*href\s*=\s*[""']([^""']*/mod/folder/view\.php\?id=\d+[^""']*)[""'][^>]*>(.*?)</a>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

        private static readonly Regex PluginFileOnlyRegex = new(
            @"<a\b[^>]*href\s*=\s*[""']([^""']*/pluginfile\.php/[^""']+)[""'][^>]*>(.*?)</a>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

        private readonly HttpClient _client;

        public IsisCourseScanner(HttpClient client)
        {
            _client = client ?? throw new ArgumentNullException(nameof(client));
        }

        public sealed record CourseScanResult(
            CourseItem Course,
            List<DocumentItem> Documents,
            ExamItem? ExamCandidate);

        public async Task<(List<DocumentItem> Documents, List<ExamItem> ExamCandidates)> ScanCoursesAsync(
            List<CourseItem> courses,
            SemesterInfo currentSemester,
            string? downloadsDirectory,
            CancellationToken ct)
        {
            List<CourseItem> orderedTargets = courses
                .Where(c => !string.IsNullOrWhiteSpace(c.CourseUrl))
                .OrderByDescending(c => c.IsCurrentSemester)
                .ThenBy(c => c.FullName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(c => c.Id)
                .ToList();

            List<CourseItem> coursesToScan = orderedTargets.Where(c => c.IsCurrentSemester).Take(25).ToList();
            if (coursesToScan.Count == 0)
            {
                coursesToScan = orderedTargets.Take(15).ToList();
            }

            if (coursesToScan.Count == 0)
            {
                return (new List<DocumentItem>(), new List<ExamItem>());
            }

            // Index existing downloaded files once so cached files are marked deterministically
            Dictionary<string, string> localFilesByName = IndexLocalDownloads(downloadsDirectory);

            using SemaphoreSlim gate = new(4, 4);
            Task<CourseScanResult>[] tasks = coursesToScan
                .Select(course => ScanSingleCourseAsync(course, currentSemester, localFilesByName, gate, ct))
                .ToArray();

            CourseScanResult[] results = await Task.WhenAll(tasks).ConfigureAwait(false);

            // Deterministic aggregation in exact course order (no racing global cap!)
            List<DocumentItem> documents = new();
            List<ExamItem> examCandidates = new();
            HashSet<string> seenDocUrls = new(StringComparer.OrdinalIgnoreCase);

            foreach (CourseScanResult result in results)
            {
                if (result.ExamCandidate is not null)
                {
                    examCandidates.Add(result.ExamCandidate);
                }

                foreach (DocumentItem doc in result.Documents)
                {
                    if (seenDocUrls.Add(doc.DownloadUrl))
                    {
                        documents.Add(doc);
                    }
                }
            }

            return (documents, examCandidates);
        }

        private async Task<CourseScanResult> ScanSingleCourseAsync(
            CourseItem course,
            SemesterInfo currentSemester,
            Dictionary<string, string> localFilesByName,
            SemaphoreSlim gate,
            CancellationToken ct)
        {
            List<DocumentItem> courseDocs = new();
            ExamItem? examCandidate = null;

            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                string html = await _client.GetStringAsync(course.CourseUrl, ct).ConfigureAwait(false);
                string plain = HtmlParsingHelper.StripHtml(html);
                Uri baseUri = new(course.CourseUrl);

                course.DetectedEcts ??= HtmlParsingHelper.TryExtractEcts(plain);
                course.SummaryText = ExtractCourseSummary(html);

                examCandidate = BuildCourseExamCandidate(course, plain, currentSemester);
                course.ExamInfoSummary =
                    $"Anmeldefrist: {examCandidate.RegistrationDeadlineText} • Termin: {examCandidate.DateText}";

                HashSet<string> seenInCourse = new(StringComparer.OrdinalIgnoreCase);

                // 1. Direct resource & pluginfile links
                foreach (DocumentItem doc in ExtractDocumentsFromHtml(html, baseUri, course.FullName, null, localFilesByName))
                {
                    if (seenInCourse.Add(doc.DownloadUrl))
                    {
                        courseDocs.Add(doc);
                    }
                }

                // 2. Moodle folder pages (/mod/folder/view.php?id=...)
                List<(Uri Url, string Title)> folders = ExtractFolderLinks(html, baseUri)
                    .Take(10)
                    .ToList();

                foreach (var (folderUrl, folderTitle) in folders)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        string folderHtml = await _client.GetStringAsync(folderUrl, ct).ConfigureAwait(false);
                        foreach (DocumentItem doc in ExtractDocumentsFromHtml(
                            folderHtml, folderUrl, course.FullName, folderTitle, localFilesByName, pluginFileOnly: true))
                        {
                            if (seenInCourse.Add(doc.DownloadUrl))
                            {
                                courseDocs.Add(doc);
                            }
                        }
                    }
                    catch
                    {
                        // Skip inaccessible individual folders
                    }
                }
            }
            catch
            {
                // Skip inaccessible individual courses
            }
            finally
            {
                gate.Release();
            }

            return new CourseScanResult(course, courseDocs, examCandidate);
        }

        private static IEnumerable<DocumentItem> ExtractDocumentsFromHtml(
            string html,
            Uri baseUri,
            string courseName,
            string? folderTitle,
            Dictionary<string, string> localFilesByName,
            bool pluginFileOnly = false)
        {
            Regex regex = pluginFileOnly ? PluginFileOnlyRegex : ResourceLinkRegex;
            foreach (Match match in regex.Matches(html))
            {
                string href = WebUtility.HtmlDecode(match.Groups[1].Value);
                if (!Uri.TryCreate(baseUri, href, out Uri? absolute))
                {
                    continue;
                }

                string urlStr = absolute.ToString();
                if (IgnoredUrlFragments.Any(f => urlStr.Contains(f, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                string rawExt = Path.GetExtension(absolute.AbsolutePath).ToLowerInvariant();
                if (IgnoredExtensions.Contains(rawExt))
                {
                    continue;
                }

                string rawTitle = HtmlParsingHelper.StripHtml(match.Groups[2].Value);
                rawTitle = Regex.Replace(rawTitle, @"\s+(Datei|File|PDF-Dokument|PDF)\s*$", "", RegexOptions.IgnoreCase).Trim();
                if (string.IsNullOrWhiteSpace(rawTitle))
                {
                    rawTitle = Uri.UnescapeDataString(Path.GetFileName(absolute.AbsolutePath));
                }

                if (string.IsNullOrWhiteSpace(rawTitle))
                {
                    continue;
                }

                string ext = string.IsNullOrWhiteSpace(rawExt) || rawExt == ".php" ? ".pdf" : rawExt;
                string displayTitle = string.IsNullOrWhiteSpace(folderTitle)
                    ? rawTitle
                    : $"{folderTitle} / {rawTitle}";
                string guessedFileName = rawTitle.EndsWith(ext, StringComparison.OrdinalIgnoreCase)
                    ? rawTitle
                    : $"{rawTitle}{ext}";

                string localPath = string.Empty;
                bool isDownloaded = false;
                if (localFilesByName.TryGetValue(SanitizeKey(guessedFileName), out string? cachedPath) ||
                    localFilesByName.TryGetValue(SanitizeKey(Path.GetFileName(Uri.UnescapeDataString(absolute.AbsolutePath))), out cachedPath))
                {
                    localPath = cachedPath;
                    isDownloaded = true;
                }

                yield return new DocumentItem
                {
                    Title = displayTitle,
                    FileName = guessedFileName,
                    Extension = ext,
                    CourseName = courseName,
                    FileSizeText = isDownloaded ? FormatSizeSafe(localPath) : "Online (ISIS)",
                    ModifiedText = isDownloaded ? "Lokal" : "Online",
                    DownloadUrl = urlStr,
                    LocalPath = localPath,
                    IsDownloaded = isDownloaded
                };
            }
        }

        private static List<(Uri Url, string Title)> ExtractFolderLinks(string html, Uri baseUri)
        {
            List<(Uri Url, string Title)> result = new();
            HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

            foreach (Match match in FolderLinkRegex.Matches(html))
            {
                string href = WebUtility.HtmlDecode(match.Groups[1].Value);
                if (!Uri.TryCreate(baseUri, href, out Uri? absolute))
                {
                    continue;
                }

                if (!seen.Add(absolute.ToString()))
                {
                    continue;
                }

                string title = HtmlParsingHelper.StripHtml(match.Groups[2].Value);
                title = Regex.Replace(title, @"\s+(Verzeichnis|Folder)\s*$", "", RegexOptions.IgnoreCase).Trim();
                result.Add((absolute, string.IsNullOrWhiteSpace(title) ? "Ordner" : title));
            }

            return result;
        }

        private static ExamItem BuildCourseExamCandidate(CourseItem course, string plainText, SemesterInfo currentSemester)
        {
            var reg = HtmlParsingHelper.ExtractDateNearKeywords(plainText, "Anmeldefrist", "Anmeldung bis", "Anmeldezeitraum");
            var first = HtmlParsingHelper.ExtractDateNearKeywords(plainText, "Ersttermin", "Prüfungstermin", "Klausurtermin", "Klausur", "Prüfung");
            var withdraw = HtmlParsingHelper.ExtractDateNearKeywords(plainText, "Abmeldefrist", "Abmeldung bis", "Rücktritt");
            var second = HtmlParsingHelper.ExtractDateNearKeywords(plainText, "Zweittermin", "Nachklausur", "Wiederholungsklausur", "2. Termin");

            string examType = HtmlParsingHelper.ContainsAny(plainText, "e-prüfung", "e-klausur") ? "E-Prüfung"
                : HtmlParsingHelper.ContainsAny(plainText, "mündlich") ? "Mündliche Prüfung"
                : "Klausur / Prüfung";

            return new ExamItem
            {
                Title = course.FullName,
                CourseName = course.FullName,
                ExamType = examType,
                ExamDate = first.Date,
                DateText = first.Text ?? "Kein Prüfungsdatum gefunden",
                RegistrationDeadlineText = reg.Text ?? "Keine Anmeldefrist gefunden",
                WithdrawDeadlineText = withdraw.Text ?? "Keine Abmeldefrist gefunden",
                SecondAttemptDateText = second.Text ?? "Kein Zweittermin gefunden",
                Status = "Noch nicht angemeldet",
                SemesterLabel = currentSemester.DisplayName,
                IsRegistered = false,
                EctsCredits = course.DetectedEcts,
                Url = course.CourseUrl,
                Source = "ISIS"
            };
        }

        private static string ExtractCourseSummary(string html)
        {
            Match m = Regex.Match(
                html,
                @"<div\b[^>]*class\s*=\s*""[^""']*summary[^""']*""[^>]*>(.*?)</div>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (!m.Success)
            {
                return string.Empty;
            }

            string text = HtmlParsingHelper.StripHtml(m.Groups[1].Value);
            return text.Length > 350 ? text[..350].Trim() + "…" : text;
        }

        private static Dictionary<string, string> IndexLocalDownloads(string? dir)
        {
            Dictionary<string, string> map = new(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            {
                return map;
            }

            try
            {
                foreach (string file in Directory.EnumerateFiles(dir))
                {
                    map[SanitizeKey(Path.GetFileName(file))] = file;
                }
            }
            catch
            {
                // Ignore directory errors
            }

            return map;
        }

        private static string SanitizeKey(string name)
        {
            char[] invalid = Path.GetInvalidFileNameChars();
            return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        }

        private static string FormatSizeSafe(string path)
        {
            try
            {
                long bytes = new FileInfo(path).Length;
                if (bytes < 1024) return $"{bytes} B";
                double kb = bytes / 1024.0;
                if (kb < 1024) return $"{kb:F0} KB";
                return $"{kb / 1024.0:F1} MB";
            }
            catch
            {
                return "Lokal";
            }
        }
    }
}

