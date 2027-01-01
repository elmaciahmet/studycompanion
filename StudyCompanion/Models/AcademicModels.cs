using System;

namespace StudyCompanion.Models
{
    public sealed class SemesterInfo
    {
        public bool IsWinter { get; set; }
        public int StartYear { get; set; }
        public string DisplayName { get; set; } = string.Empty;
        public string ShortCode { get; set; } = string.Empty;
        public DateTimeOffset StartDate { get; set; }
        public DateTimeOffset EndDate { get; set; }
        public DateTimeOffset ExamWindowStart { get; set; }
        public DateTimeOffset ExamWindowEnd { get; set; }
        public int? CurrentLectureWeek { get; set; }
        public DateTimeOffset? FirstLectureMonday { get; set; }
        public DateTimeOffset? LecturePeriodEnd { get; set; }
    }

    public sealed class CourseItem
    {
        public long Id { get; set; }
        public string ShortName { get; set; } = string.Empty;
        public string FullName { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public string CourseUrl { get; set; } = string.Empty;
        public int ProgressPercent { get; set; }
        public bool HasProgress { get; set; }
        public bool IsCurrentSemester { get; set; } = true;
        public string Source { get; set; } = "ISIS";
        public string SummaryText { get; set; } = string.Empty;
        public string ExamInfoSummary { get; set; } = string.Empty;
        public int? DetectedEcts { get; set; }
    }

    public sealed class TimetableEntry
    {
        public string Title { get; set; } = string.Empty;
        public string EventType { get; set; } = string.Empty;
        public string DayLabel { get; set; } = string.Empty;
        public DayOfWeek? DayOfWeek { get; set; }
        public int StartMinutes { get; set; }
        public int EndMinutes { get; set; }
        public string StartTimeText { get; set; } = string.Empty;
        public string EndTimeText { get; set; } = string.Empty;
        public DateTimeOffset? NextStart { get; set; }
        public DateTimeOffset? NextEnd { get; set; }
        public string Room { get; set; } = string.Empty;
        public string Lecturer { get; set; } = string.Empty;
        public string CourseUrl { get; set; } = string.Empty;
        public string ScriptPdfUrl { get; set; } = string.Empty;
        public string Source { get; set; } = "MOSES";
        public bool IsRecurringWeekly { get; set; } = true;
    }

    public sealed class AssignmentItem
    {
        public string Id { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string CourseName { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public DateTimeOffset? DueDate { get; set; }
        public string DueText { get; set; } = string.Empty;
        public string StatusText { get; set; } = string.Empty;
        public int ProgressPercent { get; set; }
        public string Url { get; set; } = string.Empty;
        public string ActionLabel { get; set; } = "Öffnen";
        public bool IsSubmitted { get; set; }
        public bool IsCompleted { get; set; }
        public bool IsOpen => !IsCompleted && !IsSubmitted;
    }

    public sealed class ExamItem
    {
        public string Title { get; set; } = string.Empty;
        public string CourseName { get; set; } = string.Empty;
        public string ExamType { get; set; } = "Klausur";
        public DateTimeOffset? ExamDate { get; set; }
        public string DateText { get; set; } = "Kein Prüfungsdatum gefunden";
        public string Status { get; set; } = string.Empty;
        public string Room { get; set; } = string.Empty;
        public string SemesterLabel { get; set; } = string.Empty;
        public string RegistrationDeadlineText { get; set; } = "Keine Anmeldefrist gefunden";
        public string WithdrawDeadlineText { get; set; } = "Keine Abmeldefrist gefunden";
        public string SecondAttemptDateText { get; set; } = "Kein Zweittermin gefunden";
        public bool IsRegistered { get; set; }
        public int? EctsCredits { get; set; }
        public string? Grade { get; set; }
        public bool IsPassed { get; set; }
        public string Url { get; set; } = string.Empty;
        public string Source { get; set; } = "MOSES";
    }

    public sealed class DocumentItem
    {
        public string Title { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public string Extension { get; set; } = ".pdf";
        public string CourseName { get; set; } = string.Empty;
        public string SectionName { get; set; } = "Allgemeines";
        public string FileSizeText { get; set; } = string.Empty;
        public string ModifiedText { get; set; } = string.Empty;
        public string DownloadUrl { get; set; } = string.Empty;
        public string LocalPath { get; set; } = string.Empty;
        public bool IsDownloaded { get; set; }
        public string? TextPreview { get; set; }
    }
}

