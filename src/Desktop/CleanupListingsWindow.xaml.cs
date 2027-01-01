using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using BetterUninstaller.Inventory;

namespace BetterUninstaller.Desktop;

public partial class CleanupListingsWindow : Window
{
    private readonly Choice[] choices;

    public CleanupListingsWindow(CleanupReview review, DesktopAppKey selectedKey)
    {
        InitializeComponent();
        FolderText.Text = review.Folder;
        if (SystemParameters.HighContrast)
        {
            WarningPanel.SetResourceReference(Border.BackgroundProperty, SystemColors.WindowBrushKey);
            WarningPanel.SetResourceReference(Border.BorderBrushProperty, SystemColors.WindowTextBrushKey);
            WarningPanel.SetResourceReference(TextElement.ForegroundProperty, SystemColors.WindowTextBrushKey);
        }

        choices = review.Listings.Select(listing => new Choice(listing, listing.Key == selectedKey)).ToArray();
        foreach (Choice choice in choices)
            choice.PropertyChanged += (_, _) => UpdateSelection();
        Entries.ItemsSource = choices;
        UpdateSelection();
    }

    public CleanupListing[] SelectedListings => choices.Where(choice => choice.Selected)
        .Select(choice => choice.Listing).ToArray();

    private void UpdateSelection()
    {
        int count = choices.Count(choice => choice.Selected);
        SelectionText.Text = $"{count:N0} of {choices.Length:N0} selected";
        ConfirmButton.IsEnabled = count > 0;
        SelectAllButton.Content = count == choices.Length ? "Clear selection" : "Select all";
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        bool select = choices.Any(choice => !choice.Selected);
        foreach (Choice choice in choices)
            choice.Selected = select;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter || e.SystemKey == Key.Enter)
        {
            e.Handled = true;
            DialogResult = false;
        }
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (choices.Any(choice => choice.Selected))
            DialogResult = true;
    }

    private sealed class Choice(CleanupListing listing, bool selected) : INotifyPropertyChanged
    {
        private bool isSelected = selected;
        public CleanupListing Listing { get; } = listing;
        public string Detail => Listing.Version.Length > 0 ? $"{Listing.Scope} · {Listing.Version}" : Listing.Scope;
        public bool Selected
        {
            get => isSelected;
            set
            {
                if (isSelected == value)
                    return;
                isSelected = value;
                PropertyChanged?.Invoke(this, new(nameof(Selected)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
