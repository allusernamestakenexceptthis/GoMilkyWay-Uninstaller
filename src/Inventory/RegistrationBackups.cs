using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace BetterUninstaller.Inventory;

public sealed record RegistrationBackup(string Name, string RelativePath, DateTime SavedUtc, long Length)
{
    public DateTime SavedLocal => SavedUtc.ToLocalTime();
}

public sealed record BackupInventory(bool FolderAvailable, IReadOnlyList<RegistrationBackup> Files);
public sealed record BackupRemovalResult(int Deleted, IReadOnlyList<string> Errors);

public static class RegistrationBackups
{
    public static string Folder => Path.Combine(AppStorage.DirectoryPath, "RegistrationBackups");

    public static Task<BackupInventory> ListAsync() => Task.Run(() =>
    {
        string root = Folder;
        if (!Directory.Exists(root))
            return new BackupInventory(false, []);
        VerifyOrdinaryDirectory(root);

        var files = new List<RegistrationBackup>();
        ReadDirectory(root, root, files);
        foreach (string batch in Directory.EnumerateDirectories(root))
        {
            try
            {
                if (Guid.TryParseExact(Path.GetFileName(batch), "N", out _) && IsOrdinaryDirectory(batch))
                    ReadDirectory(root, batch, files);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException
                or System.Security.SecurityException)
            {
                // A batch can disappear while another window is managing its files.
            }
        }

        return new BackupInventory(true, files.OrderByDescending(file => file.SavedUtc)
            .ThenBy(file => file.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase).ToArray());
    });

    public static Task<BackupRemovalResult> DeleteAsync(IReadOnlyList<RegistrationBackup> selected) => Task.Run(() =>
    {
        var errors = new List<string>();
        int deleted = 0;
        foreach (RegistrationBackup backup in selected)
        {
            try
            {
                DeleteOne(backup);
                deleted++;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception
                or ArgumentException or System.Security.SecurityException)
            {
                errors.Add($"{backup.RelativePath}: {error.Message}");
            }
        }
        return new BackupRemovalResult(deleted, errors);
    });

    private static void ReadDirectory(string root, string directory, List<RegistrationBackup> files)
    {
        foreach (string path in Directory.EnumerateFiles(directory, "*.reg"))
        {
            string relativePath = Path.GetRelativePath(root, path);
            if (!IsBackupPath(relativePath))
                continue;

            try
            {
                using var file = OpenBackup(root, relativePath, delete: false);
                DateTime saved = File.GetLastWriteTimeUtc(file);
                long length = RandomAccess.GetLength(file);
                using var reader = new StreamReader(new FileStream(file, FileAccess.Read));
                files.Add(new RegistrationBackup(ReadName(reader, relativePath), relativePath, saved, length));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception
                or System.Security.SecurityException)
            {
                // A file being replaced or locked by another process can be read on a later refresh.
            }
        }
    }

    private static string ReadName(StreamReader reader, string relativePath)
    {
        const string prefix = "\"DisplayName\"=\"";
        char[] buffer = new char[16_384];
        int length = reader.ReadBlock(buffer, 0, buffer.Length);
        string fallback = Path.GetFileName(relativePath);
        foreach (string rawLine in new string(buffer, 0, length).Split('\n'))
        {
            string line = rawLine.TrimEnd('\r');
            if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && line.EndsWith('"') &&
                line.Length > prefix.Length + 1)
                return line[prefix.Length..^1].Replace("\\\"", "\"").Replace("\\\\", "\\");

            if (line.StartsWith("[HKEY_", StringComparison.Ordinal) && line.EndsWith(']'))
            {
                int separator = line.LastIndexOf('\\');
                if (separator >= 0)
                    fallback = line[(separator + 1)..^1];
            }
        }

        return fallback;
    }

    private static bool IsBackupPath(string relativePath)
    {
        if (string.IsNullOrEmpty(relativePath) || relativePath.Contains(Path.AltDirectorySeparatorChar) ||
            Path.IsPathRooted(relativePath))
            return false;

        var parts = relativePath.Split(Path.DirectorySeparatorChar);
        if (!Path.GetExtension(parts[^1]).Equals(".reg", StringComparison.OrdinalIgnoreCase))
            return false;

        string name = Path.GetFileNameWithoutExtension(parts[^1]);
        return parts.Length == 1 ? Guid.TryParseExact(name, "N", out _) :
            parts.Length == 2 && Guid.TryParseExact(parts[0], "N", out _) &&
            int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out int number) &&
            name == number.ToString("D3", CultureInfo.InvariantCulture);
    }

    private static void DeleteOne(RegistrationBackup backup)
    {
        using var file = OpenBackup(Folder, backup.RelativePath, delete: true);
        if (File.GetLastWriteTimeUtc(file) != backup.SavedUtc || RandomAccess.GetLength(file) != backup.Length)
            throw new IOException("The backup changed. Refresh the list and review it again.");

        // Delete the verified file handle, so changing a directory link cannot redirect the operation.
        const int fileDispositionInfo = 4;
        byte deleteFile = 1;
        if (!SetFileInformationByHandle(file, fileDispositionInfo, ref deleteFile, sizeof(byte)))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    private static SafeFileHandle OpenBackup(string root, string relativePath, bool delete)
    {
        if (!IsBackupPath(relativePath))
            throw new IOException("The selected path is outside the backup file layout.");

        string path = Path.GetFullPath(Path.Combine(root, relativePath));
        VerifyOrdinaryDirectory(Path.GetDirectoryName(path)!);
        const uint genericRead = 0x80000000;
        const uint deleteAccess = 0x00010000;
        const uint fileReadAttributes = 0x00000080;
        const uint openExisting = 3;
        const uint openReparsePoint = 0x00200000;
        var file = CreateFileW(path, delete ? deleteAccess | fileReadAttributes : genericRead,
            delete ? FileShare.Read : FileShare.Read | FileShare.Delete, 0, openExisting, openReparsePoint, 0);
        try
        {
            if (file.IsInvalid)
                throw new Win32Exception(Marshal.GetLastWin32Error());

            var resolved = new StringBuilder(32_768);
            uint length = GetFinalPathNameByHandleW(file, resolved, (uint)resolved.Capacity, 0);
            if (length == 0 || length >= resolved.Capacity ||
                !string.Equals(resolved.ToString(), @"\\?\" + path, StringComparison.OrdinalIgnoreCase) ||
                (File.GetAttributes(file) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                throw new IOException("The selected backup is not an ordinary file at its registered location.");

            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    private static void VerifyOrdinaryDirectory(string directory)
    {
        for (string? path = directory; path is not null; path = Path.GetDirectoryName(path))
        {
            if (!IsOrdinaryDirectory(path))
                throw new IOException("The backup location contains a link or an unavailable folder.");
        }
    }

    private static bool IsOrdinaryDirectory(string path) =>
        (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Offline)) ==
        FileAttributes.Directory;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, nint security,
        uint creation, uint flags, nint template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint length, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass,
        ref byte information, uint length);
}
