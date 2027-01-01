using System.Windows;
using BetterUninstaller.Inventory;

namespace BetterUninstaller.Desktop;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Length > 0 && e.Args[0] == ListingCleanup.ElevatedArgument)
        {
            int exitCode = e.Args.Length == 3 ? ListingCleanup.RunElevated(e.Args[1], e.Args[2]) : 1;
            Environment.ExitCode = exitCode;
            Shutdown(exitCode);
            return;
        }

        base.OnStartup(e);
        MainWindow = new MainWindow();
        MainWindow.Show();
    }
}
