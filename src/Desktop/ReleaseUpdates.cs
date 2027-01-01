using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using BetterUninstaller.Inventory;

namespace BetterUninstaller.Desktop;

internal static class ReleaseUpdates
{
    internal const string ReleasesUrl = "https://github.com/allusernamestakenexceptthis/GoMilkyWay-Uninstaller/releases";
    private const string LatestApiUrl = "https://api.github.com/repos/allusernamestakenexceptthis/GoMilkyWay-Uninstaller/releases/latest";
    private static readonly TimeSpan CheckInterval = TimeSpan.FromDays(1);
    private static readonly string CachePath = Path.Combine(AppStorage.DirectoryPath, "updates-v1.json");
    private static readonly string DismissedPath = Path.Combine(AppStorage.DirectoryPath, "update-dismissed.txt");
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(5),
        MaxResponseContentBufferSize = 512 * 1024
    };

    static ReleaseUpdates() => Client.DefaultRequestHeaders.UserAgent.ParseAdd("GoMilkyWay-Uninstaller");

    private sealed record CachedCheck(DateTimeOffset CheckedAt, string? Release);

    private sealed record GitHubRelease(
        [property: JsonPropertyName("tag_name")] string? Tag,
        [property: JsonPropertyName("draft")] bool Draft,
        [property: JsonPropertyName("prerelease")] bool Prerelease);

    internal static async Task<Version?> FindAvailableAsync()
    {
        var cached = ReadCache();
        var now = DateTimeOffset.UtcNow;
        if (cached is null || cached.CheckedAt > now || now - cached.CheckedAt >= CheckInterval)
        {
            string? release = cached?.Release;
            try
            {
                using var response = await Client.GetAsync(LatestApiUrl);
                if (response.StatusCode == HttpStatusCode.NotFound)
                    release = null;
                else if (response.IsSuccessStatusCode)
                {
                    var latest = await response.Content.ReadFromJsonAsync<GitHubRelease>();
                    release = latest is { Draft: false, Prerelease: false } && latest.Tag?.StartsWith('v') == true
                        ? latest.Tag[1..] : null;
                }
            }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException)
            {
                // Keep the last result when GitHub is temporarily unavailable.
            }

            cached = new CachedCheck(now, release);
            Save(CachePath, JsonSerializer.Serialize(cached));
        }

        var installed = typeof(ReleaseUpdates).Assembly.GetName().Version;
        if (installed is null || !Version.TryParse(cached.Release, out var available) ||
            available.Build < 0 || available.Revision >= 0)
            return null;

        var installedRelease = new Version(installed.Major, installed.Minor, installed.Build);
        return available > installedRelease && (!Version.TryParse(Read(DismissedPath), out var dismissed) ||
            available > dismissed) ? available : null;
    }

    internal static void Dismiss(Version version) => Save(DismissedPath, version.ToString());

    private static CachedCheck? ReadCache()
    {
        try
        {
            string? cached = Read(CachePath);
            return cached is null ? null : JsonSerializer.Deserialize<CachedCheck>(cached);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Read(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception error) when (IsStorageError(error))
        {
            return null;
        }
    }

    private static void Save(string path, string content)
    {
        string temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(AppStorage.DirectoryPath);
            File.WriteAllText(temporary, content);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception error) when (IsStorageError(error))
        {
            try { File.Delete(temporary); }
            catch (Exception cleanupError) when (IsStorageError(cleanupError)) { }
        }
    }

    private static bool IsStorageError(Exception error) =>
        error is IOException or UnauthorizedAccessException or System.Security.SecurityException;
}
