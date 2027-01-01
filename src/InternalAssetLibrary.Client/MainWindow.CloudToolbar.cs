using Avalonia.Controls;
using Avalonia.Interactivity;
using InternalAssetLibrary.Client.Services;

namespace InternalAssetLibrary.Client;

public sealed partial class MainWindow
{
    private bool _allCloudAssets = true;
    private string[] _activeCloudTags = [];
    private bool _searchChildren = true;
    private DateTime? _cloudFrom, _cloudTo;

    private void ArrangeCloudToolbar()
    {
        if (!IsInitialized || CloudPageHeader is null || _activePage != "shared") return;
        var width = SharedPage.Bounds.Width;
        var small = width < 730;
        var narrow = width < 490;
        var lut = _cloudCategoryFilterIndex == 5;
        var signedIn = _currentUser is not null;
        var batch = lut ? CloudLutViewModePanel.IsVisible : CloudBatchToolbar.IsVisible;
        CloudPickAllLuts.IsVisible = lut && CloudLutSelectAllCheckBox.IsEnabled;
        CloudLutBatchCancel.IsEnabled = !_isCloudLutBatchOperationRunning;
        var canUpload = signedIn && HasCurrentUserPermission("assets.upload");
        CloudPageHeader.IsVisible = signedIn;
        CloudSearchFilterRow.IsVisible = signedIn;
        CloudLocation.IsVisible = CloudPageActions.IsVisible = !batch;
        CloudUploadFiles.IsVisible = canUpload && (!narrow || lut);
        CloudUploadFolder.IsVisible = canUpload && !narrow && !lut;
        CloudUploadMenu.IsVisible = canUpload && narrow && !lut;
        CloudUploadFiles.IsEnabled = CloudUploadMenu.IsEnabled = CloudUploadFolder.IsEnabled =
            ToolbarUploadButton.IsEnabled && !_isCloudBatchOperationRunning;
        UiLocalization.SetText(CloudUploadLabel, lut ? "上传 LUT" : "上传文件");
        Avalonia.Automation.AutomationProperties.SetName(CloudUploadFiles, CloudUploadLabel.Text);
        CloudDetailExpandButton.IsVisible = !lut && CloudDetailExpandButton.IsEnabled;
        CloudFilterToggleButton.IsVisible = !lut;
        CloudCategoryFilterPanel.IsVisible = !small;
        CloudTypeMenu.IsVisible = small;
        CloudTypeMenu.Content = UiLocalization.Text(_cloudCategoryFilterIndex switch
        {
            1 or 2 => "音频", 3 => "视频", 4 => "图片", 5 => "LUT", _ => "全部"
        }) + " ▾";
        CloudSortFilter.Width = narrow ? 95 : 124;
        CloudSearchBox.MinWidth = 0;
        CloudBatchCancel.IsEnabled = !_isCloudBatchOperationRunning;
        BatchDownloadCloudAssetsButton.IsVisible = !narrow;
        BatchPrepareCloudAssetsButton.IsVisible = !small;
        BatchMoveCloudAssetsButton.IsVisible = BatchTagCloudAssetsButton.IsVisible = !small;
        BatchRecycleCloudAssetsButton.IsVisible = false;
        CloudRecursiveSearchToggle.IsVisible = !_allCloudAssets;
        var count = (_activeCloudTags.Length > 0 ? 1 : 0) + (_cloudFrom != null || _cloudTo != null ? 1 : 0)
                    + (!_allCloudAssets && !_searchChildren ? 1 : 0);
        CloudFilterToggleButton.Content = UiLocalization.Text("筛选") + (count > 0 ? $" {count}" : "");
        CloudFilterToggleButton.Classes.Set("selected", count > 0);
        UpdateCloudDirectoryHeader();
    }

    private void CloudPathMenu_OnClick(object? sender, RoutedEventArgs args)
    {
        var parents = new Stack<MenuItem>();
        var seen = new HashSet<Guid>();
        var id = _selectedCloudFolderId;
        while (id is Guid current && seen.Add(current) && _cloudFolders.FirstOrDefault(f => f.Id == current) is { } folder)
        {
            var target = folder.Id;
            var entry = new MenuItem { Header = folder.Name, IsEnabled = target != _selectedCloudFolderId };
            entry.Click += (_, _) => SelectCloudFolder(target, true);
            parents.Push(entry);
            id = folder.ParentId;
        }
        var root = new MenuItem { Header = UiLocalization.Text("根目录") };
        root.Click += CloudRoot_OnClick;
        parents.Push(root);
        new ContextMenu { ItemsSource = parents.ToArray() }.Open(CloudPathMenu);
    }

    private void CloudTypeMenu_OnClick(object? sender, RoutedEventArgs args)
    {
        var menu = new List<MenuItem>();
        foreach (var button in new[] {CloudAllCategoryButton, CloudBgmCategoryButton, CloudVideoCategoryButton, CloudImageCategoryButton, CloudLutCategoryButton})
        {
            var item = new MenuItem { Header = button.Content };
            item.Click += (_, _) => CloudCategoryQuickFilter_OnClick(button, args);
            menu.Add(item);
        }
        new ContextMenu { ItemsSource = menu }.Open(CloudTypeMenu);
    }

    private void CloudBatchMore_OnClick(object? sender, RoutedEventArgs args) =>
        CreateCloudBatchContextMenu(onlyHidden: true).Open(CloudBatchMore);

    private void CloudBatchCancel_OnClick(object? sender, RoutedEventArgs args) => ClearBrowserChecks();

    private void RefreshCloudFromMenu_OnClick(object? sender, RoutedEventArgs args)
    {
        CloudActionsMenu.Flyout?.Hide();
        RefreshCloud_OnClick(sender, args);
    }

    private void CloudSelectAllFromMenu_OnClick(object? sender, RoutedEventArgs args)
    {
        CloudActionsMenu.Flyout?.Hide();
        if (_cloudCategoryFilterIndex == 5) CloudLutSelectAll_OnChanged(sender, args);
        else CloudSelectAll_OnChanged(sender, args);
    }

    private void CloudLutBatchCancel_OnClick(object? sender, RoutedEventArgs args)
    {
        _isUpdatingCloudLutSelection = true;
        try
        {
            foreach (var item in SharedCloudLuts) item.IsSelected = false;
        }
        finally { _isUpdatingCloudLutSelection = false; }
        UpdateCloudLutSelectionState();
    }

    private void OpenCloudFilters(object? sender, EventArgs args)
    {
        CloudDateError.IsVisible = false;
        CloudRecursiveSearchToggle.IsChecked = _searchChildren;
        CloudFromDateFilter.SelectedDate = _cloudFrom;
        CloudToDateFilter.SelectedDate = _cloudTo;
        foreach (var tag in CloudTagFilters)
            tag.IsSelected = tag.IsAll ? _activeCloudTags.Length == 0 : _activeCloudTags.Contains(tag.Name, StringComparer.OrdinalIgnoreCase);
        UpdateCloudTagFilterLabel();
    }

    private void ResetCloudFilters(object? sender, RoutedEventArgs args)
    {
        SelectCloudTags(null);
        CloudFromDateFilter.SelectedDate = CloudToDateFilter.SelectedDate = null;
        CloudRecursiveSearchToggle.IsChecked = true;
        ApplyCloudFilters(sender, args);
    }

    private void ApplyCloudFilters(object? sender, RoutedEventArgs args)
    {
        CloudDateError.IsVisible = CloudFromDateFilter.SelectedDate > CloudToDateFilter.SelectedDate;
        if (CloudDateError.IsVisible) return;
        _searchChildren = CloudRecursiveSearchToggle.IsChecked == true;
        _cloudFrom = CloudFromDateFilter.SelectedDate;
        _cloudTo = CloudToDateFilter.SelectedDate;
        _activeCloudTags = CloudTagFilters.Where(t => !t.IsAll && t.IsSelected).Select(t => t.Name).ToArray();
        CloudFilterToggleButton.Flyout?.Hide();
        ArrangeCloudToolbar();
        RefreshCloudAssetsForFilterChange();
    }
}
