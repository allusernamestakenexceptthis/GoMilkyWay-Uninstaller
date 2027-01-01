using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using BetterUninstaller.Inventory;

namespace BetterUninstaller.Desktop;

public partial class RegistrationBackupsWindow : Window
{
    private bool busy;
    private bool folderAvailable;

    public RegistrationBackupsWindow()
    {
        InitializeComponent();
        FolderPath.Text = RegistrationBackups.Folder;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async Task RefreshAsync()
    {
        if (busy)
            return;

        busy = true;
        StatusNotice.Message = "";
        UpdateActions();
        try
        {
            await LoadAsync();
        }
        finally
        {
            busy = false;
            UpdateActions();
        }
    }

    private async Task LoadAsync()
    {
        try
        {
            BackupInventory inventory = await RegistrationBackups.ListAsync();
            folderAvailable = inventory.FolderAvailable;
            BackupsGrid.ItemsSource = inventory.Files;
            EmptyText.Text = "No registration backups";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            folderAvailable = false;
            BackupsGrid.ItemsSource = null;
            EmptyText.Text = "Backups could not be loaded";
            StatusNotice.Message = error.Message;
        }

        EmptyText.Visibility = BackupsGrid.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            using var explorer = Process.Start(new ProcessStartInfo(RegistrationBackups.Folder) { UseShellExecute = true });
        }
        catch (Win32Exception error)
        {
            StatusNotice.Message = $"Could not open the backup folder. {error.Message}";
        }
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        var selected = BackupsGrid.SelectedItems.Cast<RegistrationBackup>().ToArray();
        if (busy || selected.Length == 0)
            return;

        var confirmation = new ConfirmBackupDeletionWindow(selected) { Owner = this };
        if (confirmation.ShowDialog() != true)
            return;

        busy = true;
        UpdateActions();
        try
        {
            BackupRemovalResult result = await RegistrationBackups.DeleteAsync(selected);
            StatusNotice.Message = $"Deleted {result.Deleted:N0} of {selected.Length:N0} selected backup files.";
            if (result.Errors.Count > 0)
                StatusNotice.Message += $" {result.Errors[0]}";
            await LoadAsync();
        }
        finally
        {
            busy = false;
            UpdateActions();
        }
    }

    private void Backups_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateActions();

    private void UpdateActions()
    {
        RefreshButton.IsEnabled = !busy;
        OpenFolderButton.IsEnabled = !busy && folderAvailable;
        DeleteButton.IsEnabled = !busy && BackupsGrid.SelectedItems.Count > 0;
        CountText.Text = $"{BackupsGrid.Items.Count:N0} backup files";
    }
}
