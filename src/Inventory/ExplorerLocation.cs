using Microsoft.Win32;

namespace BetterUninstaller.Inventory;

public static class ExplorerLocation
{
    public static string? FindFolder(InstalledApp app)
    {
        if (ExistingPath(app.InstallPath, directory: true) is { } registeredFolder)
            return registeredFolder;

        if (app.DesktopKey is not { } key)
            return null;

        try
        {
            using var root = RegistryKey.OpenBaseKey(key.Hive, key.View);
            using var entry = root.OpenSubKey($@"{InventoryReader.UninstallPath}\{key.Name}");
            if (entry is null)
                return null;

            string? iconFolder = FolderOfRegisteredFile(InventoryReader.ReadIconPath(entry));
            if (iconFolder is not null)
                return iconFolder;

            var uninstaller = AppUninstaller.ParseDesktopCommand(InventoryReader.ReadString(entry, "UninstallString"));
            return FolderOfRegisteredFile(uninstaller?.FileName);
        }
        catch (Exception error) when (IsLocationError(error))
        {
            return null;
        }
    }

    private static string? FolderOfRegisteredFile(string? path)
    {
        if (InstalledApp.GetDriveLetter(path) is null || ExistingPath(path, directory: false) is not { } file ||
            Path.GetDirectoryName(file) is not { } folder || folder == Path.GetPathRoot(folder))
            return null;

        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string packageCache = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Package Cache");

        return IsInFolder(file, windows) || IsInFolder(file, packageCache) ? null : folder;
    }

    private static bool IsInFolder(string path, string folder) =>
        path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    private static string? ExistingPath(string? path, bool directory)
    {
        if (path is null || !Path.IsPathFullyQualified(path))
            return null;

        try
        {
            string fullPath = Path.GetFullPath(path);
            return File.GetAttributes(fullPath).HasFlag(FileAttributes.Directory) == directory ? fullPath : null;
        }
        catch (Exception error) when (IsLocationError(error))
        {
            return null;
        }
    }

    private static bool IsLocationError(Exception error) =>
        InventoryReader.IsRegistryError(error) || error is ArgumentException or NotSupportedException;
}
