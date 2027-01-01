using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32;

namespace BetterUninstaller.Inventory;

public sealed record CleanupListing(DesktopAppKey Key, string Name, string Version, string Folder, string Fingerprint)
{
    public string Scope => Key.Hive == RegistryHive.LocalMachine ? "All users" : "Current user";
}

public sealed record CleanupReview(string Folder, IReadOnlyList<CleanupListing> Listings);
public sealed record CleanupResult(string Message, string? BackupFolder = null);

public static class ListingCleanup
{
    public const string ElevatedArgument = "--remove-reviewed-listings";
    private const int MaximumRequestSize = 1_048_576;
    private static string BackupRoot => RegistrationBackups.Folder;

    public static Task<CleanupReview?> ReviewAsync(InstalledApp app) => Task.Run(() =>
    {
        if (app.DesktopKey is not { } key || InstalledApp.GetDriveLetter(app.InstallPath) is null)
            return null;

        try
        {
            string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(app.InstallPath!));
            if (!IsMissingFolder(folder))
                return null;

            var listings = new List<CleanupListing>();
            ReadListings(RegistryHive.CurrentUser, RegistryView.Default, folder, listings);
            ReadListings(RegistryHive.LocalMachine, RegistryView.Registry64, folder, listings);
            ReadListings(RegistryHive.LocalMachine, RegistryView.Registry32, folder, listings);
            if (!listings.Any(listing => listing.Key == key))
                return null;

            return new CleanupReview(folder, listings.OrderBy(listing => listing.Key != key)
                .ThenBy(listing => listing.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(listing => listing.Folder, StringComparer.OrdinalIgnoreCase)
                .ToArray());
        }
        catch (Exception error) when (IsCleanupError(error))
        {
            return null;
        }
    });

    public static Task<CleanupResult> RemoveAsync(string folder, CleanupListing[] selected, string executable) =>
        Task.Run(async () =>
        {
            string? backupFolder = null;
            try
            {
                if (selected.Length == 0 || !IsMissingFolder(folder) ||
                    selected.Any(listing => !Matches(folder, listing.Key, listing.Fingerprint)))
                    return new("The folder or a selected registration changed. No listings were removed.");

                backupFolder = CreateBackupFolder();
                if (!IsBackupFolder(backupFolder))
                    return new("Could not use the registration backup folder. No listings were removed.");

                var approvals = new List<Approval>();
                for (int i = 0; i < selected.Length; i++)
                {
                    CleanupListing listing = selected[i];
                    string backup = BackupFile(backupFolder, i);
                    if (!await ExportAsync(listing.Key, backup) ||
                        !Matches(folder, listing.Key, listing.Fingerprint))
                        return new("Could not back up all selected registrations. No listings were removed.", backupFolder);

                    approvals.Add(new(listing.Key, listing.Fingerprint, i, HashFile(backup)));
                }

                var machine = approvals.Where(item => item.Key.Hive == RegistryHive.LocalMachine).ToArray();
                if (machine.Length > 0)
                {
                    var request = new Request(folder, backupFolder, machine);
                    if (IsAdministrator())
                    {
                        if (!Apply(request))
                            return Incomplete(selected, backupFolder);
                    }
                    else
                    {
                        if (!File.Exists(executable))
                            return new("Could not locate the administrator cleanup executable. No listings were removed.", backupFolder);

                        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(request);
                        if (payload.Length > MaximumRequestSize)
                            return new("Too many entries for one administrator request. Select a smaller group.", backupFolder);

                        if (!await ApplyWithElevationAsync(executable, backupFolder, payload))
                            return Incomplete(selected, backupFolder);
                    }
                }

                var user = approvals.Where(item => item.Key.Hive == RegistryHive.CurrentUser).ToArray();
                if (user.Length > 0 && !Apply(new Request(folder, backupFolder, user)))
                    return Incomplete(selected, backupFolder);

                return new($"Removed {selected.Length:N0} Windows app listings. Registration backups are saved in:", backupFolder);
            }
            catch (Win32Exception error) when (error.NativeErrorCode == 1223)
            {
                return new("Windows administrator approval was canceled. No listings were removed.", backupFolder);
            }
            catch (Exception error) when (IsCleanupError(error) || error is Win32Exception or JsonException)
            {
                return backupFolder is null
                    ? new($"Cleanup did not start. {error.Message}")
                    : Incomplete(selected, backupFolder);
            }
        });

    public static int RunElevated(string backupId, string requestHash)
    {
        if (!Guid.TryParseExact(backupId, "N", out _) || !IsAdministrator())
            return 1;

        try
        {
            string backupFolder = Path.Combine(BackupRoot, backupId);
            string path = Path.Combine(backupFolder, "cleanup.json");
            if (!IsBackupFolder(backupFolder) ||
                (File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                return 1;

            using var file = File.OpenRead(path);
            if (file.Length is <= 0 or > MaximumRequestSize)
                return 1;

            byte[] payload = new byte[(int)file.Length];
            file.ReadExactly(payload);
            if (Convert.ToHexString(SHA256.HashData(payload)) != requestHash)
                return 1;

            var request = JsonSerializer.Deserialize<Request>(payload);
            return request is not null && request.Items is { Length: > 0 } &&
                string.Equals(request.BackupFolder, backupFolder, StringComparison.OrdinalIgnoreCase) &&
                request.Items.All(item => item?.Key is { Hive: RegistryHive.LocalMachine }) &&
                Apply(request) ? 0 : 1;
        }
        catch (Exception error) when (IsCleanupError(error) || error is FormatException or JsonException)
        {
            return 1;
        }
    }

    private static bool Apply(Request request)
    {
        if (!IsBackupFolder(request.BackupFolder) || !IsMissingFolder(request.Folder) ||
            request.Items.Any(item => item.Number < 0 || !Matches(request.Folder, item.Key, item.Fingerprint) ||
                !BackupMatches(request.BackupFolder, item)))
            return false;

        foreach (Approval item in request.Items)
        {
            if (!IsMissingFolder(request.Folder))
                return false;

            using var root = RegistryKey.OpenBaseKey(item.Key.Hive, item.Key.View);
            using var uninstall = root.OpenSubKey(InventoryReader.UninstallPath, writable: true);
            using (var entry = uninstall?.OpenSubKey(item.Key.Name))
            {
                if (entry is null || ReadListing(entry, item.Key, request.Folder)?.Fingerprint != item.Fingerprint)
                    return false;
            }

            uninstall!.DeleteSubKey(item.Key.Name, throwOnMissingSubKey: true);
        }

        return true;
    }

    private static async Task<bool> ApplyWithElevationAsync(string executable, string backupFolder, byte[] payload)
    {
        string requestPath = Path.Combine(backupFolder, "cleanup.json");
        try
        {
            File.WriteAllBytes(requestPath, payload);
            var command = new ProcessStartInfo(executable) { Verb = "runas", UseShellExecute = true };
            command.ArgumentList.Add(ElevatedArgument);
            command.ArgumentList.Add(Path.GetFileName(backupFolder));
            command.ArgumentList.Add(Convert.ToHexString(SHA256.HashData(payload)));
            using var process = Process.Start(command);
            if (process is null)
                return false;

            await process.WaitForExitAsync();
            return process.ExitCode == 0;
        }
        finally
        {
            try { File.Delete(requestPath); }
            catch (Exception error) when (IsCleanupError(error))
            {
                // Keep the actual registration backups even if the temporary request cannot be removed.
            }
        }
    }

    private static void ReadListings(RegistryHive hive, RegistryView view, string folder, List<CleanupListing> listings)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var uninstall = root.OpenSubKey(InventoryReader.UninstallPath);
            if (uninstall is null)
                return;

            foreach (string name in uninstall.GetSubKeyNames())
            {
                var key = new DesktopAppKey(hive, view, name);
                if (!IsAllowedKey(key))
                    continue;

                try
                {
                    using var entry = uninstall.OpenSubKey(name);
                    if (entry is not null && ReadListing(entry, key, folder) is { } listing)
                        listings.Add(listing);
                }
                catch (Exception error) when (IsCleanupError(error))
                {
                    // Continue checking the other entries in this registry view.
                }
            }
        }
        catch (Exception error) when (IsCleanupError(error))
        {
            // A registry view can be inaccessible.
        }
    }

    private static CleanupListing? ReadListing(RegistryKey entry, DesktopAppKey key, string folder)
    {
        if (entry.SubKeyCount != 0 || entry.GetValue("WindowsInstaller") is 1 or 1L or "1" ||
            InventoryReader.ReadInstallPath(entry) is not { } path ||
            InstalledApp.GetDriveLetter(path) is null)
            return null;

        string fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!InstallFolderDeletion.IsSameOrBelow(fullPath, folder))
            return null;

        var values = entry.GetValueNames().Order(StringComparer.Ordinal).Select(name => new
        {
            Name = name,
            Kind = entry.GetValueKind(name),
            Value = entry.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)
        });
        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(values)));
        string name = InventoryReader.ReadString(entry, "DisplayName");
        return new CleanupListing(key, name.Length > 0 ? name : key.Name,
            InventoryReader.ReadString(entry, "DisplayVersion"), fullPath, fingerprint);
    }

    private static bool Matches(string folder, DesktopAppKey key, string fingerprint)
    {
        if (!IsAllowedKey(key) || string.IsNullOrEmpty(fingerprint))
            return false;
        using var root = RegistryKey.OpenBaseKey(key.Hive, key.View);
        using var entry = root.OpenSubKey($@"{InventoryReader.UninstallPath}\{key.Name}");
        return entry is not null && ReadListing(entry, key, folder)?.Fingerprint == fingerprint;
    }

    private static bool IsAllowedKey(DesktopAppKey? key) =>
        key is { Name.Length: > 0 } && key.Name.IndexOfAny(['\\', '/', '\0']) < 0 &&
        (key is { Hive: RegistryHive.CurrentUser, View: RegistryView.Default } ||
         key is { Hive: RegistryHive.LocalMachine, View: RegistryView.Registry32 or RegistryView.Registry64 });

    private static bool IsMissingFolder(string folder)
    {
        if (InstalledApp.GetDriveLetter(folder) is null ||
            !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)), folder, StringComparison.OrdinalIgnoreCase))
            return false;

        string root = Path.GetPathRoot(folder)!;
        if (root == folder || InstallFolderDeletion.IsProtectedFolder(folder) ||
            !InstallFolderDeletion.IsAvailableLocalDrive(root) || !IsOrdinaryDirectory(root))
            return false;

        string path = root;
        foreach (string part in folder[root.Length..].Split(Path.DirectorySeparatorChar))
        {
            path = Path.Combine(path, part);
            try
            {
                if (!IsOrdinaryDirectory(path))
                    return false;
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                return InstallFolderDeletion.IsAvailableLocalDrive(root);
            }
        }

        return false;
    }

    private static bool IsOrdinaryDirectory(string path) =>
        (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Offline)) ==
        FileAttributes.Directory;

    private static bool IsBackupFolder(string path)
    {
        if (string.IsNullOrEmpty(path) || !Guid.TryParseExact(Path.GetFileName(path), "N", out _) ||
            !string.Equals(Path.GetDirectoryName(path), BackupRoot, StringComparison.OrdinalIgnoreCase))
            return false;

        for (string? parent = path; parent is not null; parent = Path.GetDirectoryName(parent))
        {
            if (!IsOrdinaryDirectory(parent))
                return false;
        }

        return true;
    }

    private static string CreateBackupFolder()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        for (string? path = local; path is not null; path = Path.GetDirectoryName(path))
        {
            if (!IsOrdinaryDirectory(path))
                throw new IOException("Local app data is not an ordinary folder.");
        }

        string directory = local;
        foreach (string part in new[] { "BetterUninstaller", "RegistrationBackups", Guid.NewGuid().ToString("N") })
        {
            directory = Path.Combine(directory, part);
            Directory.CreateDirectory(directory);
            if (!IsOrdinaryDirectory(directory))
                throw new IOException("Registration backups require an ordinary folder.");
        }

        return directory;
    }

    private static string BackupFile(string folder, int number) =>
        Path.Combine(folder, number.ToString("D3", System.Globalization.CultureInfo.InvariantCulture) + ".reg");

    private static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static bool BackupMatches(string folder, Approval item)
    {
        string path = BackupFile(folder, item.Number);
        return (File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) == 0 &&
            HashFile(path) == item.BackupHash;
    }

    private static async Task<bool> ExportAsync(DesktopAppKey key, string backup)
    {
        string hive = key.Hive == RegistryHive.LocalMachine ? "HKEY_LOCAL_MACHINE" : "HKEY_CURRENT_USER";
        // Write a .reg backup whose path also imports into the correct view from 64-bit Registry Editor.
        string path = key.View == RegistryView.Registry32
            ? @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
            : InventoryReader.UninstallPath;
        string systemDirectory = Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Sysnative")
            : Environment.SystemDirectory;
        var command = new ProcessStartInfo(Path.Combine(systemDirectory, "reg.exe"))
        {
            CreateNoWindow = true,
            UseShellExecute = false
        };
        command.ArgumentList.Add("export");
        command.ArgumentList.Add($@"{hive}\{path}\{key.Name}");
        command.ArgumentList.Add(backup);
        using var process = Process.Start(command);
        if (process is null)
            return false;
        await process.WaitForExitAsync();
        return process.ExitCode == 0 && new FileInfo(backup).Length > 0;
    }

    private static CleanupResult Incomplete(IEnumerable<CleanupListing> selected, string backupFolder)
    {
        int removed = 0;
        foreach (var listing in selected)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(listing.Key.Hive, listing.Key.View);
                using var entry = root.OpenSubKey($@"{InventoryReader.UninstallPath}\{listing.Key.Name}");
                if (entry is null)
                    removed++;
            }
            catch (Exception error) when (IsCleanupError(error))
            {
                // An inaccessible key cannot be confirmed as removed.
            }
        }

        return new($"Cleanup stopped. {removed:N0} selected Windows app listings are now absent. Backups are saved in:",
            backupFolder);
    }

    private static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static bool IsCleanupError(Exception error) =>
        InventoryReader.IsRegistryError(error) || error is ArgumentException or NotSupportedException;

    private sealed record Approval(DesktopAppKey Key, string Fingerprint, int Number, string BackupHash);
    private sealed record Request(string Folder, string BackupFolder, Approval[] Items);
}
