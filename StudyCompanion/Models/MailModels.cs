using System;

namespace StudyCompanion.Models
{
    public sealed class MailSummary
    {
        public uint Uid { get; set; }
        public string Subject { get; set; } = string.Empty;
        public string From { get; set; } = string.Empty;
        public string To { get; set; } = string.Empty;
        public DateTimeOffset? Date { get; set; }
        public string DateText { get; set; } = string.Empty;
        public bool IsUnread { get; set; }
        public string Preview { get; set; } = string.Empty;
        public string FullBody { get; set; } = string.Empty;
        public bool HasFullBody { get; set; }
    }
}

