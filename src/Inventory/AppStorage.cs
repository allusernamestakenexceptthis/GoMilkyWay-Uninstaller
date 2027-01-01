namespace BetterUninstaller.Inventory;

public static class AppStorage
{
    // Preserve the existing data directory across the product rename.
    public static string DirectoryPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BetterUninstaller");
}
