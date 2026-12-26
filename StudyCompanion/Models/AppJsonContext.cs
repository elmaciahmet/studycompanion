using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace StudyCompanion.Models
{
    internal sealed class MoodleAjaxRequest<TArgs>
    {
        [JsonPropertyName("index")]
        public int Index { get; set; }

        [JsonPropertyName("methodname")]
        public string MethodName { get; set; } = string.Empty;

        [JsonPropertyName("args")]
        public TArgs Args { get; set; } = default!;
    }

    internal sealed class EnrolledCoursesArgs
    {
        [JsonPropertyName("offset")]
        public int Offset { get; set; }

        [JsonPropertyName("limit")]
        public int Limit { get; set; }

        [JsonPropertyName("classification")]
        public string Classification { get; set; } = string.Empty;

        [JsonPropertyName("sort")]
        public string Sort { get; set; } = "fullname";

        [JsonPropertyName("customfieldname")]
        public string CustomFieldName { get; set; } = string.Empty;

        [JsonPropertyName("customfieldvalue")]
        public string CustomFieldValue { get; set; } = string.Empty;
    }

    internal sealed class ActionEventsArgs
    {
        [JsonPropertyName("limitnum")]
        public int LimitNum { get; set; }

        [JsonPropertyName("timesortfrom")]
        public long TimeSortFrom { get; set; }

        [JsonPropertyName("timesortto")]
        public long TimeSortTo { get; set; }

        [JsonPropertyName("limittononsuspendedevents")]
        public bool LimitToNonSuspendedEvents { get; set; }
    }

    internal sealed class UpcomingViewArgs
    {
        [JsonPropertyName("courseid")]
        public int CourseId { get; set; }

        [JsonPropertyName("categoryid")]
        public int CategoryId { get; set; }
    }

    [JsonSourceGenerationOptions(WriteIndented = true, PropertyNameCaseInsensitive = true)]
    [JsonSerializable(typeof(UserCredentials))]
    [JsonSerializable(typeof(List<StoredCookie>))]
    [JsonSerializable(typeof(Dictionary<string, int>))]
    [JsonSerializable(typeof(EctsPlanData))]
    [JsonSerializable(typeof(UiPreferences))]
    [JsonSerializable(typeof(MoodleAjaxRequest<EnrolledCoursesArgs>[]))]
    [JsonSerializable(typeof(MoodleAjaxRequest<ActionEventsArgs>[]))]
    [JsonSerializable(typeof(MoodleAjaxRequest<UpcomingViewArgs>[]))]
    internal sealed partial class AppJsonContext : JsonSerializerContext
    {
    }
}

