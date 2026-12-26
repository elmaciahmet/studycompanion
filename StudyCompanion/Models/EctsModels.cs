using System.Collections.Generic;

namespace StudyCompanion.Models
{
    public enum EctsModuleStatus
    {
        Passed,
        InProgress,
        Planned
    }

    public sealed class EctsModuleItem
    {
        public string Id { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public int Credits { get; set; } = 6;
        public EctsModuleStatus Status { get; set; } = EctsModuleStatus.Planned;
        public double? Grade { get; set; }
        public string SemesterLabel { get; set; } = string.Empty;
        public string Source { get; set; } = "Manuell";
        public bool IsUserEdited { get; set; }
    }

    public sealed class EctsPlanData
    {
        public int TargetCredits { get; set; } = 180;
        public bool TargetCreditsUserSet { get; set; }
        public int CreditsPerSemester { get; set; } = 30;
        public List<EctsModuleItem> Modules { get; set; } = new();
    }

    public sealed class EctsSummary
    {
        public int TargetCredits { get; set; }
        public int EarnedCredits { get; set; }
        public int InProgressCredits { get; set; }
        public int PlannedCredits { get; set; }
        public int RemainingCredits { get; set; }
        public int RemainingAfterCurrentSemester { get; set; }
        public double ProgressPercent { get; set; }
        public double ProjectedPercent { get; set; }
        public double? WeightedAverageGrade { get; set; }
        public int EstimatedRemainingSemesters { get; set; }
    }
}

