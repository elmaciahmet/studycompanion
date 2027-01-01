using System;
using System.Text.RegularExpressions;
using StudyCompanion.Models;

namespace StudyCompanion.Helpers
{
    public static class SemesterHelper
    {
        public static SemesterInfo GetCurrentSemester(DateTimeOffset? reference = null)
        {
            DateTimeOffset now = (reference ?? DateTimeOffset.Now).ToLocalTime();
            int year = now.Year;
            int month = now.Month;
            TimeSpan offset = now.Offset;

            if (month >= 4 && month <= 9)
            {
                return new SemesterInfo
                {
                    IsWinter = false,
                    StartYear = year,
                    DisplayName = $"Sommersemester {year}",
                    ShortCode = $"SoSe {year}",
                    StartDate = new DateTimeOffset(year, 4, 1, 0, 0, 0, offset),
                    EndDate = new DateTimeOffset(year, 9, 30, 23, 59, 59, offset),
                    ExamWindowStart = new DateTimeOffset(year, 4, 1, 0, 0, 0, offset),
                    ExamWindowEnd = new DateTimeOffset(year, 10, 31, 23, 59, 59, offset)
                };
            }

            int startYear = month >= 10 ? year : year - 1;
            int endYearShort = (startYear + 1) % 100;
            return new SemesterInfo
            {
                IsWinter = true,
                StartYear = startYear,
                DisplayName = $"Wintersemester {startYear}/{endYearShort:D2}",
                ShortCode = $"WiSe {startYear}/{endYearShort:D2}",
                StartDate = new DateTimeOffset(startYear, 10, 1, 0, 0, 0, offset),
                EndDate = new DateTimeOffset(startYear + 1, 3, 31, 23, 59, 59, offset),
                ExamWindowStart = new DateTimeOffset(startYear, 10, 1, 0, 0, 0, offset),
                ExamWindowEnd = new DateTimeOffset(startYear + 1, 4, 30, 23, 59, 59, offset)
            };
        }

        public static (bool IsWinter, int StartYear)? TryExtractSemesterTag(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            Match winter = Regex.Match(
                text,
                @"\b(?:WiSe|WS|Wintersemester)\s*(\d{2,4})(?:\s*[/\-]\s*\d{2,4})?\b",
                RegexOptions.IgnoreCase);
            if (winter.Success)
            {
                int year = NormalizeYear(winter.Groups[1].Value);
                return (true, year);
            }

            Match summer = Regex.Match(
                text,
                @"\b(?:SoSe|SS|Sommersemester)\s*(\d{2,4})\b",
                RegexOptions.IgnoreCase);
            if (summer.Success)
            {
                int year = NormalizeYear(summer.Groups[1].Value);
                return (false, year);
            }

            return null;
        }

        public static bool IsCurrentSemester(
            string? text,
            DateTimeOffset? date,
            SemesterInfo current,
            bool defaultIfUnknown)
        {
            var tag = TryExtractSemesterTag(text);
            if (tag.HasValue)
            {
                return tag.Value.IsWinter == current.IsWinter && tag.Value.StartYear == current.StartYear;
            }

            if (date.HasValue)
            {
                return date.Value >= current.ExamWindowStart && date.Value <= current.ExamWindowEnd;
            }

            return defaultIfUnknown;
        }

        public static int SuggestTargetEcts(string? studyProgram)
        {
            if (string.IsNullOrWhiteSpace(studyProgram))
            {
                return 180;
            }

            if (HtmlParsingHelper.ContainsAny(studyProgram, "M.Sc", "M.A.", "M.Ed", "Master"))
            {
                return 120;
            }

            return 180;
        }

        public static DateTimeOffset GetMonday(DateTimeOffset date)
        {
            DateTime local = date.ToLocalTime().Date;
            int diff = ((int)local.DayOfWeek + 6) % 7;
            return new DateTimeOffset(local.AddDays(-diff), date.ToLocalTime().Offset);
        }

        public static int? GetLectureWeekForDate(SemesterInfo semester, DateTimeOffset targetDate)
        {
            if (semester.FirstLectureMonday.HasValue)
            {
                DateTime targetMonday = GetMonday(targetDate).Date;
                DateTime startMonday = semester.FirstLectureMonday.Value.ToLocalTime().Date;
                if (semester.LecturePeriodEnd.HasValue && targetDate.ToLocalTime().Date > semester.LecturePeriodEnd.Value.ToLocalTime().Date)
                {
                    return null;
                }

                int week = (int)Math.Floor((targetMonday - startMonday).TotalDays / 7.0) + 1;
                return week is >= 1 and <= 20 ? week : null;
            }

            if (targetDate.ToLocalTime().Date == DateTime.Today && semester.CurrentLectureWeek is >= 1 and <= 20)
            {
                return semester.CurrentLectureWeek;
            }

            return null;
        }

        public static string FormatSemesterSubtitle(SemesterInfo semester, DateTimeOffset? forDate = null)
        {
            int? week = GetLectureWeekForDate(semester, forDate ?? DateTimeOffset.Now);
            return week.HasValue
                ? $"{semester.DisplayName}, Vorlesungswoche {week.Value}"
                : semester.DisplayName;
        }

        private static int NormalizeYear(string raw)
        {
            int parsed = int.Parse(raw);
            return parsed < 100 ? 2000 + parsed : parsed;
        }
    }
}

