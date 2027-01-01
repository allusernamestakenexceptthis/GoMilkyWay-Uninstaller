using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Navigation;

namespace BetterUninstaller.Desktop;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        ReleasesLink.NavigateUri = new Uri(ReleaseUpdates.ReleasesUrl);
        var assembly = typeof(AboutWindow).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            .Split('+', 2)[0] ?? assembly.GetName().Version?.ToString(3) ?? "0.1.0";
        VersionText.Text = $"Version {version}";
    }

    private void Link_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        try
        {
            using var browser = Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Win32Exception error)
        {
            LinkStatus.Text = $"Windows could not open the link. {error.Message}";
        }
    }
}
