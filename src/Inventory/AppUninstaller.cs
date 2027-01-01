using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Windows.Management.Deployment;

namespace BetterUninstaller.Inventory;

public sealed record UninstallResult(string Message, bool CanRemoveListing = false, bool CanRetryElevated = false,
    bool CanDeleteFolder = false);

public static partial class AppUninstaller
{
    public static Task<UninstallResult> RunAsync(InstalledApp app, CancellationToken cancellationToken = default,
        bool elevated = false) =>
        Task.Run(() => app.Source == AppSource.Packaged
            ? RemovePackageAsync(app, cancellationToken)
            : RemoveDesktopAsync(app, cancellationToken, elevated), cancellationToken);

    private static async Task<UninstallResult> RemoveDesktopAsync(InstalledApp app, CancellationToken cancellationToken,
        bool elevated)
    {
        if (app.DesktopRegistration is not { } registration || app.DesktopKey is not { } key)
            return new("This app has no available uninstall command.");

        bool machineWide = key.Hive == RegistryHive.LocalMachine;
        if (elevated && !machineWide)
            return new("An administrator retry is available for machine-wide desktop installations.");

        bool launched = false;
        try
        {
            using var root = RegistryKey.OpenBaseKey(key.Hive, key.View);
            string keyPath = $@"{InventoryReader.UninstallPath}\{key.Name}";
            using (var entry = root.OpenSubKey(keyPath))
            {
                if (entry is null)
                    return new("The app’s uninstall registration is already gone.");

                if (InventoryReader.ReadRegistration(entry, key.Name) != registration ||
                    InventoryReader.ReadString(entry, "DisplayName") != app.Name ||
                    InventoryReader.ReadString(entry, "DisplayVersion") != app.Version)
                {
                    return new("The app’s uninstall registration changed. Select the updated entry and try again.");
                }
            }

            bool msi = registration.MsiProductCode is not null;
            ProcessStartInfo? command = registration.MsiProductCode is Guid product
                ? CreateStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe"),
                    $"/x {product:B} /norestart")
                : ParseDesktopCommand(registration.Command);

            if (command is null)
                return new("The registered uninstaller does not specify a supported executable.");

            try
            {
                if (File.GetAttributes(command.FileName).HasFlag(FileAttributes.Directory))
                    return new($"The registered uninstaller points to a folder: {command.FileName}");
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                return new($"The registered uninstaller is missing: {command.FileName}",
                    StaleListing.CanOffer(app, command.FileName));
            }

            cancellationToken.ThrowIfCancellationRequested();
            using var process = StartDesktopUninstaller(command, cancellationToken, elevated);
            if (process is null)
                return new("Windows did not return an uninstaller process. Check the refreshed app list.");

            launched = true;
            await process.WaitForExitAsync(cancellationToken);

            int code = process.ExitCode;
            if (msi && code == 1602)
                return new("Uninstall was canceled.");
            if (msi && code is 1641 or 3010)
                return new("Windows Installer reported that a restart is required to finish.");
            if (code != 0)
                return new($"The uninstaller returned exit code {code} (0x{unchecked((uint)code):X8}).",
                    CanRetryElevated: machineWide && !elevated,
                    CanDeleteFolder: elevated && InstalledApp.GetDriveLetter(app.InstallPath) is not null);

            // Some vendor launchers exit while a child process finishes the uninstall.
            for (int attempt = 0; attempt < 6; attempt++)
            {
                using var entry = root.OpenSubKey(keyPath);
                if (entry is null)
                    return new("The uninstaller finished and the app’s registration was removed.");

                if (attempt < 5)
                    await Task.Delay(500, cancellationToken);
            }

            return new("The uninstaller exited, but the app is still registered. It may need more time or a restart.");
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223)
        {
            return new("Uninstall was canceled.");
        }
        catch (Win32Exception error) when (!launched && error.NativeErrorCode == 5 && machineWide && !elevated)
        {
            return new($"Windows denied access to the uninstaller. {error.Message}", CanRetryElevated: true);
        }
        catch (Exception error) when (InventoryReader.IsRegistryError(error) ||
            error is Win32Exception or InvalidOperationException or ArgumentException)
        {
            string summary = launched ? "Could not verify the uninstall" : "Could not start the uninstaller";
            return new($"{summary}: {error.Message}");
        }
    }

    private static Process? StartDesktopUninstaller(ProcessStartInfo command, CancellationToken cancellationToken,
        bool elevated)
    {
        if (elevated)
            command.Verb = "runas";

        try
        {
            return Process.Start(command);
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 740 && !elevated)
        {
            // ERROR_ELEVATION_REQUIRED: let Windows prompt for the vendor's process.
            cancellationToken.ThrowIfCancellationRequested();
            command.Verb = "runas";
            return Process.Start(command);
        }
    }

    internal static ProcessStartInfo? ParseDesktopCommand(string command)
    {
        // Separate the executable from its arguments so Windows never guesses its path
        // from an unquoted command line. Keep the vendor's argument quoting intact.
        Match match = DesktopCommandPattern().Match(command);
        if (!match.Success)
            return null;

        string executable = Environment.ExpandEnvironmentVariables(match.Groups["file"].Value);
        if (!Path.IsPathFullyQualified(executable))
        {
            // Legacy uninstall entries may name Windows' DLL launcher or installer without a path.
            if (!executable.Equals("rundll32.exe", StringComparison.OrdinalIgnoreCase) &&
                !executable.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase))
                return null;

            executable = Path.Combine(Environment.SystemDirectory, executable);
        }

        return Path.GetExtension(executable).Equals(".exe", StringComparison.OrdinalIgnoreCase)
            ? CreateStartInfo(executable, Environment.ExpandEnvironmentVariables(match.Groups["args"].Value))
            : null;
    }

    private static ProcessStartInfo CreateStartInfo(string executable, string arguments) => new()
    {
        FileName = executable,
        Arguments = arguments,
        WorkingDirectory = Path.GetDirectoryName(executable) ?? Environment.SystemDirectory,
        UseShellExecute = true
    };

    private static async Task<UninstallResult> RemovePackageAsync(InstalledApp app, CancellationToken cancellationToken)
    {
        try
        {
            var manager = new PackageManager();
            if (manager.FindPackageForUser("", app.Id) is null)
                return new("This package is no longer registered for your Windows account.");

            cancellationToken.ThrowIfCancellationRequested();
            var result = await manager.RemovePackageAsync(app.Id, RemovalOptions.None);
            if (result.ExtendedErrorCode is { HResult: not 0 } error)
                return new($"Windows could not remove the package (0x{error.HResult:X8}): {result.ErrorText}");

            return manager.FindPackageForUser("", app.Id) is null
                ? new("The package was removed for your Windows account.")
                : new("Windows finished the removal request, but the package is still registered.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new("Package removal was canceled.");
        }
        catch (Exception error) when (InventoryReader.IsPackageError(error) ||
            error is ArgumentException or InvalidOperationException)
        {
            return new($"Windows could not complete or verify package removal (0x{error.HResult:X8}): {error.Message}");
        }
    }

    [GeneratedRegex("""^\s*(?:"(?<file>[^"]+)"|(?<file>[^"]+?\.exe))(?=\s|$)\s*(?<args>.*)$""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DesktopCommandPattern();
}
