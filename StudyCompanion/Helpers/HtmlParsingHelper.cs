using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace StudyCompanion.Helpers
{
    public static class HtmlParsingHelper
    {
        private static readonly CultureInfo GermanCulture = CultureInfo.GetCultureInfo("de-DE");
        private static readonly Regex TagRegex = new(@"<[^>]+>", RegexOptions.Compiled);
        private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);
        private static readonly Regex FullDateRegex = new(@"\b(\d{1,2})\.(\d{1,2})\.(\d{4})\b", RegexOptions.Compiled);
        private static readonly Regex ShortDateRegex = new(@"\b(\d{1,2})\.(\d{1,2})\.(?!\d)", RegexOptions.Compiled);

        public static string StripHtml(string? input)
        {
            if (string.IsNullOrWhiteSpace(input))
            {
                return string.Empty;
            }

            string noTags = TagRegex.Replace(input, " ");
            return WhitespaceRegex.Replace(WebUtility.HtmlDecode(noTags), " ").Trim();
        }

        public static string? GetAttributeValue(string attrs, string attributeName)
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

        public static bool ContainsAny(string? source, params string[] terms)
        {
            if (string.IsNullOrEmpty(source))
            {
                return false;
            }

            return terms.Any(t => source.Contains(t, StringComparison.OrdinalIgnoreCase));
        }

        public static bool TryParseGermanDate(string? text, out DateTimeOffset date)
        {
            date = default;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            Match fullMatch = FullDateRegex.Match(text);
            if (fullMatch.Success)
            {
                string norm = $"{int.Parse(fullMatch.Groups[1].Value):D2}.{int.Parse(fullMatch.Groups[2].Value):D2}.{fullMatch.Groups[3].Value}";
                if (DateTime.TryParseExact(norm, "dd.MM.yyyy", GermanCulture, DateTimeStyles.None, out DateTime dt))
                {
                    date = new DateTimeOffset(dt, DateTimeOffset.Now.Offset);
                    return true;
                }
            }

            Match shortMatch = ShortDateRegex.Match(text);
            if (shortMatch.Success)
            {
                int day = int.Parse(shortMatch.Groups[1].Value);
                int month = int.Parse(shortMatch.Groups[2].Value);
                int year = DateTime.Now.Year;
                if (day is >= 1 and <= 31 && month is >= 1 and <= 12)
                {
                    try
                    {
                        DateTime dt = new(year, month, day);
                        if (dt < DateTime.Today.AddMonths(-6))
                        {
                            dt = dt.AddYears(1);
                        }

                        date = new DateTimeOffset(dt, DateTimeOffset.Now.Offset);
                        return true;
                    }
                    catch
                    {
                        return false;
                    }
                }
            }

            return false;
        }

        public static (DateTimeOffset? Date, string? Text) ExtractDateNearKeywords(string? text, params string[] keywords)
        {
            if (string.IsNullOrWhiteSpace(text) || keywords.Length == 0)
            {
                return (null, null);
            }

            foreach (string kw in keywords)
            {
                int idx = text.IndexOf(kw, StringComparison.OrdinalIgnoreCase);
                while (idx >= 0)
                {
                    int start = Math.Max(0, idx - 25);
                    int end = Math.Min(text.Length, idx + kw.Length + 80);
                    string window = text[start..end];

                    if (TryParseGermanDate(window, out DateTimeOffset parsed))
                    {
                        return (parsed, parsed.ToString("ddd, dd.MM.yyyy", GermanCulture));
                    }

                    idx = text.IndexOf(kw, idx + kw.Length, StringComparison.OrdinalIgnoreCase);
                }
            }

            return (null, null);
        }

        public static int? TryExtractEcts(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            Match m = Regex.Match(text, @"\b(\d{1,2})\s*(?:LP|ECTS|CP|Leistungspunkte)\b", RegexOptions.IgnoreCase);
            if (m.Success && int.TryParse(m.Groups[1].Value, out int lp) && lp is >= 1 and <= 30)
            {
                return lp;
            }

            return null;
        }

        public static string? TryExtractStudyProgram(string? text)
        {
            return StudyProgramDetector.NormalizeAndValidate(text);
        }

        public static string NormalizeTitleKey(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return string.Empty;
            }

            string s = text.ToLowerInvariant();
            s = Regex.Replace(s, @"\b(?:wise|ws|sose|ss|wintersemester|sommersemester)\s*\d{2,4}(?:/\d{2,4})?\b", " ");
            s = Regex.Replace(s, @"\b(?:vl|ue|tu|iv|klausur|prüfung|pruefung|modul|kurs)\b", " ");
            s = Regex.Replace(s, @"[^a-zäöüß0-9]+", " ").Trim();
            return s;
        }
    }
}

