using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using BetterUninstaller.Inventory;

namespace BetterUninstaller.Desktop;

public partial class MainWindow : Window
{
    private const string AllDrives = "All drives";
    private AppIndex index = new([]);
    private InventoryResult? desktop;
    private InventoryResult? packaged;
    private bool refreshing;
    private bool ready;
    private bool hasScanned;
    private bool uninstalling;
    private bool updatingFilters;
    private bool discardDetails;
    private bool cacheLoaded;
    private DetailsCache? detailsCache;
    private InstalledApp? staleListing;
    private InstalledApp? elevatedRetry;
    private InstalledApp? folderDeletion;
    private string? cleanupSuggestedId;
    private string lastInventoryWarning = "";
    private CancellationTokenSource? detailsScan;
    private CancellationTokenSource? uninstallWait;
    private Task? inventoryRefresh;
    private readonly SortPreferences sortPreferences;
    private DataGridColumn sortColumn;
    private ListSortDirection sortDirection = ListSortDirection.Descending;
    private bool sortChanged;
    private Version? availableUpdate;

    public MainWindow() : this(new SortPreferences(Path.Combine(AppStorage.DirectoryPath, "sort-v1.json")))
    {
    }

    internal MainWindow(SortPreferences sortPreferences)
    {
        InitializeComponent();
        this.sortPreferences = sortPreferences;
        sortColumn = AppsGrid.Columns.Single(column => column.SortMemberPath == nameof(InstalledApp.SizeBytes));
        sortColumn.SortDirection = sortDirection;
        DriveFilter.ItemsSource = new[] { AllDrives, InstalledApp.UnknownDrive };
        DriveFilter.SelectedIndex = 0;
        Closed += (_, _) =>
        {
            StopDetails();
            uninstallWait?.Cancel();
        };
        ready = true;
        ShowResults();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        SearchBox.Focus();
        _ = CheckForUpdateAsync();
        Task restoreSort = RestoreSortAsync();
        Task<DetailsCache?> loadCache = DetailsCache.LoadAsync();
        Task refresh = RefreshAsync();
        detailsCache = await loadCache;
        cacheLoaded = true;
        if (detailsCache is not null && (desktop is not null || packaged is not null))
            CommitInventory();
        UpdateActions();
        await restoreSort;
        await refresh;
    }

    private async Task RestoreSortAsync()
    {
        if (await sortPreferences.LoadAsync() is { } savedSort && !sortChanged &&
            Enum.IsDefined(savedSort.Direction) &&
            AppsGrid.Columns.FirstOrDefault(column => column.SortMemberPath == savedSort.Property) is { } savedColumn)
            SetSort(savedColumn, savedSort.Direction);
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private void Backups_Click(object sender, RoutedEventArgs e)
    {
        new RegistrationBackupsWindow { Owner = this }.ShowDialog();
    }

    private void About_Click(object sender, RoutedEventArgs e) =>
        new AboutWindow { Owner = this }.ShowDialog();

    private async Task CheckForUpdateAsync()
    {
        availableUpdate = await Task.Run(ReleaseUpdates.FindAvailableAsync);
        if (!IsLoaded || availableUpdate is null)
            return;

        UpdateLink.Content = $"Update available · {availableUpdate}";
        UpdateNotice.Visibility = Visibility.Visible;
    }

    private void UpdateLink_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            using var browser = Process.Start(new ProcessStartInfo(ReleaseUpdates.ReleasesUrl) { UseShellExecute = true });
        }
        catch (Win32Exception error)
        {
            ExplorerNotice.Message = $"Windows could not open GitHub Releases. {error.Message}";
        }
    }

    private void DismissUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (availableUpdate is not { } version)
            return;

        ReleaseUpdates.Dismiss(version);
        UpdateNotice.Visibility = Visibility.Collapsed;
    }

    private async void Explorer_Click(object sender, RoutedEventArgs e)
    {
        if (AppsGrid.SelectedItem is not InstalledApp app)
            return;

        ExplorerNotice.Message = "";
        try
        {
            await Task.Run(() =>
            {
                string folder = ExplorerLocation.FindFolder(app) ??
                    throw new IOException("No accessible folder was found in its Windows registration.");

                var command = new ProcessStartInfo(
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
                {
                    UseShellExecute = false
                };
                command.ArgumentList.Add(folder);
                using var explorer = Process.Start(command);
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            ArgumentException or Win32Exception or System.Security.SecurityException)
        {
            ExplorerNotice.Message = $"Could not show {app.Name} in Explorer. {error.Message}";
        }
    }

    private async void Details_Click(object sender, RoutedEventArgs e)
    {
        if (detailsScan is { } pending)
        {
            pending.Cancel();
            UpdateActions();
            return;
        }

        using var scan = new CancellationTokenSource();
        discardDetails = false;
        detailsScan = scan;
        UpdateActions();
        var snapshot = RegisteredApps().ToArray();
        ShowDetailsStatus("Looking for missing drives and sizes…");
        var progress = new Progress<DetailsProgress>(update =>
        {
            if (detailsScan != scan || scan.IsCancellationRequested)
                return;

            if (update.Drives is not null)
                SetInventory(detailsCache?.Apply(update.Drives) ?? update.Drives);

            DetailsStatus.Text = $"Checking folder sizes… {update.Checked:N0} of {snapshot.Length:N0} entries";
        });

        try
        {
            var updated = await InstallDetails.FindMissingAsync(snapshot, progress, scan.Token);
            if (discardDetails)
                return;

            int drivesFound = updated.Count(app => app.InferredDrive is not null) -
                snapshot.Count(app => app.InferredDrive is not null);
            int sizesFound = updated.Count(app => app.SizeBytes is not null) -
                snapshot.Count(app => app.SizeBytes is not null);

            bool canceled = scan.IsCancellationRequested;
            var results = canceled ? detailsCache?.Apply(updated) ?? updated : updated;
            SetInventory(results);

            bool saved = true;
            if (!canceled || drivesFound > 0 || sizesFound > 0)
            {
                detailsCache = DetailsCache.FromScan(results);
                saved = await detailsCache.SaveAsync();
                if (discardDetails)
                    return;
            }

            string result = drivesFound == 0 && sizesFound == 0 ? "No additional details found."
                : $"Found {drivesFound:N0} drive estimates and {sizesFound:N0} folder size estimates.";
            if (!saved)
                result += " The scan results could not be saved.";
            ShowDetailsStatus(canceled ? $"Scan stopped. {result}" : result);
        }
        finally
        {
            detailsScan = null;
            UpdateActions();
        }
    }

    private void StopDetails()
    {
        if (detailsScan is null)
            return;

        discardDetails = true;
        detailsScan.Cancel();
    }

    private void ShowDetailsStatus(string message)
    {
        DetailsStatus.Text = message;
        DetailsStatus.Visibility = Visibility.Visible;
        UIElementAutomationPeer.FromElement(DetailsStatus)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private async void Uninstall_Click(object sender, RoutedEventArgs e)
    {
        if (refreshing || uninstalling || AppsGrid.SelectedItem is not InstalledApp { CanUninstall: true } app)
            return;

        var confirmation = new ConfirmUninstallWindow(app) { Owner = this };
        if (confirmation.ShowDialog() != true)
            return;

        await WaitForUninstallAsync(app);
    }

    private async void RetryAdmin_Click(object sender, RoutedEventArgs e)
    {
        if (refreshing || uninstalling || elevatedRetry is not { } app ||
            (AppsGrid.SelectedItem as InstalledApp)?.Id != app.Id)
            return;

        var confirmation = new ConfirmUninstallWindow(app, elevated: true) { Owner = this };
        if (confirmation.ShowDialog() == true)
            await WaitForUninstallAsync(app, elevated: true);
    }

    private async Task WaitForUninstallAsync(InstalledApp app, bool elevated = false)
    {
        using var wait = new CancellationTokenSource();
        uninstallWait = wait;
        uninstalling = true;
        staleListing = null;
        elevatedRetry = null;
        folderDeletion = null;
        cleanupSuggestedId = null;
        StopDetails();
        UpdateActions();
        ShowUninstallStatus($"Waiting for {app.Name} to finish uninstalling…");

        try
        {
            UninstallResult result = await AppUninstaller.RunAsync(app, wait.Token, elevated).WaitAsync(wait.Token);
            wait.Token.ThrowIfCancellationRequested();
            uninstallWait = null;
            UpdateActions();
            if (result.CanRemoveListing)
                staleListing = app;
            if (result.CanRetryElevated)
                elevatedRetry = app;
            if (result.CanDeleteFolder)
                folderDeletion = app;
            ShowUninstallStatus($"{app.Name} · {result.Message}");
            await RefreshAfterRemovalAsync();
        }
        catch (OperationCanceledException) when (wait.IsCancellationRequested)
        {
            ShowUninstallStatus($"Stopped waiting for {app.Name}. Its uninstaller may still be open.");
        }
        finally
        {
            uninstallWait = null;
            uninstalling = false;
            UpdateActions();
        }
    }

    private async void DeleteFolder_Click(object sender, RoutedEventArgs e)
    {
        if (refreshing || uninstalling || folderDeletion is not { } app ||
            (AppsGrid.SelectedItem as InstalledApp)?.Id != app.Id)
            return;

        uninstalling = true;
        StopDetails();
        UpdateActions();

        try
        {
            string? folder = await InstallFolderDeletion.FindFolderAsync(app);
            if (folder is null)
            {
                ShowUninstallStatus($"{app.Name} · The registered folder could not be safely resolved.");
                return;
            }

            var related = await InstallFolderDeletion.FindRelatedListingsAsync(app, folder);
            if ((AppsGrid.SelectedItem as InstalledApp)?.Id != app.Id)
                return;

            var confirmation = new ConfirmUninstallWindow(app, folder, related) { Owner = this };
            if (confirmation.ShowDialog() != true)
                return;

            folderDeletion = null;
            ShowUninstallStatus($"Checking and deleting {folder}…");
            string result = await InstallFolderDeletion.DeleteAsync(app, folder, related, new WindowInteropHelper(this).Handle);
            if (await ListingCleanup.ReviewAsync(app) is not null)
                cleanupSuggestedId = app.Id;
            ShowUninstallStatus($"{app.Name} · {result}");
            await RefreshAfterRemovalAsync();
        }
        finally
        {
            uninstalling = false;
            UpdateActions();
        }
    }

    private async void CleanupListings_Click(object sender, RoutedEventArgs e)
    {
        if (refreshing || uninstalling ||
            AppsGrid.SelectedItem is not InstalledApp { DesktopKey: { } key } app)
            return;

        uninstalling = true;
        StopDetails();
        UpdateActions();
        try
        {
            CleanupReview? review = await ListingCleanup.ReviewAsync(app);
            if ((AppsGrid.SelectedItem as InstalledApp)?.Id != app.Id)
                return;

            if (review is null)
            {
                ShowUninstallStatus($"{app.Name} · Cleanup requires a missing registered folder on an available local drive and an eligible Windows listing.");
                return;
            }

            var confirmation = new CleanupListingsWindow(review, key) { Owner = this };
            if (confirmation.ShowDialog() != true)
                return;

            cleanupSuggestedId = null;
            ShowUninstallStatus("Backing up the selected Windows listings…");
            string executable = Path.Combine(AppContext.BaseDirectory, $"{typeof(App).Assembly.GetName().Name}.exe");
            CleanupResult result = await ListingCleanup.RemoveAsync(review.Folder, confirmation.SelectedListings, executable);
            ShowUninstallStatus(result.BackupFolder is null ? result.Message : $"{result.Message} {result.BackupFolder}");
            await RefreshAfterRemovalAsync();
        }
        finally
        {
            uninstalling = false;
            UpdateActions();
        }
    }

    private void AppsGrid_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject origin &&
            ItemsControl.ContainerFromElement(AppsGrid, origin) is DataGridRow row)
            row.IsSelected = true;
    }

    private void AppsGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e) =>
        CleanupListingsMenuItem.IsEnabled = !refreshing && !uninstalling &&
            AppsGrid.SelectedItem is InstalledApp { DesktopKey: not null } app &&
            !string.IsNullOrWhiteSpace(app.InstallPath);

    private void StopWaiting_Click(object sender, RoutedEventArgs e) => uninstallWait?.Cancel();

    private async void RemoveListing_Click(object sender, RoutedEventArgs e)
    {
        if (refreshing || uninstalling || staleListing is not { } app ||
            (AppsGrid.SelectedItem as InstalledApp)?.Id != app.Id)
            return;

        var confirmation = new ConfirmUninstallWindow(app, listingOnly: true) { Owner = this };
        if (confirmation.ShowDialog() != true)
            return;

        uninstalling = true;
        staleListing = null;
        StopDetails();
        UpdateActions();

        try
        {
            string result = await StaleListing.RemoveAsync(app);
            ShowUninstallStatus($"{app.Name} · {result}");
            await RefreshAfterRemovalAsync();
        }
        finally
        {
            uninstalling = false;
            UpdateActions();
        }
    }

    private void ShowUninstallStatus(string message) => UninstallNotice.Message = message;

    private void UninstallNotice_Dismissed(object? sender, EventArgs e)
    {
        staleListing = null;
        elevatedRetry = null;
        folderDeletion = null;
        cleanupSuggestedId = null;
        UpdateActions();
    }

    private async Task RefreshAfterRemovalAsync()
    {
        // A manual refresh can start before the vendor finishes. Take a fresh inventory afterward.
        if (inventoryRefresh is { IsCompleted: false } pending)
            await pending;

        await RefreshAsync(afterRemoval: true);
    }

    private Task RefreshAsync(bool afterRemoval = false)
    {
        if (uninstalling && uninstallWait is null && !afterRemoval)
            return Task.CompletedTask;
        if (inventoryRefresh is { IsCompleted: false } pending)
            return pending;

        return inventoryRefresh = ScanInventoryAsync();
    }

    private async Task ScanInventoryAsync()
    {
        refreshing = true;
        StopDetails();
        DetailsStatus.Visibility = Visibility.Collapsed;
        UpdateActions();
        UpdateStatus(AppsGrid.Items.Count);

        try
        {
            Task<InventoryResult> desktopTask = InventoryReader.ReadDesktopAsync();
            Task<InventoryResult> packagedTask = InventoryReader.ReadPackagedAsync();

            if (!hasScanned)
            {
                Task<InventoryResult> first = await Task.WhenAny(desktopTask, packagedTask);
                if (first == desktopTask)
                    desktop = await desktopTask;
                else
                    packaged = await packagedTask;
                CommitInventory();
            }

            desktop = await desktopTask;
            packaged = await packagedTask;
            hasScanned = true;
            CommitInventory();
        }
        finally
        {
            refreshing = false;
            UpdateActions();
            UpdateStatus(AppsGrid.Items.Count);
        }
    }

    private void CommitInventory()
    {
        string warning = string.Join(Environment.NewLine,
            (desktop?.Warnings ?? []).Concat(packaged?.Warnings ?? []));
        if (warning != lastInventoryWarning)
        {
            lastInventoryWarning = warning;
            InventoryNotice.Message = warning;
        }
        var apps = RegisteredApps();
        SetInventory(detailsCache?.Apply(apps) ?? apps.ToArray());
    }

    private IEnumerable<InstalledApp> RegisteredApps() =>
        (desktop?.Apps ?? []).Concat(packaged?.Apps ?? []);

    private void SetInventory(InstalledApp[] apps)
    {
        var selection = AppsGrid.SelectedItem as InstalledApp;
        index = new AppIndex(apps);
        UpdateDrives(apps);
        ShowResults();
        if (selection is not null)
        {
            AppsGrid.SelectedItem = AppsGrid.Items.Cast<InstalledApp>()
                .FirstOrDefault(app => app.Id == selection.Id);
        }
    }

    private void Search_Changed(object sender, RoutedEventArgs e)
    {
        if (ready && !updatingFilters)
            ShowResults();
    }

    private void AppsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ready)
            UpdateActions();
    }

    private void UpdateActions()
    {
        RefreshButton.IsEnabled = !refreshing && (!uninstalling || uninstallWait is not null);
        DetailsButton.IsEnabled = hasScanned && cacheLoaded && !refreshing && !uninstalling &&
            detailsScan?.IsCancellationRequested != true;
        DetailsButton.Content = detailsScan is null
            ? detailsCache is null ? "Find missing details" : "Refresh missing details"
            : detailsScan.IsCancellationRequested ? "Canceling…" : "Cancel details scan";
        UninstallButton.IsEnabled = !refreshing && !uninstalling &&
            AppsGrid.SelectedItem is InstalledApp { CanUninstall: true };
        ExplorerButton.IsEnabled = AppsGrid.SelectedItem is InstalledApp app &&
            (app.DesktopKey is not null || app.InstallPath is { } folder && Path.IsPathFullyQualified(folder));
        StopWaitingButton.Visibility = uninstallWait is not null ? Visibility.Visible : Visibility.Collapsed;
        RemoveListingButton.Visibility = !refreshing && !uninstalling && staleListing is not null &&
            (AppsGrid.SelectedItem as InstalledApp)?.Id == staleListing.Id
            ? Visibility.Visible : Visibility.Collapsed;
        RetryAdminButton.Visibility = !refreshing && !uninstalling && elevatedRetry is not null &&
            (AppsGrid.SelectedItem as InstalledApp)?.Id == elevatedRetry.Id
            ? Visibility.Visible : Visibility.Collapsed;
        DeleteFolderButton.Visibility = !refreshing && !uninstalling && folderDeletion is not null &&
            (AppsGrid.SelectedItem as InstalledApp)?.Id == folderDeletion.Id
            ? Visibility.Visible : Visibility.Collapsed;
        CleanupListingsButton.Visibility = !refreshing && !uninstalling && cleanupSuggestedId is not null &&
            (AppsGrid.SelectedItem as InstalledApp)?.Id == cleanupSuggestedId
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateDrives(IEnumerable<InstalledApp> apps)
    {
        string selected = DriveFilter.SelectedItem as string ?? AllDrives;
        var drives = apps.Select(app => app.Drive)
            .Append(selected)
            .Where(drive => drive != AllDrives && drive != InstalledApp.UnknownDrive)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

        updatingFilters = true;
        DriveFilter.ItemsSource = new[] { AllDrives }.Concat(drives).Append(InstalledApp.UnknownDrive).ToArray();
        DriveFilter.SelectedItem = selected;
        updatingFilters = false;
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        SearchBox.Focus();
    }

    private void ShowResults()
    {
        AppSource? source = SourceFilter.SelectedIndex switch
        {
            1 => AppSource.Desktop,
            2 => AppSource.Packaged,
            _ => null
        };
        ClearSearchButton.IsEnabled = SearchBox.Text.Length > 0;
        string? drive = DriveFilter.SelectedItem as string;
        var results = index.Search(SearchBox.Text, source, drive == AllDrives ? null : drive);
        ICollectionView view = new ListCollectionView(results);
        AppsGrid.ItemsSource = view;
        // DataGrid clears sort descriptions during an ItemsSource change.
        ApplySort(view);
        sortColumn.SortDirection = sortDirection;
        UpdateStatus(results.Length);
    }

    private void UpdateStatus(int resultCount)
    {
        EmptyText.Visibility = resultCount == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = !hasScanned && index.Count == 0
            ? "Reading installed apps…"
            : index.Count == 0 ? "No installed apps found" : "No apps match your search";

        string count = resultCount == index.Count ? $"{index.Count:N0} apps" :
            $"{resultCount:N0} of {index.Count:N0} apps";
        StatusText.Text = refreshing ? $"{count}  ·  Reading inventory…" : count;
        UIElementAutomationPeer.FromElement(StatusText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void AppsGrid_Sorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        DataGridColumn column = e.Column;
        bool descending = sortColumn == column && sortDirection == ListSortDirection.Ascending;
        sortChanged = true;
        SetSort(column, descending ? ListSortDirection.Descending : ListSortDirection.Ascending);
        sortPreferences.Save(new SortPreferences.Choice(column.SortMemberPath, sortDirection));
    }

    private void SetSort(DataGridColumn column, ListSortDirection direction)
    {
        sortColumn.SortDirection = null;
        sortColumn = column;
        sortDirection = direction;
        sortColumn.SortDirection = direction;
        if (AppsGrid.ItemsSource is ICollectionView view)
            ApplySort(view);
    }

    private void ApplySort(ICollectionView view)
    {
        using (view.DeferRefresh())
        {
            view.SortDescriptions.Clear();
            // The index already supplies the default name order.
            if (sortColumn.SortMemberPath != nameof(InstalledApp.Name) ||
                sortDirection != ListSortDirection.Ascending)
            {
                view.SortDescriptions.Add(new(sortColumn.SortMemberPath, sortDirection));
            }
        }
    }

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            SearchBox.Focus();
            SearchBox.SelectAll();
        }
        else if (e.Key == Key.Escape && SearchBox.IsKeyboardFocusWithin)
        {
            e.Handled = true;
            SearchBox.Clear();
        }
        else if (e.Key == Key.F5 && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            await RefreshAsync();
        }
    }
}
