using System;
using System.Collections.Generic;
using StudyCompanion.Helpers;

namespace StudyCompanion.Models
{
    public sealed class TuDashboardData
    {
        public string DisplayName { get; set; } = string.Empty;
        public string Username { get; set; } = string.Empty;
        public string StudyProgram { get; set; } = string.Empty;
        public SemesterInfo CurrentSemester { get; set; } = SemesterHelper.GetCurrentSemester();
        public string Email { get; set; } = string.Empty;
        public List<CourseItem> Courses { get; set; } = new();
        public List<TimetableEntry> Timetable { get; set; } = new();
        public List<AssignmentItem> Assignments { get; set; } = new();
        public List<ExamItem> RegisteredExams { get; set; } = new();
        public List<ExamItem> UnregisteredCourseExams { get; set; } = new();
        public List<ExamItem> HistoricalPassedExams { get; set; } = new();
        public List<DocumentItem> Documents { get; set; } = new();
        public List<MailSummary> Mails { get; set; } = new();
        public int UnreadMailCount { get; set; }
        public EctsPlanData EctsPlan { get; set; } = new();
        public EctsSummary EctsSummary { get; set; } = new();
        public DateTimeOffset? LastSyncedAt { get; set; }
        public bool IsisConnected { get; set; }
        public bool MosesConnected { get; set; }
        public bool WebmailConnected { get; set; }
        public List<string> SyncWarnings { get; set; } = new();
    }
}

