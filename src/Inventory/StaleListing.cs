using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Win32;

namespace BetterUninstaller.Inventory;

public static class StaleListing
{
    internal static bool CanOffer(InstalledApp app, string executable)
    {
        if (app.DesktopKey is not { Hive: RegistryHive.CurrentUser } key)
            return false;

        try
        {
            using var root = RegistryKey.OpenBaseKey(key.Hive, key.View);
            using var uninstall = root.OpenSubKey(InventoryReader.UninstallPath);
            return uninstall is not null && CanRemove(uninstall, key.Name, app, executable);
        }
        catch (Exception error) when (IsListingError(error))
        {
            return false;
        }
    }

    private static bool HasMissingFolder(InstalledApp app, string executable)
    {
        if (app.DesktopKey?.Hive != RegistryHive.CurrentUser ||
            app.DesktopRegistration is not { MsiProductCode: null } ||
            InstalledApp.GetDriveLetter(app.InstallPath) is null)
            return false;

        try
        {
            string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(app.InstallPath!));
            string root = Path.GetPathRoot(folder)!;
            if (folder == root || !Path.GetFullPath(executable).StartsWith(
                    folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return false;

            var drive = new DriveInfo(root);
            if (drive.DriveType != DriveType.Fixed || !drive.IsReady ||
                !IsOrdinaryDirectory(File.GetAttributes(root)))
                return false;

            // Check each existing ancestor to distinguish an absent folder from a broken link.
            string path = root;
            foreach (string part in folder[root.Length..].Split(Path.DirectorySeparatorChar))
            {
                path = Path.Combine(path, part);
                try
                {
                    if (!IsOrdinaryDirectory(File.GetAttributes(path)))
                        return false;
                }
                catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
                {
                    return drive.IsReady;
                }
            }
        }
        catch (Exception error) when (IsListingError(error))
        {
            return false;
        }

        return false;
    }

    public static Task<string> RemoveAsync(InstalledApp app) => Task.Run(async () =>
    {
        if (app.DesktopKey is not { Hive: RegistryHive.CurrentUser } key ||
            app.DesktopRegistration is not { } registration)
            return "This listing is not eligible for removal.";

        try
        {
            if (AppUninstaller.ParseDesktopCommand(registration.Command) is not { } command)
                return "This listing is not eligible for removal.";

            using var root = RegistryKey.OpenBaseKey(key.Hive, key.View);
            using var uninstall = root.OpenSubKey(InventoryReader.UninstallPath, writable: true);
            if (uninstall is null || !CanRemove(uninstall, key.Name, app, command.FileName))
                return "The installation folder or registration changed. The listing was kept.";

            string directory = RegistrationBackups.Folder;
            Directory.CreateDirectory(directory);
            string backup = Path.Combine(directory, $"{Guid.NewGuid():N}.reg");
            if (!await ExportAsync(key.Name, backup))
                return "Windows could not back up the registration. The listing was kept.";

            if (!CanRemove(uninstall, key.Name, app, command.FileName))
                return "The installation folder or registration changed. The listing was kept.";

            // Delete only this verified leaf registration.
            uninstall.DeleteSubKey(key.Name, throwOnMissingSubKey: true);
            return $"Listing removed. Registration backup saved to {backup}";
        }
        catch (Exception error) when (IsListingError(error) || error is Win32Exception)
        {
            return $"Could not remove the listing: {error.Message}";
        }
    });

    private static bool CanRemove(RegistryKey uninstall, string name, InstalledApp app, string executable)
    {
        using var entry = uninstall.OpenSubKey(name);
        return entry is not null && entry.SubKeyCount == 0 &&
            InventoryReader.ReadRegistration(entry, name) == app.DesktopRegistration &&
            InventoryReader.ReadString(entry, "DisplayName") == app.Name &&
            InventoryReader.ReadString(entry, "DisplayVersion") == app.Version &&
            string.Equals(InventoryReader.ReadInstallPath(entry), app.InstallPath, StringComparison.OrdinalIgnoreCase) &&
            HasMissingFolder(app, executable);
    }

    private static async Task<bool> ExportAsync(string name, string backup)
    {
        var command = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "reg.exe"))
        {
            CreateNoWindow = true,
            UseShellExecute = false
        };
        command.ArgumentList.Add("export");
        command.ArgumentList.Add($@"HKCU\{InventoryReader.UninstallPath}\{name}");
        command.ArgumentList.Add(backup);

        using var process = Process.Start(command);
        if (process is null)
            return false;

        await process.WaitForExitAsync();
        return process.ExitCode == 0 && File.Exists(backup);
    }

    private static bool IsOrdinaryDirectory(FileAttributes attributes) =>
        (attributes & (FileAttributes.Directory | FileAttributes.Offline | FileAttributes.ReparsePoint)) ==
        FileAttributes.Directory;

    private static bool IsListingError(Exception error) =>
        InventoryReader.IsRegistryError(error) || error is ArgumentException or NotSupportedException;
}
