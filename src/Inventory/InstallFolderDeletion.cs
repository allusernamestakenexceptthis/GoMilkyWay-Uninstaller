using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace BetterUninstaller.Inventory;

public sealed record RelatedAppListing(string Name, string Version, string InstallPath);

public static class InstallFolderDeletion
{
    public static Task<string?> FindFolderAsync(InstalledApp app) => Task.Run(() => FindFolder(app));

    public static Task<RelatedAppListing[]> FindRelatedListingsAsync(InstalledApp app, string folder) =>
        Task.Run(() => FindRelatedListings(app, folder));

    public static Task<string> DeleteAsync(InstalledApp app, string confirmedFolder,
        IReadOnlyList<RelatedAppListing> reviewedListings, nint ownerWindow)
    {
        var completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => completion.SetResult(Delete(app, confirmedFolder, reviewedListings, ownerWindow)))
        {
            IsBackground = true
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private static RelatedAppListing[] FindRelatedListings(InstalledApp app, string folder)
    {
        var listings = new List<RelatedAppListing>();
        ReadRelatedListings(app, folder, RegistryHive.CurrentUser, RegistryView.Default, listings);
        ReadRelatedListings(app, folder, RegistryHive.LocalMachine, RegistryView.Registry64, listings);
        ReadRelatedListings(app, folder, RegistryHive.LocalMachine, RegistryView.Registry32, listings);
        return listings.OrderBy(listing => listing.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(listing => listing.Version, StringComparer.OrdinalIgnoreCase)
            .ThenBy(listing => listing.InstallPath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string? FindFolder(InstalledApp app)
    {
        if (app.DesktopKey is not { Hive: RegistryHive.LocalMachine } key ||
            app.DesktopRegistration is null || InstalledApp.GetDriveLetter(app.InstallPath) is null)
            return null;

        try
        {
            using var root = RegistryKey.OpenBaseKey(key.Hive, key.View);
            using var entry = root.OpenSubKey($@"{InventoryReader.UninstallPath}\{key.Name}");
            if (entry is null ||
                InventoryReader.ReadRegistration(entry, key.Name) != app.DesktopRegistration ||
                InventoryReader.ReadString(entry, "DisplayName") != app.Name ||
                InventoryReader.ReadString(entry, "DisplayVersion") != app.Version ||
                !string.Equals(InventoryReader.ReadInstallPath(entry), app.InstallPath, StringComparison.OrdinalIgnoreCase))
                return null;

            string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(app.InstallPath!));
            string driveRoot = Path.GetPathRoot(path)!;
            if (path == driveRoot || !IsAvailableLocalDrive(driveRoot))
                return null;

            for (string? ancestor = path; ancestor is not null; ancestor = Path.GetDirectoryName(ancestor))
            {
                var attributes = File.GetAttributes(ancestor);
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Offline)) !=
                    FileAttributes.Directory)
                    return null;
            }

            // Resolve short aliases before comparing against protected folders.
            var longPath = new StringBuilder(32_768);
            uint length = GetLongPathNameW(path, longPath, (uint)longPath.Capacity);
            if (length == 0 || length >= longPath.Capacity)
                return null;

            string folder = longPath.ToString();
            return IsProtectedFolder(folder) ? null : folder;
        }
        catch (Exception error) when (IsFolderError(error))
        {
            return null;
        }
    }

    private static void ReadRelatedListings(
        InstalledApp app, string folder, RegistryHive hive, RegistryView view, List<RelatedAppListing> listings)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var uninstall = root.OpenSubKey(InventoryReader.UninstallPath);
            if (uninstall is null)
                return;

            // Hidden components can share the same installed files as visible entries.
            foreach (string name in uninstall.GetSubKeyNames())
            {
                if (app.DesktopKey is { } key && key.Hive == hive && key.View == view &&
                    name.Equals(key.Name, StringComparison.OrdinalIgnoreCase))
                    continue;

                try
                {
                    using var entry = uninstall.OpenSubKey(name);
                    if (entry is null || InventoryReader.ReadInstallPath(entry) is not { } path ||
                        !Path.IsPathFullyQualified(path))
                        continue;

                    string fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                    if (!IsSameOrBelow(fullPath, folder))
                        continue;

                    string displayName = InventoryReader.ReadString(entry, "DisplayName");
                    listings.Add(new(displayName.Length > 0 ? displayName : name,
                        InventoryReader.ReadString(entry, "DisplayVersion"), fullPath));
                }
                catch (Exception error) when (IsFolderError(error))
                {
                    // Other readable registrations can still contribute to the warning.
                }
            }
        }
        catch (Exception error) when (IsFolderError(error))
        {
            // A missing or inaccessible registry view contributes no entries.
        }
    }

    internal static bool IsAvailableLocalDrive(string root)
    {
        var drive = new DriveInfo(root);
        var device = new StringBuilder(32_768);
        return drive.DriveType == DriveType.Fixed && drive.IsReady &&
            QueryDosDeviceW(root[..2], device, (uint)device.Capacity) != 0 &&
            device.ToString().StartsWith(@"\Device\HarddiskVolume", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsProtectedFolder(string folder)
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string publicProfile = Environment.GetEnvironmentVariable("PUBLIC") ?? "";
        string[] protectedTrees =
        [
            windows,
            Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86),
            Path.Combine(programData, "Package Cache")
        ];

        if (protectedTrees.Any(path => IsSameOrBelow(folder, path) || IsSameOrBelow(path, folder)))
            return true;

        // App-specific subfolders can exist here, but the shared roots and their ancestors are protected.
        string[] protectedRoots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            programData, userProfile, publicProfile,
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Path.GetTempPath()
        ];

        return protectedRoots.Any(path => IsSameOrBelow(path, folder));
    }

    internal static bool IsSameOrBelow(string path, string folder)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(folder))
            return false;

        path = Path.TrimEndingDirectorySeparator(path);
        folder = Path.TrimEndingDirectorySeparator(folder);
        return path.Equals(folder, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static string Delete(InstalledApp app, string confirmedFolder,
        IReadOnlyList<RelatedAppListing> reviewedListings, nint ownerWindow)
    {
        bool started = false;
        try
        {
            string? folder = FindFolder(app);
            if (folder is null || !folder.Equals(confirmedFolder, StringComparison.OrdinalIgnoreCase))
                return "The registered folder changed or cannot be safely resolved. Deletion did not start.";

            if (ContainsLinksOrOfflineItems(folder))
                return "This folder contains a link or offline file. Deletion did not start.";

            // Recheck the root and its registration after inspecting the tree.
            if (!string.Equals(FindFolder(app), folder, StringComparison.OrdinalIgnoreCase))
                return "The registered folder changed. Deletion did not start.";

            if (!FindRelatedListings(app, folder).SequenceEqual(reviewedListings))
                return "The related Windows listings changed. Review them again before deleting.";

            started = true;
            if (!DeleteWithShell(folder, ownerWindow))
                return "Folder deletion stopped. Some files may already have been removed.";

            try
            {
                _ = File.GetAttributes(folder);
                return "The folder is still present. Some files may already have been removed.";
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                return $"Folder deleted: {folder}";
            }
        }
        catch (Exception error) when (IsFolderError(error) || error is COMException)
        {
            return started
                ? $"Windows could not complete or verify the deletion. Some files may already have been removed. {error.Message}"
                : $"Folder deletion could not start. {error.Message}";
        }
    }

    private static bool ContainsLinksOrOfflineItems(string folder)
    {
        var entries = new FileSystemEnumerable<bool>(folder, (ref FileSystemEntry _) => true,
            new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = 0 })
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) => IsLinkOrOffline(entry.Attributes),
            ShouldRecursePredicate = (ref FileSystemEntry entry) => !IsLinkOrOffline(entry.Attributes)
        };

        return entries.Any();
    }

    private static bool DeleteWithShell(string folder, nint ownerWindow)
    {
        var operation = (IFileOperation)(object)new FileOperationCom();
        try
        {
            var itemId = typeof(IShellItem).GUID;
            SHCreateItemFromParsingName(folder, 0, in itemId, out IShellItem item);
            try
            {
                const uint noConfirmation = 0x0010;
                const uint noErrorUi = 0x0400;
                const uint showElevationPrompt = 0x00040000;
                const uint stopOnError = 0x00100000;
                // Use the app's confirmation and leave the undo and Recycle Bin flags unset.
                operation.SetOperationFlags(noConfirmation | noErrorUi | showElevationPrompt | stopOnError);
                if (ownerWindow != 0)
                    operation.SetOwnerWindow(ownerWindow);
                operation.DeleteItem(item, 0);
                operation.PerformOperations();
                operation.GetAnyOperationsAborted(out bool aborted);
                return !aborted;
            }
            finally { Marshal.ReleaseComObject(item); }
        }
        finally { Marshal.ReleaseComObject(operation); }
    }

    private static bool IsLinkOrOffline(FileAttributes attributes) =>
        (attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0;

    private static bool IsFolderError(Exception error) =>
        InventoryReader.IsRegistryError(error) || error is ArgumentException or NotSupportedException;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetLongPathNameW(string shortPath, StringBuilder longPath, uint bufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint QueryDosDeviceW(string device, StringBuilder targetPath, uint bufferLength);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, nint bindContext, in Guid interfaceId,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE")]
    private interface IShellItem;

    [ComImport, Guid("3AD05575-8857-4850-9277-11B85BDB8E09")]
    private sealed class FileOperationCom;

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8")]
    private interface IFileOperation
    {
        // Keep methods in the order defined by the Windows SDK, including unused operations.
        void Advise(nint sink, out uint cookie);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage(nint message);
        void SetProgressDialog(nint dialog);
        void SetProperties(nint changes);
        void SetOwnerWindow(nint window);
        void ApplyPropertiesToItem(nint item);
        void ApplyPropertiesToItems(nint items);
        void RenameItem(nint item, nint name, nint sink);
        void RenameItems(nint items, nint name);
        void MoveItem(nint item, nint destination, nint name, nint sink);
        void MoveItems(nint items, nint destination);
        void CopyItem(nint item, nint destination, nint name, nint sink);
        void CopyItems(nint items, nint destination);
        void DeleteItem(IShellItem item, nint sink);
        void DeleteItems(nint items);
        void NewItem(nint destination, uint attributes, nint name, nint template, nint sink);
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }
}
