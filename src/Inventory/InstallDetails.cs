using System.Diagnostics;
using System.IO.Enumeration;
using Microsoft.Win32;

namespace BetterUninstaller.Inventory;

public sealed record DetailsProgress(int Checked, InstalledApp[]? Drives = null);

public static class InstallDetails
{
    public static Task<InstalledApp[]> FindMissingAsync(
        IReadOnlyList<InstalledApp> apps, IProgress<DetailsProgress>? progress, CancellationToken cancellationToken) =>
        Task.Run(() => FindMissing(apps, progress, cancellationToken));

    private static InstalledApp[] FindMissing(
        IReadOnlyList<InstalledApp> apps, IProgress<DetailsProgress>? progress, CancellationToken cancellationToken)
    {
        var paths = apps.Select(app => NormalizeDrivePath(app.InstallPath)).ToArray();
        var sharedFolders = FindSharedFolders(paths);
        string? windows = NormalizeDrivePath(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        string? packageCache = NormalizeDrivePath(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Package Cache"));
        var driveTypes = new Dictionary<string, DriveType>(StringComparer.OrdinalIgnoreCase);
        var results = apps.ToArray();
        var updateTimer = Stopwatch.StartNew();

        for (int i = 0; i < apps.Count; i++)
        {
            if (cancellationToken.IsCancellationRequested)
                return results;

            InstalledApp app = results[i];
            if (app.Drive == InstalledApp.UnknownDrive && app.DesktopKey is { } key)
            {
                if (FindIconDrive(key, windows, packageCache, driveTypes) is { } drive)
                    results[i] = app with { InferredDrive = drive };
            }
        }

        // Publish the drive results before the slower folder scan.
        progress?.Report(new DetailsProgress(0, (InstalledApp[])results.Clone()));
        for (int i = 0; i < apps.Count; i++)
        {
            if (cancellationToken.IsCancellationRequested)
                break;

            InstalledApp app = results[i];
            if (app.SizeBytes is null && paths[i] is { } folder && !sharedFolders.Contains(folder) &&
                (app.Source == AppSource.Packaged || !IsInFolder(folder, windows)) &&
                !IsInFolder(folder, packageCache) && IsLocalPath(folder, driveTypes))
            {
                if (MeasureFolder(folder, cancellationToken) is long size)
                    results[i] = app with { SizeBytes = size, SizeFromFiles = true };
            }

            if (updateTimer.ElapsedMilliseconds >= 200)
            {
                progress?.Report(new DetailsProgress(i + 1));
                updateTimer.Restart();
            }
        }

        return results;
    }

    private static string? FindIconDrive(
        DesktopAppKey key, string? windows, string? packageCache, Dictionary<string, DriveType> driveTypes)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(key.Hive, key.View);
            using var entry = root.OpenSubKey($@"{InventoryReader.UninstallPath}\{key.Name}");
            if (entry is null)
                return null;

            string? path = NormalizeDrivePath(InventoryReader.ReadIconPath(entry));
            if (path is null || IsInFolder(path, windows) || IsInFolder(path, packageCache) ||
                !IsLocalPath(path, driveTypes) || !IsOrdinaryPath(path, expectDirectory: false))
                return null;

            return InstalledApp.GetDriveLetter(path);
        }
        catch (Exception error) when (IsPathError(error))
        {
            return null;
        }
    }

    private static HashSet<string> FindSharedFolders(IEnumerable<string?> paths)
    {
        var registered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var shared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string? path in paths)
        {
            if (path is not null && !registered.Add(path))
                shared.Add(path);
        }

        // A folder containing another app's registered install path cannot be attributed to one app.
        foreach (string path in registered)
        {
            for (string? parent = Path.GetDirectoryName(path); parent is not null; parent = Path.GetDirectoryName(parent))
                shared.Add(parent);
        }

        Environment.SpecialFolder[] commonFolders =
        [
            Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonProgramFiles,
            Environment.SpecialFolder.CommonProgramFilesX86, Environment.SpecialFolder.CommonApplicationData,
            Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.DesktopDirectory,
            Environment.SpecialFolder.MyDocuments
        ];
        foreach (var folder in commonFolders)
        {
            if (NormalizeDrivePath(Environment.GetFolderPath(folder)) is { } path)
                shared.Add(path);
        }

        return shared;
    }

    private static string? NormalizeDrivePath(string? path)
    {
        if (InstalledApp.GetDriveLetter(path) is null)
            return null;

        try
        {
            string fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path!));
            return fullPath.Length > 3 ? fullPath : null;
        }
        catch (Exception error) when (IsPathError(error))
        {
            return null;
        }
    }

    private static bool IsLocalPath(string path, Dictionary<string, DriveType> driveTypes)
    {
        string drive = path[..3];
        if (!driveTypes.TryGetValue(drive, out DriveType type))
        {
            try
            {
                type = new DriveInfo(drive).DriveType;
            }
            catch (Exception error) when (IsPathError(error))
            {
                type = DriveType.Unknown;
            }

            driveTypes.Add(drive, type);
        }

        return type is DriveType.Fixed or DriveType.Removable or DriveType.Ram;
    }

    private static bool IsInFolder(string path, string? folder) =>
        folder is not null && (path.Equals(folder, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

    private static bool IsOrdinaryPath(string path, bool expectDirectory)
    {
        FileAttributes attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.ReparsePoint) ||
            attributes.HasFlag(FileAttributes.Directory) != expectDirectory)
            return false;

        for (string? parent = Path.GetDirectoryName(path); parent is not null; parent = Path.GetDirectoryName(parent))
        {
            if (File.GetAttributes(parent).HasFlag(FileAttributes.ReparsePoint))
                return false;
        }

        return true;
    }

    private static long? MeasureFolder(string folder, CancellationToken cancellationToken)
    {
        try
        {
            if (!IsOrdinaryPath(folder, expectDirectory: true))
                return null;

            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = false,
                AttributesToSkip = FileAttributes.ReparsePoint,
                BufferSize = 64 * 1024
            };
            var files = new FileSystemEnumerable<long>(folder,
                (ref FileSystemEntry entry) => entry.IsDirectory ? 0 : entry.Length, options);
            var timer = Stopwatch.StartNew();
            long total = 0;
            int entries = 0;
            foreach (long length in files)
            {
                // Keep exceptionally large folder trees from monopolizing the optional scan.
                if (cancellationToken.IsCancellationRequested || ++entries > 200_000 ||
                    timer.ElapsedMilliseconds >= 2_000)
                    return null;
                total = checked(total + length);
            }

            return total;
        }
        catch (Exception error) when (IsPathError(error) || error is OverflowException)
        {
            return null;
        }
    }

    private static bool IsPathError(Exception error) =>
        InventoryReader.IsRegistryError(error) || error is ArgumentException or NotSupportedException;
}
