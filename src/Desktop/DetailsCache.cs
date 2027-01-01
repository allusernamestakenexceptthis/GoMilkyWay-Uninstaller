using System.IO;
using System.Text.Json;
using BetterUninstaller.Inventory;

namespace BetterUninstaller.Desktop;

internal sealed class DetailsCache
{
    private static readonly string CachePath = Path.Combine(AppStorage.DirectoryPath, "details-v1.json");

    private readonly Dictionary<string, Estimate> estimates;

    private DetailsCache(Dictionary<string, Estimate> estimates) => this.estimates = estimates;

    public static Task<DetailsCache?> LoadAsync() => Task.Run<DetailsCache?>(() =>
    {
        try
        {
            using var file = File.Open(CachePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var estimates = JsonSerializer.Deserialize<Dictionary<string, Estimate>>(file);
            return estimates is null ? null : new DetailsCache(estimates);
        }
        catch (Exception error) when (IsCacheError(error))
        {
            return null;
        }
    });

    public static DetailsCache FromScan(IEnumerable<InstalledApp> apps)
    {
        var estimates = new Dictionary<string, Estimate>(StringComparer.Ordinal);
        foreach (var app in apps)
        {
            long? folderSize = app.SizeFromFiles ? app.SizeBytes : null;
            if (app.InferredDrive is not null || folderSize is not null)
                estimates[app.Id] = new(app.Name, app.Version, app.InstallPath, app.InferredDrive, folderSize);
        }

        return new(estimates);
    }

    public InstalledApp[] Apply(IEnumerable<InstalledApp> apps) => apps.Select(Apply).ToArray();

    private InstalledApp Apply(InstalledApp app)
    {
        if (!estimates.TryGetValue(app.Id, out Estimate? saved) || saved is null ||
            saved.Name != app.Name || saved.Version != app.Version ||
            !string.Equals(saved.InstallPath, app.InstallPath, StringComparison.OrdinalIgnoreCase))
            return app;

        string? drive = saved.Drive;
        bool hasDrive = app.Drive == InstalledApp.UnknownDrive &&
            drive is { Length: 2 } && char.IsAsciiLetterUpper(drive[0]) && drive[1] == ':';
        bool hasSize = app.SizeBytes is null && saved.FolderSize is >= 0;

        return hasDrive || hasSize
            ? app with
            {
                InferredDrive = hasDrive ? drive : app.InferredDrive,
                SizeBytes = hasSize ? saved.FolderSize : app.SizeBytes,
                SizeFromFiles = hasSize || app.SizeFromFiles
            }
            : app;
    }

    public Task<bool> SaveAsync() => Task.Run(() =>
    {
        string temporaryPath = $"{CachePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
            using (var file = File.Create(temporaryPath))
                JsonSerializer.Serialize(file, estimates);

            // Replace the previous cache only after the new file has been fully written.
            File.Move(temporaryPath, CachePath, overwrite: true);
            return true;
        }
        catch (Exception error) when (IsCacheError(error))
        {
            try
            {
                File.Delete(temporaryPath);
            }
            catch (Exception cleanupError) when (IsCacheError(cleanupError))
            {
                // A failed write must not affect the inventory or the previous cache.
            }

            return false;
        }
    });

    private static bool IsCacheError(Exception error) =>
        error is IOException or UnauthorizedAccessException or JsonException or System.Security.SecurityException;

    private sealed record Estimate(string Name, string Version, string? InstallPath, string? Drive, long? FolderSize);
}
