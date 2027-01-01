using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using StudyCompanion.Models;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.DataProtection;
using Windows.Storage.Streams;

namespace StudyCompanion.Services
{
    public sealed class CredentialStore
    {
        private const string ProtectionDescriptor = "LOCAL=user";

        private readonly string _credentialsPath;
        private readonly string _cookiesPath;
        private readonly string _assignmentProgressPath;
        private readonly string _ectsPlanPath;
        private readonly string _uiPrefsPath;

        public string AppDataDirectory { get; }
        public string DownloadsDirectory { get; }
        public string WebViewDataDirectory => Path.Combine(AppDataDirectory, "WebView2Data");

        public CredentialStore()
        {
            AppDataDirectory = ResolveAppDataDirectory();
            DownloadsDirectory = ResolveDownloadsDirectory();

            _credentialsPath = Path.Combine(AppDataDirectory, "credentials.dpapi");
            _cookiesPath = Path.Combine(AppDataDirectory, "session_cookies.dpapi");
            _assignmentProgressPath = Path.Combine(AppDataDirectory, "assignment_progress.json");
            _ectsPlanPath = Path.Combine(AppDataDirectory, "ects_plan.json");
            _uiPrefsPath = Path.Combine(AppDataDirectory, "ui_prefs.json");

            EnsureDirectoriesExist();
        }

        public void EnsureDirectoriesExist()
        {
            Directory.CreateDirectory(AppDataDirectory);
            Directory.CreateDirectory(DownloadsDirectory);
        }

        public async Task SaveCredentialsAsync(UserCredentials credentials)
        {
            ArgumentNullException.ThrowIfNull(credentials);
            EnsureDirectoriesExist();
            string json = JsonSerializer.Serialize(credentials, AppJsonContext.Default.UserCredentials);
            byte[] encrypted = await ProtectBytesAsync(Encoding.UTF8.GetBytes(json)).ConfigureAwait(false);
            await File.WriteAllBytesAsync(_credentialsPath, encrypted).ConfigureAwait(false);
        }

        public async Task<UserCredentials?> LoadCredentialsAsync()
        {
            if (!File.Exists(_credentialsPath))
            {
                return null;
            }

            try
            {
                byte[] encrypted = await File.ReadAllBytesAsync(_credentialsPath).ConfigureAwait(false);
                byte[] plain = await UnprotectBytesAsync(encrypted).ConfigureAwait(false);
                return JsonSerializer.Deserialize(Encoding.UTF8.GetString(plain), AppJsonContext.Default.UserCredentials);
            }
            catch
            {
                TryDeleteFile(_credentialsPath);
                return null;
            }
        }

        public async Task SaveCookiesAsync(IEnumerable<StoredCookie> cookies)
        {
            ArgumentNullException.ThrowIfNull(cookies);
            EnsureDirectoriesExist();
            string json = JsonSerializer.Serialize(cookies.ToList(), AppJsonContext.Default.ListStoredCookie);
            byte[] encrypted = await ProtectBytesAsync(Encoding.UTF8.GetBytes(json)).ConfigureAwait(false);
            await File.WriteAllBytesAsync(_cookiesPath, encrypted).ConfigureAwait(false);
        }

        public async Task<List<StoredCookie>> LoadCookiesAsync()
        {
            if (!File.Exists(_cookiesPath))
            {
                return new List<StoredCookie>();
            }

            try
            {
                byte[] encrypted = await File.ReadAllBytesAsync(_cookiesPath).ConfigureAwait(false);
                byte[] plain = await UnprotectBytesAsync(encrypted).ConfigureAwait(false);
                return JsonSerializer.Deserialize(Encoding.UTF8.GetString(plain), AppJsonContext.Default.ListStoredCookie)
                       ?? new List<StoredCookie>();
            }
            catch
            {
                TryDeleteFile(_cookiesPath);
                return new List<StoredCookie>();
            }
        }

        public async Task SaveAssignmentProgressAsync(string assignmentId, int percent)
        {
            if (string.IsNullOrWhiteSpace(assignmentId))
            {
                return;
            }

            Dictionary<string, int> map = await LoadAssignmentProgressAsync().ConfigureAwait(false);
            map[assignmentId] = Math.Clamp(percent, 0, 100);
            EnsureDirectoriesExist();
            await File.WriteAllTextAsync(
                _assignmentProgressPath,
                JsonSerializer.Serialize(map, AppJsonContext.Default.DictionaryStringInt32),
                Encoding.UTF8).ConfigureAwait(false);
        }

        public async Task<Dictionary<string, int>> LoadAssignmentProgressAsync()
        {
            if (!File.Exists(_assignmentProgressPath))
            {
                return new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            }

            try
            {
                string json = await File.ReadAllTextAsync(_assignmentProgressPath, Encoding.UTF8).ConfigureAwait(false);
                Dictionary<string, int>? parsed = JsonSerializer.Deserialize(json, AppJsonContext.Default.DictionaryStringInt32);
                return parsed is null
                    ? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, int>(parsed, StringComparer.OrdinalIgnoreCase);
            }
            catch
            {
                TryDeleteFile(_assignmentProgressPath);
                return new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            }
        }

        public async Task SaveEctsPlanAsync(EctsPlanData plan)
        {
            ArgumentNullException.ThrowIfNull(plan);
            EnsureDirectoriesExist();
            await File.WriteAllTextAsync(
                _ectsPlanPath,
                JsonSerializer.Serialize(plan, AppJsonContext.Default.EctsPlanData),
                Encoding.UTF8).ConfigureAwait(false);
        }

        public async Task<EctsPlanData> LoadEctsPlanAsync()
        {
            if (!File.Exists(_ectsPlanPath))
            {
                return new EctsPlanData();
            }

            try
            {
                string json = await File.ReadAllTextAsync(_ectsPlanPath, Encoding.UTF8).ConfigureAwait(false);
                return JsonSerializer.Deserialize(json, AppJsonContext.Default.EctsPlanData) ?? new EctsPlanData();
            }
            catch
            {
                TryDeleteFile(_ectsPlanPath);
                return new EctsPlanData();
            }
        }

        public UiPreferences LoadUiPreferencesSync()
        {
            if (!File.Exists(_uiPrefsPath))
            {
                return new UiPreferences();
            }

            try
            {
                string json = File.ReadAllText(_uiPrefsPath, Encoding.UTF8);
                return JsonSerializer.Deserialize(json, AppJsonContext.Default.UiPreferences) ?? new UiPreferences();
            }
            catch
            {
                TryDeleteFile(_uiPrefsPath);
                return new UiPreferences();
            }
        }

        public async Task SaveUiPreferencesAsync(UiPreferences prefs)
        {
            ArgumentNullException.ThrowIfNull(prefs);
            EnsureDirectoriesExist();
            await File.WriteAllTextAsync(
                _uiPrefsPath,
                JsonSerializer.Serialize(prefs, AppJsonContext.Default.UiPreferences),
                Encoding.UTF8).ConfigureAwait(false);
        }

        public Task ClearAllAsync()
        {
            TryDeleteFile(_credentialsPath);
            TryDeleteFile(_cookiesPath);
            return Task.CompletedTask;
        }

        private static string ResolveAppDataDirectory()
        {
            try
            {
                string? packagedPath = Windows.Storage.ApplicationData.Current.LocalFolder?.Path;
                if (!string.IsNullOrWhiteSpace(packagedPath))
                {
                    return packagedPath;
                }
            }
            catch
            {
                // Unpackaged mode — fall back to LocalApplicationData
            }

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "StudyCompanion");
        }

        private static string ResolveDownloadsDirectory()
        {
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(userProfile))
            {
                return Path.Combine(userProfile, "Downloads", "StudyCompanion");
            }

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "StudyCompanion",
                "Downloads");
        }

        private static async Task<byte[]> ProtectBytesAsync(byte[] plainBytes)
        {
            DataProtectionProvider provider = new(ProtectionDescriptor);
            IBuffer plainBuffer = CryptographicBuffer.CreateFromByteArray(plainBytes);
            IBuffer protectedBuffer = await provider.ProtectAsync(plainBuffer).AsTask().ConfigureAwait(false);
            CryptographicBuffer.CopyToByteArray(protectedBuffer, out byte[] protectedBytes);
            return protectedBytes;
        }

        private static async Task<byte[]> UnprotectBytesAsync(byte[] protectedBytes)
        {
            DataProtectionProvider provider = new();
            IBuffer protectedBuffer = CryptographicBuffer.CreateFromByteArray(protectedBytes);
            IBuffer plainBuffer = await provider.UnprotectAsync(protectedBuffer).AsTask().ConfigureAwait(false);
            CryptographicBuffer.CopyToByteArray(plainBuffer, out byte[] plainBytes);
            return plainBytes;
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // Ignore IO errors during cleanup
            }
        }
    }
}
