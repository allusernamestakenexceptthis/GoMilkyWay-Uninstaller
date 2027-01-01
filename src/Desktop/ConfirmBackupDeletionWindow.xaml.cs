using System.Windows;
using System.Windows.Input;
using BetterUninstaller.Inventory;

namespace BetterUninstaller.Desktop;

public partial class ConfirmBackupDeletionWindow : Window
{
    public ConfirmBackupDeletionWindow(IReadOnlyList<RegistrationBackup> selected)
    {
        InitializeComponent();
        TitleText.Text = selected.Count == 1 ? "Delete this backup?" : $"Delete {selected.Count:N0} backups?";
        if (selected.Count == 1)
            SelectionText.Text = $"{selected[0].Name}\n{selected[0].RelativePath}";
        else
            SelectionText.Visibility = Visibility.Collapsed;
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
