using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace InternalAssetLibrary.Client;

public sealed partial class MainWindow
{
    private const double CompactWindowWidth = 900;
    private bool IsCompactWindow => Bounds.Width is > 0 and < CompactWindowWidth || Bounds.Height is > 0 and < 620;
    private readonly List<(Panel Parent, Control Child)> _compactFilterParents = [];
    private bool _filtersInFlyouts;

    private void UpdateCompactWorkspace()
    {
        var compact = IsCompactWindow;
        Classes.Set("compact", compact);
        UpdateBrowserTools();
        AccountToolbarGroup.IsVisible = !compact;
        CompactMoreActions.IsVisible = compact;
        CompactLibraryActions.IsVisible = _activePage == "local";
        CompactUploadShortcut.IsVisible = _activePage != "shared";
        foreach (var button in new[] { TransfersHubButton, PlayerNav }) button.IsVisible = !compact;
        NavigationSidebar.Margin = compact ? new Thickness(8, 4, 8, 0) : new Thickness(10, 5, 10, 0);
        NavigationSidebar.Padding = compact ? new Thickness(8, 2) : new Thickness(9, 3);
        var cloud = _activePage == "shared";
        ToolbarUploadButton.IsVisible = SettingsNav.IsVisible = !compact && !cloud;
        CloudSettingsShortcut.IsVisible = cloud && !compact;
        LocalPageHeader.IsVisible = !compact;
        ArrangeCloudToolbar();
        CompactLocalFilterButton.IsVisible = compact;

        if (_filtersInFlyouts != compact)
        {
            if (compact)
            {
                PutFiltersInFlyout(CompactLocalFilterButton, LocalCategoryFilterPanel, LocalSortFilter, LocalTagFilterPanel, LocalDateFilterPanel);
            }
            else
            {
                CompactLocalFilterButton.Flyout?.Hide();
                CompactLocalFilterButton.Flyout = null;
                foreach (var (parent, child) in _compactFilterParents)
                {
                    if (child.Parent is Panel temporary) temporary.Children.Remove(child);
                    parent.Children.Add(child);
                }
                _compactFilterParents.Clear();
            }
            _filtersInFlyouts = compact;
        }
        LocalTagFilterPanel.IsVisible = LocalDateFilterPanel.IsVisible = compact || _localFiltersExpanded;
        LocalSortFilter.IsVisible = true;
        ArrangeCompactSearch(LocalSearchFilterRow, LocalSearchBox, compact);
    }

    private void PutFiltersInFlyout(Button button, params Control[] controls)
    {
        var panel = new StackPanel { Spacing = 10, Width = 300 };
        foreach (var control in controls)
        {
            if (control.Parent is not Panel parent) continue;
            _compactFilterParents.Add((parent, control));
            parent.Children.Remove(control);
            panel.Children.Add(control);
        }
        button.Flyout = new Flyout
        {
            Content = new ScrollViewer { Content = panel, MaxHeight = Math.Max(120, Math.Min(400, Bounds.Height - 120)) }
        };
    }

    private static void ArrangeCompactSearch(Grid row, Control search, bool compact)
    {
        if (!compact)
        {
            row.RowSpacing = 8;
            row.Margin = new Thickness(0, 3, 0, 5);
            return;
        }
        row.ColumnDefinitions = new ColumnDefinitions("*,Auto");
        row.RowDefinitions = new RowDefinitions("Auto");
        row.RowSpacing = 0;
        row.Margin = new Thickness(0, 2, 0, 6);
        Grid.SetColumnSpan(search, 1);
    }

    private void CompactRefresh_OnClick(object? sender, RoutedEventArgs e)
    {
        CloseToolbarFlyouts();
        if (_activePage == "shared") RefreshCloud_OnClick(sender, e); else RefreshLocal_OnClick(sender, e);
    }
    private void CompactCreateFolder_OnClick(object? sender, RoutedEventArgs e)
    {
        CloseToolbarFlyouts();
        if (_activePage == "shared") CreateCloudFolder_OnClick(sender, e); else AddFolder_OnClick(sender, e);
    }
    private void CompactSelection_OnClick(object? sender, RoutedEventArgs e)
    {
        CloseToolbarFlyouts();
        if (_activePage == "shared")
        {
            if (_cloudCategoryFilterIndex == 5) CloudLutSelectAll_OnChanged(CloudLutSelectAllCheckBox, e);
            else CloudSelectAll_OnChanged(CloudSelectAllCheckBox, e);
        }
        else
        {
            LocalBatchModeButton.IsChecked = !_isLocalBatchMode;
            LocalBatchMode_OnClick(LocalBatchModeButton, e);
        }
    }
}
