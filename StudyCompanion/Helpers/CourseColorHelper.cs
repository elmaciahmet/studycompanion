using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using StudyCompanion.Models;

namespace StudyCompanion.Helpers
{
    public static class CourseColorHelper
    {
        private const int PaletteSize = 5;
        private static readonly Dictionary<string, int> _courseColors = new(StringComparer.OrdinalIgnoreCase);

        public static void RebuildMap(TuDashboardData? data)
        {
            _courseColors.Clear();
            if (data is null)
            {
                return;
            }

            List<string> orderedKeys = new();
            HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

            void AddKey(string? raw)
            {
                string key = HtmlParsingHelper.NormalizeTitleKey(raw);
                if (string.IsNullOrWhiteSpace(key))
                {
                    return;
                }

                if (seen.Add(key))
                {
                    orderedKeys.Add(key);
                }
            }

            foreach (CourseItem c in data.Courses.Where(c => c.IsCurrentSemester).OrderBy(c => c.FullName, StringComparer.CurrentCultureIgnoreCase))
            {
                AddKey(c.FullName);
            }

            foreach (TimetableEntry t in data.Timetable.OrderBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase))
            {
                AddKey(t.Title);
            }

            foreach (AssignmentItem a in data.Assignments.OrderBy(a => a.CourseName, StringComparer.CurrentCultureIgnoreCase))
            {
                AddKey(a.CourseName);
            }

            foreach (ExamItem e in data.RegisteredExams.Concat(data.UnregisteredCourseExams).OrderBy(e => e.Title, StringComparer.CurrentCultureIgnoreCase))
            {
                AddKey(e.CourseName);
            }

            foreach (DocumentItem d in data.Documents.OrderBy(d => d.CourseName, StringComparer.CurrentCultureIgnoreCase))
            {
                AddKey(d.CourseName);
            }

            // Sort canonical keys deterministically so colors never shuffle across syncs
            int idx = 0;
            foreach (string key in orderedKeys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
            {
                _courseColors[key] = idx % PaletteSize;
                idx++;
            }
        }

        public static int GetColorIndex(string? courseOrItemTitle, TuDashboardData? data = null)
        {
            if (data is not null && _courseColors.Count == 0)
            {
                RebuildMap(data);
            }

            string key = HtmlParsingHelper.NormalizeTitleKey(courseOrItemTitle);
            if (string.IsNullOrWhiteSpace(key))
            {
                return 0;
            }

            if (_courseColors.TryGetValue(key, out int exact))
            {
                return exact;
            }

            // Fuzzy match so e.g. MOSES "Analysis I (VL)" shares color with ISIS "WiSe 26/27 Analysis I"
            string? bestMatch = null;
            int bestLen = 0;
            foreach (string known in _courseColors.Keys)
            {
                if ((key.Contains(known, StringComparison.OrdinalIgnoreCase) ||
                     known.Contains(key, StringComparison.OrdinalIgnoreCase)) &&
                    known.Length >= 4 &&
                    known.Length > bestLen)
                {
                    bestMatch = known;
                    bestLen = known.Length;
                }
            }

            if (bestMatch is not null)
            {
                return _courseColors[bestMatch];
            }

            // Stable deterministic fallback hash
            int hash = 17;
            foreach (char ch in key)
            {
                hash = unchecked((hash * 31) + ch);
            }

            return Math.Abs(hash) % PaletteSize;
        }

        public static Border CreateCourseBar(int colorIndex, double height = double.NaN)
        {
            int idx = ((colorIndex % PaletteSize) + PaletteSize) % PaletteSize;
            Border bar = new()
            {
                Style = UiFactory.GetStyle($"CourseBar{idx}Style"),
                VerticalAlignment = double.IsNaN(height) ? VerticalAlignment.Stretch : VerticalAlignment.Center
            };
            if (!double.IsNaN(height))
            {
                bar.Height = height;
            }

            return bar;
        }

        public static Style? GetBandFlagStyle(int colorIndex, bool nachLinks)
        {
            int idx = ((colorIndex % PaletteSize) + PaletteSize) % PaletteSize;
            return UiFactory.GetStyle(nachLinks ? $"BandFlagRight{idx}Style" : $"BandFlagLeft{idx}Style");
        }

        public static Style? GetTimetableBlockStyle(int colorIndex)
        {
            int idx = ((colorIndex % PaletteSize) + PaletteSize) % PaletteSize;
            return UiFactory.GetStyle($"TimetableBlock{idx}Style");
        }
    }
}

