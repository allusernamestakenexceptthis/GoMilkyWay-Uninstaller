using System.Globalization;
using Microsoft.Win32;

namespace BetterUninstaller.Inventory;

public enum AppSource
{
    Desktop,
    Packaged
}

public sealed record DesktopAppKey(RegistryHive Hive, RegistryView View, string Name);

public sealed record DesktopRegistration(string Command, Guid? MsiProductCode);

public sealed record InstalledApp(
    string Id,
    string Name,
    string Publisher,
    string Version,
    AppSource Source,
    long? SizeBytes,
    string? InstallPath = null,
    DesktopRegistration? DesktopRegistration = null,
    DesktopAppKey? DesktopKey = null)
{
    public const string UnknownDrive = "Unknown";
    public string? InferredDrive { get; init; }
    public bool SizeFromFiles { get; init; }

    public string SourceLabel => Source == AppSource.Desktop ? "Desktop" : "Store / MSIX";
    public string Drive => GetDriveLetter(InstallPath) ?? InferredDrive ?? UnknownDrive;
    public string DriveDescription => InferredDrive is not null ? "Inferred from the registered app icon."
        : Drive == UnknownDrive ? "No installation drive found." : "From the registered installation path.";

    internal static string? GetDriveLetter(string? path) => path is { Length: >= 3 } &&
        char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/'
        ? path[..2].ToUpperInvariant()
        : null;

    public bool CanUninstall => Source == AppSource.Packaged || DesktopRegistration is not null;

    public string SizeLabel => SizeBytes is long size ? $"{(SizeFromFiles ? "≈ " : "")}{FormatSize(size)}" : "—";

    public string SizeDescription => SizeFromFiles
        ? "Estimated from files in the install folder. Linked files and folders are excluded."
        : SizeBytes is not null ? "Installer-reported estimate." : "No size estimate available.";

    private static string FormatSize(long size) => size switch
    {
        >= 1L << 30 => $"{size / (double)(1L << 30):N1} GB",
        >= 1L << 20 => $"{size / (double)(1L << 20):N1} MB",
        _ => $"{size / 1024d:N1} KB"
    };
}

public sealed class AppIndex
{
    private readonly InstalledApp[] apps;

    public AppIndex(IEnumerable<InstalledApp> apps)
    {
        this.apps = apps.OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(app => app.Id, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public int Count => apps.Length;

    public InstalledApp[] Search(string query, AppSource? source = null, string? drive = null)
    {
        string[] terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length == 0 && source is null && drive is null)
            return apps;

        CompareInfo compare = CultureInfo.CurrentCulture.CompareInfo;
        const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        var results = new List<InstalledApp>();
        foreach (var app in apps)
        {
            if (source is not null && app.Source != source)
                continue;
            if (drive is not null && app.Drive != drive)
                continue;

            bool matches = true;
            foreach (string term in terms)
            {
                if (compare.IndexOf(app.Name, term, options) >= 0 ||
                    compare.IndexOf(app.Publisher, term, options) >= 0 ||
                    compare.IndexOf(app.Version, term, options) >= 0)
                    continue;

                matches = false;
                break;
            }

            if (matches)
                results.Add(app);
        }

        return results.ToArray();
    }
}
