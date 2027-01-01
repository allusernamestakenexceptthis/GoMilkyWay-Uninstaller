using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using BetterUninstaller.Inventory;
using Microsoft.Win32;

namespace BetterUninstaller.Desktop;

public partial class ConfirmUninstallWindow : Window
{
    public ConfirmUninstallWindow(InstalledApp app, bool listingOnly = false, bool elevated = false)
    {
        InitializeComponent();
        AppName.Text = app.Name;
        AppDetails.Text = string.Join(" · ", new[] { app.Publisher, app.Version, app.Drive }
            .Where(value => value.Length > 0 && value != InstalledApp.UnknownDrive));
        if (!string.IsNullOrWhiteSpace(app.InstallPath))
        {
            AppLocation.Text = app.InstallPath;
            AppLocation.Visibility = Visibility.Visible;
        }

        if (listingOnly)
        {
            Title = "Confirm listing removal";
            Prompt.Text = "Remove this listing?";
            Scope.Text = "The registered folder is missing. This removes the entry from your Windows app list and saves a backup of its registration.";
            ConfirmButton.Content = "Remove listing";
            return;
        }

        if (elevated)
        {
            Prompt.Text = "Retry uninstall as administrator?";
            Scope.Text = "Windows will ask for permission to run the registered uninstaller as administrator.";
            ConfirmButton.Content = "Retry";
            return;
        }

        Scope.Text = app.Source == AppSource.Packaged
            ? "Windows will remove this package for your account."
            : app.DesktopKey?.Hive == RegistryHive.LocalMachine
                ? "This runs the app’s uninstaller for a machine-wide installation."
                : "This runs the app’s uninstaller for your Windows account.";
    }

    public ConfirmUninstallWindow(InstalledApp app, string folder, IReadOnlyList<RelatedAppListing> relatedListings)
        : this(app)
    {
        Title = "Confirm permanent folder deletion";
        Width = 510;
        Prompt.Text = "Permanently delete this folder?";
        AppLocation.Text = folder;
        AppLocation.Visibility = Visibility.Visible;
        DeletionWarning.Visibility = Visibility.Visible;
        if (SystemParameters.HighContrast)
        {
            DeletionWarning.SetResourceReference(Border.BackgroundProperty, SystemColors.WindowBrushKey);
            DeletionWarning.SetResourceReference(Border.BorderBrushProperty, SystemColors.WindowTextBrushKey);
            DeletionWarning.SetResourceReference(TextElement.ForegroundProperty, SystemColors.WindowTextBrushKey);
        }

        Scope.Text = "Windows may still show this app afterward.";
        if (relatedListings.Count > 0)
        {
            Scope.Text = "Deleting these files can break the related apps and components. Windows may still show their listings afterward.";
            RelatedAppsLabel.Text = relatedListings.Count == 1
                ? "View 1 related app entry"
                : $"View {relatedListings.Count:N0} related app entries";
            RelatedAppsList.ItemsSource = relatedListings;
            RelatedApps.Visibility = Visibility.Visible;
        }

        ConfirmButton.Content = "Delete permanently";
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter || e.SystemKey == Key.Enter)
        {
            e.Handled = true;
            DialogResult = false;
        }
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
