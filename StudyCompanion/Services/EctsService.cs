using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using StudyCompanion.Helpers;
using StudyCompanion.Models;

namespace StudyCompanion.Services
{
    public sealed class EctsService
    {
        private readonly CredentialStore _store;

        public EctsService(CredentialStore store)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
        }

        public async Task<(EctsPlanData Plan, EctsSummary Summary)> BuildEctsStateAsync(
            string? detectedStudyProgram,
            SemesterInfo currentSemester,
            List<ExamItem> historicalPassed,
            List<ExamItem> currentRegistered,
            List<CourseItem> currentCourses)
        {
            EctsPlanData plan = await _store.LoadEctsPlanAsync().ConfigureAwait(false);
            if (!plan.TargetCreditsUserSet)
            {
                plan.TargetCredits = SemesterHelper.SuggestTargetEcts(detectedStudyProgram);
            }

            Dictionary<string, EctsModuleItem> byKey = plan.Modules
                .GroupBy(m => HtmlParsingHelper.NormalizeTitleKey(m.Title))
                .Where(g => !string.IsNullOrWhiteSpace(g.Key))
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            // Auto-merge passed MOSES exams
            foreach (ExamItem exam in historicalPassed)
            {
                string key = HtmlParsingHelper.NormalizeTitleKey(exam.Title);
                if (string.IsNullOrWhiteSpace(key)) continue;

                double? grade = ParseGrade(exam.Grade);
                if (byKey.TryGetValue(key, out EctsModuleItem? existing))
                {
                    if (!existing.IsUserEdited)
                    {
                        existing.Status = EctsModuleStatus.Passed;
                        existing.Grade = grade ?? existing.Grade;
                        if (exam.EctsCredits.HasValue) existing.Credits = exam.EctsCredits.Value;
                    }
                    continue;
                }

                EctsModuleItem item = new()
                {
                    Id = $"moses_{Guid.NewGuid():N}",
                    Title = exam.Title,
                    Credits = exam.EctsCredits ?? 6,
                    Status = EctsModuleStatus.Passed,
                    Grade = grade,
                    SemesterLabel = exam.SemesterLabel,
                    Source = "MOSES"
                };
                plan.Modules.Add(item);
                byKey[key] = item;
            }

            // Auto-merge current-semester registered exams
            foreach (ExamItem exam in currentRegistered)
            {
                string key = HtmlParsingHelper.NormalizeTitleKey(exam.Title);
                if (string.IsNullOrWhiteSpace(key) || byKey.ContainsKey(key)) continue;

                EctsModuleItem item = new()
                {
                    Id = $"exam_{Guid.NewGuid():N}",
                    Title = exam.Title,
                    Credits = exam.EctsCredits ?? 6,
                    Status = EctsModuleStatus.InProgress,
                    SemesterLabel = currentSemester.ShortCode,
                    Source = "MOSES"
                };
                plan.Modules.Add(item);
                byKey[key] = item;
            }

            // Auto-merge current-semester ISIS courses
            foreach (CourseItem course in currentCourses.Where(c => c.IsCurrentSemester))
            {
                string key = HtmlParsingHelper.NormalizeTitleKey(course.FullName);
                if (string.IsNullOrWhiteSpace(key) || byKey.ContainsKey(key)) continue;

                EctsModuleItem item = new()
                {
                    Id = $"isis_{course.Id}",
                    Title = course.FullName,
                    Credits = course.DetectedEcts ?? 6,
                    Status = EctsModuleStatus.InProgress,
                    SemesterLabel = currentSemester.ShortCode,
                    Source = "ISIS"
                };
                plan.Modules.Add(item);
                byKey[key] = item;
            }

            await _store.SaveEctsPlanAsync(plan).ConfigureAwait(false);
            return (plan, ComputeSummary(plan));
        }

        public static EctsSummary ComputeSummary(EctsPlanData plan)
        {
            int target = Math.Max(1, plan.TargetCredits);
            int earned = plan.Modules.Where(m => m.Status == EctsModuleStatus.Passed).Sum(m => m.Credits);
            int inProgress = plan.Modules.Where(m => m.Status == EctsModuleStatus.InProgress).Sum(m => m.Credits);
            int planned = plan.Modules.Where(m => m.Status == EctsModuleStatus.Planned).Sum(m => m.Credits);

            int remaining = Math.Max(0, target - earned);
            int remainingAfterCurrent = Math.Max(0, target - earned - inProgress);
            int perSem = Math.Max(1, plan.CreditsPerSemester);
            int estimatedSem = remainingAfterCurrent == 0 ? 0 : (int)Math.Ceiling(remainingAfterCurrent / (double)perSem);

            var graded = plan.Modules
                .Where(m => m.Status == EctsModuleStatus.Passed && m.Grade.HasValue && m.Grade.Value >= 1.0 && m.Grade.Value <= 4.0)
                .ToList();
            double? weightedAvg = null;
            if (graded.Count > 0)
            {
                int weightSum = graded.Sum(m => Math.Max(1, m.Credits));
                weightedAvg = graded.Sum(m => m.Grade!.Value * Math.Max(1, m.Credits)) / weightSum;
            }

            return new EctsSummary
            {
                TargetCredits = target,
                EarnedCredits = earned,
                InProgressCredits = inProgress,
                PlannedCredits = planned,
                RemainingCredits = remaining,
                RemainingAfterCurrentSemester = remainingAfterCurrent,
                ProgressPercent = Math.Clamp(earned * 100.0 / target, 0, 100),
                ProjectedPercent = Math.Clamp((earned + inProgress) * 100.0 / target, 0, 100),
                WeightedAverageGrade = weightedAvg,
                EstimatedRemainingSemesters = estimatedSem
            };
        }

        public async Task<EctsSummary> AddModuleAsync(EctsPlanData plan, EctsModuleItem module)
        {
            module.Id = string.IsNullOrWhiteSpace(module.Id) ? $"manual_{Guid.NewGuid():N}" : module.Id;
            module.IsUserEdited = true;
            plan.Modules.Add(module);
            await _store.SaveEctsPlanAsync(plan).ConfigureAwait(false);
            return ComputeSummary(plan);
        }

        public async Task<EctsSummary> UpdateModuleStatusAsync(EctsPlanData plan, string id, EctsModuleStatus status)
        {
            EctsModuleItem? module = plan.Modules.FirstOrDefault(m => m.Id == id);
            if (module is not null)
            {
                module.Status = status;
                module.IsUserEdited = true;
                await _store.SaveEctsPlanAsync(plan).ConfigureAwait(false);
            }
            return ComputeSummary(plan);
        }

        public async Task<EctsSummary> RemoveModuleAsync(EctsPlanData plan, string id)
        {
            plan.Modules.RemoveAll(m => m.Id == id);
            await _store.SaveEctsPlanAsync(plan).ConfigureAwait(false);
            return ComputeSummary(plan);
        }

        public async Task<EctsSummary> SetTargetCreditsAsync(EctsPlanData plan, int targetCredits)
        {
            plan.TargetCredits = Math.Clamp(targetCredits, 30, 360);
            plan.TargetCreditsUserSet = true;
            await _store.SaveEctsPlanAsync(plan).ConfigureAwait(false);
            return ComputeSummary(plan);
        }

        private static double? ParseGrade(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            return double.TryParse(raw.Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out double val)
                ? val
                : null;
        }
    }
}

