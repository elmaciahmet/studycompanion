using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using StudyCompanion.Models;

namespace StudyCompanion.Helpers
{
    public static class StudyProgramDetector
    {
        private static readonly string[] KnownPrograms =
        {
            "Computational Engineering Science",
            "Geodesy and Geoinformation Science",
            "Information Systems Management",
            "Soziologie technikwissenschaftlicher Richtung",
            "Naturwissenschaften in der Informationsgesellschaft",
            "Physikalische Ingenieurwissenschaft",
            "Prozess-, Energie- und Umwelttechnik",
            "Stadt- und Regionalplanung",
            "Energie- und Prozesstechnik",
            "Luft- und Raumfahrttechnik",
            "Ökologie und Umweltplanung",
            "Nachhaltige Energiesysteme",
            "Wirtschaftsingenieurwesen",
            "Nachhaltiges Management",
            "Wirtschaftsmathematik",
            "Wirtschaftsinformatik",
            "Technische Informatik",
            "Lebensmitteltechnologie",
            "Werkstoffwissenschaften",
            "Umweltingenieurwesen",
            "Scientific Computing",
            "Industrial Engineering",
            "Computer Engineering",
            "Bauingenieurwesen",
            "Automotive Systems",
            "Medieninformatik",
            "Technomathematik",
            "Kultur und Technik",
            "Computer Science",
            "Biotechnologie",
            "Elektrotechnik",
            "Geotechnologie",
            "Verkehrswesen",
            "Maschinenbau",
            "Urban Design",
            "Data Science",
            "Architektur",
            "Informatik",
            "Mathematik",
            "Chemie",
            "Physik"
        };

        private static readonly string[] Stopwords =
        {
            "wählen", "waehlen", "anzeigen", "übersicht", "uebersicht", "anmeldung",
            "datum", "prüfung", "pruefung", "bitte", "hier", "suchen", "alle",
            "verzeichnis", "kontakt", "impressum", "datenschutz", "hilfe", "login",
            "moses", "isis", "konto", "studierende", "semester", "modul", "kurs",
            "beschreibung", "suche", "filter", "einstellung", "abmelden", "logout",
            "willkommen", "startseite", "zurück", "weiter", "keine", "kein"
        };

        private static readonly Regex[] StructuredPatterns =
        {
            new(@"<th\b[^>]*>[^<]*(?:Studiengang|Studienfach)[^<]*</th>\s*<td\b[^>]*>(.*?)</td>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled),
            new(@"<td\b[^>]*>[^<]*(?:Studiengang|Studienfach)[^<]*</td>\s*<td\b[^>]*>(.*?)</td>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled),
            new(@"<dt\b[^>]*>[^<]*(?:Studiengang|Studienfach)[^<]*</dt>\s*<dd\b[^>]*>(.*?)</dd>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled),
            new(@"<select\b[^>]*(?:name|id)\s*=\s*[""'][^""']*(?:studiengang|studienfach)[^""']*[""'][^>]*>.*?<option\b[^>]*selected[^>]*>(.*?)</option>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled),
            new(@"<label\b[^>]*>[^<]*(?:Studiengang|Studienfach)[^<]*</label>\s*(?:<span\b[^>]*>|<div\b[^>]*>|<p\b[^>]*>)(.*?)</(?:span|div|p)>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled),
            new(@"<label\b[^>]*>[^<]*(?:Studiengang|Studienfach)[^<]*</label>\s*<input\b[^>]*value\s*=\s*[""']([^""']+)[""']",
                RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled)
        };

        public static string? ExtractFromHtml(string? html)
        {
            if (string.IsNullOrWhiteSpace(html))
            {
                return null;
            }

            foreach (Regex pattern in StructuredPatterns)
            {
                MatchCollection matches = pattern.Matches(html);
                foreach (Match m in matches)
                {
                    string raw = HtmlParsingHelper.StripHtml(m.Groups[1].Value);
                    string? validated = NormalizeAndValidate(raw);
                    if (validated is not null)
                    {
                        return validated;
                    }
                }
            }

            return null;
        }

        public static string? NormalizeAndValidate(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            string cleaned = Regex.Replace(raw, @"\s+", " ")
                .Trim(' ', ':', '-', '–', '•', ',', ';', '|', '(', ')');

            if (cleaned.Length < 4 || cleaned.Length > 75)
            {
                return null;
            }

            if (Regex.IsMatch(cleaned, @"[\r\n<>{}\[\]=/\\]"))
            {
                return null;
            }

            string[] words = cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0 || words.Length > 6)
            {
                return null;
            }

            if (Stopwords.Any(sw => Regex.IsMatch(cleaned, $@"\b{Regex.Escape(sw)}\b", RegexOptions.IgnoreCase)))
            {
                return null;
            }

            // Normalize degree suffix spacing
            string? degree = ExtractDegreeSuffix(cleaned);

            // First try matching a known TU Berlin study program deterministically
            string? known = MatchKnownProgram(cleaned);
            if (known is not null)
            {
                return degree is not null ? $"{known} {degree}" : known;
            }

            // Otherwise only accept if it carries an explicit degree suffix and starts uppercase
            if (degree is not null && char.IsUpper(cleaned[0]) && words.Length >= 2)
            {
                string withoutDegree = Regex.Replace(
                    cleaned,
                    @"\s*\(?\s*(?:B\.?\s*Sc\.?|M\.?\s*Sc\.?|B\.?\s*A\.?|M\.?\s*A\.?|B\.?\s*Ed\.?|M\.?\s*Ed\.?|Bachelor|Master)\s*\)?\s*$",
                    "",
                    RegexOptions.IgnoreCase).Trim();
                if (withoutDegree.Length >= 4)
                {
                    return $"{withoutDegree} {degree}";
                }
            }

            return null;
        }

        public static string? MatchKnownProgram(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            // KnownPrograms is ordered longest-first so e.g. "Technische Informatik" beats "Informatik"
            foreach (string program in KnownPrograms)
            {
                if (Regex.IsMatch(text, $@"(?<![A-Za-zÄÖÜäöüß]){Regex.Escape(program)}(?![A-Za-zÄÖÜäöüß])", RegexOptions.IgnoreCase))
                {
                    return program;
                }
            }

            return null;
        }

        public static string? DetectFromCourses(IEnumerable<CourseItem> courses)
        {
            Dictionary<string, int> counts = new(StringComparer.OrdinalIgnoreCase);

            foreach (CourseItem course in courses)
            {
                string haystack = $"{course.Category} {course.FullName}";
                string? matched = MatchKnownProgram(haystack);
                if (matched is null)
                {
                    continue;
                }

                counts[matched] = counts.TryGetValue(matched, out int c) ? c + 1 : 1;
            }

            if (counts.Count == 0)
            {
                return null;
            }

            return counts
                .OrderByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .First()
                .Key;
        }

        private static string? ExtractDegreeSuffix(string text)
        {
            if (Regex.IsMatch(text, @"\bB\.?\s*Sc\.?\b|\bBachelor(?:\s+of\s+Science)?\b", RegexOptions.IgnoreCase))
                return "B.Sc.";
            if (Regex.IsMatch(text, @"\bM\.?\s*Sc\.?\b|\bMaster(?:\s+of\s+Science)?\b", RegexOptions.IgnoreCase))
                return "M.Sc.";
            if (Regex.IsMatch(text, @"\bB\.?\s*A\.?\b|\bBachelor\s+of\s+Arts\b", RegexOptions.IgnoreCase))
                return "B.A.";
            if (Regex.IsMatch(text, @"\bM\.?\s*A\.?\b|\bMaster\s+of\s+Arts\b", RegexOptions.IgnoreCase))
                return "M.A.";
            if (Regex.IsMatch(text, @"\bB\.?\s*Ed\.?\b|\bBachelor\s+of\s+Education\b", RegexOptions.IgnoreCase))
                return "B.Ed.";
            if (Regex.IsMatch(text, @"\bM\.?\s*Ed\.?\b|\bMaster\s+of\s+Education\b", RegexOptions.IgnoreCase))
                return "M.Ed.";
            return null;
        }
    }
}

