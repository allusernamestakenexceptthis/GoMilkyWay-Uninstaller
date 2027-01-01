using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace BetterUninstaller.Inventory;

public sealed record InventoryResult(
    IReadOnlyList<InstalledApp> Apps,
    TimeSpan Elapsed,
    IReadOnlyList<string> Warnings);

public static class InventoryReader
{
    internal const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    public static Task<InventoryResult> ReadDesktopAsync() => Task.Run(ReadDesktop);

    public static Task<InventoryResult> ReadPackagedAsync() => Task.Run(ReadPackaged);

    private static InventoryResult ReadDesktop()
    {
        var timer = Stopwatch.StartNew();
        var apps = new List<InstalledApp>();
        var warnings = new List<string>();

        // The HKCU uninstall key is shared across registry views.
        ReadRegistry(RegistryHive.CurrentUser, RegistryView.Default, apps, warnings);
        ReadRegistry(RegistryHive.LocalMachine, RegistryView.Registry64, apps, warnings);
        ReadRegistry(RegistryHive.LocalMachine, RegistryView.Registry32, apps, warnings);

        return new(apps, timer.Elapsed, warnings);
    }

    private static void ReadRegistry(
        RegistryHive hive, RegistryView view, List<InstalledApp> apps, List<string> warnings)
    {
        int skipped = 0;
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var uninstall = root.OpenSubKey(UninstallPath);
            if (uninstall is null)
                return;

            foreach (string keyName in uninstall.GetSubKeyNames())
            {
                try
                {
                    using var entry = uninstall.OpenSubKey(keyName);
                    if (entry is null || entry.GetValue("SystemComponent") is 1)
                        continue;

                    string name = ReadString(entry, "DisplayName");
                    if (name.Length == 0)
                        continue;

                    long? size = entry.GetValue("EstimatedSize") is int kib && kib > 0
                        ? kib * 1024L
                        : null;

                    apps.Add(new($"{hive}/{view}/{keyName}", name, ReadString(entry, "Publisher"),
                        ReadString(entry, "DisplayVersion"), AppSource.Desktop, size,
                        ReadInstallPath(entry),
                        ReadRegistration(entry, keyName), new(hive, view, keyName)));
                }
                catch (Exception error) when (IsRegistryError(error))
                {
                    skipped++;
                }
            }
        }
        catch (Exception error) when (IsRegistryError(error))
        {
            warnings.Add($"Could not read {hive} ({view}): {error.Message}");
        }

        if (skipped > 0)
            warnings.Add($"Could not read {skipped} entries in {hive} ({view}).");
    }

    internal static DesktopRegistration? ReadRegistration(RegistryKey entry, string key)
    {
        if (entry.GetValue("NoRemove") is 1 || entry.GetValue("SystemComponent") is 1)
            return null;

        string command = ReadString(entry, "UninstallString");
        Guid? product = entry.GetValue("WindowsInstaller") is 1 && Guid.TryParseExact(key, "B", out Guid code)
            ? code
            : null;

        return command.Length == 0 && product is null ? null : new(command, product);
    }

    internal static bool IsRegistryError(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException;

    internal static string ReadString(RegistryKey entry, string valueName) =>
        (entry.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string)
        ?.Trim() ?? "";

    internal static string? ReadInstallPath(RegistryKey entry)
    {
        string location = ReadString(entry, "InstallLocation");
        return location.Length > 0 ? Environment.ExpandEnvironmentVariables(location).Trim('"') : null;
    }

    internal static string ReadIconPath(RegistryKey entry)
    {
        string icon = ReadString(entry, "DisplayIcon");
        int comma = icon.LastIndexOf(',');
        if (comma >= 0 && int.TryParse(icon.AsSpan(comma + 1), out _))
            icon = icon[..comma];

        return Environment.ExpandEnvironmentVariables(icon.Trim().Trim('"'));
    }

    private static InventoryResult ReadPackaged()
    {
        var timer = Stopwatch.StartNew();
        var apps = new List<InstalledApp>();
        var warnings = new List<string>();
        int skipped = 0;

        try
        {
            var manager = new PackageManager();
            foreach (Package package in manager.FindPackagesForUserWithPackageTypes("", PackageTypes.Main))
            {
                try
                {
                    if (package.IsFramework || package.IsResourcePackage || package.IsBundle)
                        continue;

                    var id = package.Id;
                    var version = id.Version;
                    apps.Add(new(id.FullName, ReadPackageText(() => package.DisplayName, id.Name),
                        ReadPackageText(() => package.PublisherDisplayName, id.Publisher),
                        $"{version.Major}.{version.Minor}.{version.Build}.{version.Revision}",
                        AppSource.Packaged, null, ReadPackageText(() => package.InstalledPath, "")));
                }
                catch (Exception error) when (IsPackageError(error))
                {
                    skipped++;
                }
            }
        }
        catch (Exception error) when (IsPackageError(error))
        {
            warnings.Add($"Could not enumerate Store / MSIX apps: {error.Message}");
        }

        if (skipped > 0)
            warnings.Add($"Could not read {skipped} Store / MSIX packages.");

        return new(apps, timer.Elapsed, warnings);
    }

    internal static bool IsPackageError(Exception error) =>
        error is COMException or UnauthorizedAccessException or IOException;

    private static string ReadPackageText(Func<string> read, string fallback)
    {
        try
        {
            string value = read();
            return string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        }
        catch (Exception error) when (IsPackageError(error))
        {
            return fallback;
        }
    }
}
