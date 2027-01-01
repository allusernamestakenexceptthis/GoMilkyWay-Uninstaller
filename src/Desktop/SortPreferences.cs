using System.ComponentModel;
using System.IO;
using System.Text.Json;

namespace BetterUninstaller.Desktop;

internal sealed class SortPreferences(string path)
{
    internal sealed record Choice(string Property, ListSortDirection Direction);

    public Task<Choice?> LoadAsync() => Task.Run(() =>
    {
        try
        {
            using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return JsonSerializer.Deserialize<Choice>(file);
        }
        catch (Exception error) when (IsSettingsError(error))
        {
            return null;
        }
    });

    public void Save(Choice choice)
    {
        string temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var file = File.Create(temporary))
                JsonSerializer.Serialize(file, choice);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception error) when (IsSettingsError(error))
        {
            try { File.Delete(temporary); }
            catch (Exception cleanupError) when (IsSettingsError(cleanupError))
            {
                // A settings failure must not affect the active sort.
            }
        }
    }

    private static bool IsSettingsError(Exception error) =>
        error is IOException or UnauthorizedAccessException or JsonException or System.Security.SecurityException;
}
