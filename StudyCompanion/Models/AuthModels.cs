using System;

namespace StudyCompanion.Models
{
    public enum AuthMode
    {
        DirectShibboleth,
        WebViewShibboleth
    }

    public enum ExternalLinkMode
    {
        WebView,
        SystemBrowser
    }

    public enum PdfViewMode
    {
        Continuous,
        SinglePage
    }

    public sealed class UserCredentials
    {
        public string Username { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string DetectedStudyProgram { get; set; } = string.Empty;
        public bool RememberCredentials { get; set; } = true;
        public bool AutoSyncEnabled { get; set; } = true;
        public AuthMode PreferredAuthMode { get; set; } = AuthMode.DirectShibboleth;
        public string PreferredTheme { get; set; } = "Default";
        public string PreferredNavigationMode { get; set; } = "Left";
        public string PreferredLinkTarget { get; set; } = "WebView";
        public string PreferredPdfViewMode { get; set; } = "Continuous";
        public string MosesIcsUrl { get; set; } = string.Empty;

        public string GetEffectiveDisplayName()
        {
            if (!string.IsNullOrWhiteSpace(DisplayName))
            {
                return DisplayName.Trim();
            }

            if (!string.IsNullOrWhiteSpace(Username))
            {
                string trimmed = Username.Trim();
                int at = trimmed.IndexOf('@');
                return at > 0 ? trimmed[..at] : trimmed;
            }

            return "TU-Nutzer";
        }
    }

    public sealed class StoredCookie
    {
        public string Name { get; set; } = string.Empty;
        public string Value { get; set; } = string.Empty;
        public string Domain { get; set; } = string.Empty;
        public string Path { get; set; } = "/";
        public bool Secure { get; set; }
        public bool HttpOnly { get; set; }
        public DateTimeOffset? ExpiresUtc { get; set; }
    }

    public sealed class UiPreferences
    {
        public string Theme { get; set; } = "Default";
        public string NavigationMode { get; set; } = "Left";
        public string LinkTarget { get; set; } = "WebView";
        public string PdfViewMode { get; set; } = "Continuous";
    }

    public sealed class ShibbolethAuthResult
    {
        public bool Success { get; set; }
        public bool RequiresInteractiveLogin { get; set; }
        public bool InvalidCredentials { get; set; }
        public string Message { get; set; } = string.Empty;
        public Uri? FinalUri { get; set; }
    }
}

