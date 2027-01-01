using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using InternalAssetLibrary.Client.Core.Http;
using InternalAssetLibrary.Client.Services;

namespace InternalAssetLibrary.Client;

public sealed partial class MainWindow
{
    private void ToolbarUpload_OnClick(object? sender, RoutedEventArgs eventArgs)
    {
        NavigateTo("shared");
        ChooseCloudUpload_OnClick(sender, eventArgs);
    }

    private void CloseToolbarFlyouts()
    {
        TransfersHubButton.Flyout?.Hide();
        MoreToolsButton.Flyout?.Hide();
    }

    private void UpdateToolbarSelection()
    {
        LocalNav.Classes.Set("selected", _activePage == "local");
        SharedNav.Classes.Set("selected", _activePage == "shared");
        TransfersHubButton.Classes.Set("selected", _activePage is "transfers" or "recycle");
        CurrentUserAvatarButton.Classes.Set("selected", _activePage is "users" or "profile");
        MoreToolsButton.Classes.Set("selected", _activePage == "admin");
        PlayerNav.Classes.Set("selected", _activePage is "player" or "editor");
        UserCenterToolbar.IsVisible = _activePage is "users" or "profile";
        UpdateAccountVisuals();
        UpdateSelectionActions();
        UpdateToolbarLayout();
        UpdateAssetFilterLayout();
    }

    private void UpdateToolbarLayout()
    {
        // 移动整组而非隐藏入口；更窄或文字变长时，WrapPanel仍可继续换行。
        var compact = Bounds.Width < (_activePage == "shared" ? 960 : 1130);
        var twoRows = false; // Narrow mode keeps source tabs and an overflow menu on one line.
        foreach (var entry in new[] { (ToolbarUploadButton,"↑ 上传","↑"),(TransfersHubButton,"传输与回收站","⇅"),(PlayerNav,"播放器","▶"),(SettingsNav,"设置","⚙"),(MoreToolsButton,"更多","⋯") })
        {
            entry.Item1.Content = compact && _activePage != "shared" && entry.Item1 != ToolbarUploadButton && entry.Item1 != TransfersHubButton
                ? entry.Item3 : UiLocalization.Text(entry.Item2);
            ToolTip.SetTip(entry.Item1, UiLocalization.Text(entry.Item2));
            Avalonia.Automation.AutomationProperties.SetName(entry.Item1, UiLocalization.Text(entry.Item2));
            entry.Item1.Padding = new Thickness(compact ? 9 : 10,7);
        }
        CurrentDisplayName.IsVisible = !compact;
        Grid.SetRow(PrimaryToolbar, twoRows ? 1 : 0);
        Grid.SetColumn(PrimaryToolbar, twoRows ? 0 : 1);
        Grid.SetColumnSpan(PrimaryToolbar, twoRows ? 3 : 1);
        PrimaryToolbar.HorizontalAlignment = twoRows ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        PrimaryToolbar.Margin = new Thickness(0, twoRows ? 6 : 0, 0, 0);
        WorkspacePages.Margin = Bounds.Width < 820 ? new Thickness(6, 4, 6, 4) : new Thickness(10, 5, 10, 6);
    }

    private void UpdateAssetFilterLayout()
    {
        ArrangeAssetFilters(LocalSearchFilterRow, LocalSearchBox, LocalCategoryFilterPanel, LocalSortFilter, LocalPage.Bounds.Width);
        ArrangePageActions(LocalPageHeader, LocalPageActions, LocalPage.Bounds.Width);
        UpdateCompactWorkspace();
    }

    private static void ArrangePageActions(Grid header, Control actions, double availableWidth)
    {
        var narrow = availableWidth > 0 && availableWidth < 780;
        Grid.SetRow(actions, narrow ? 1 : 0);
        Grid.SetColumn(actions, narrow ? 0 : 1);
        Grid.SetColumnSpan(actions, narrow ? 2 : 1);
        actions.Margin = new Thickness(0, narrow ? 6 : 0, 0, 0);
        if (header.Children.FirstOrDefault() is Control title) Grid.SetColumnSpan(title, narrow ? 2 : 1);
    }

    private static void ArrangeAssetFilters(Grid row, Control search, Control categories, Control sort, double availableWidth)
    {
        var narrow = availableWidth is > 0 and < 720;
        var stacked = availableWidth is > 0 and < 540;
        var count = stacked ? 1 : narrow ? 2 : 3;
        if (row.ColumnDefinitions.Count != count)
        {
            row.ColumnDefinitions = new ColumnDefinitions(stacked ? "*" : narrow ? "*,Auto" : "*,Auto,Auto");
        }
        Grid.SetColumnSpan(search, narrow && !stacked ? 2 : 1);
        Grid.SetRow(categories, narrow ? 1 : 0);
        Grid.SetColumn(categories, narrow ? 0 : 1);
        Grid.SetRow(sort, stacked ? 2 : narrow ? 1 : 0);
        Grid.SetColumn(sort, stacked ? 0 : narrow ? 1 : 2);
        if (row.RowDefinitions.Count != (stacked ? 3 : 2)) row.RowDefinitions = new RowDefinitions(stacked ? "Auto,Auto,Auto" : "Auto,Auto");
    }

    private void UpdateLocalBreadcrumb()
    {
        var folder = _catalog.Folders.FirstOrDefault(item => item.Id == _selectedLocalFolderId);
        var path = folder is null ? "" : Path.GetFileName(Path.TrimEndingDirectorySeparator(folder.Path));
        if (!string.IsNullOrEmpty(_selectedLocalRelativeDirectoryPath))
        {
            path += " / " + _selectedLocalRelativeDirectoryPath.Replace('\\', '/');
        }
        LocalBreadcrumbText.Text = path.Length == 0 ? UiLocalization.Text("全部文件夹") : path;
        ToolTip.SetTip(LocalBreadcrumbText, LocalBreadcrumbText.Text);
    }

    private string BuildCloudAssetFolderPath(ApiAsset asset) => asset.FolderId is null
        ? UiLocalization.Text("云端素材") + " / " + UiLocalization.Text("根目录")
        : _cloudFolders.Any(folder => folder.Id == asset.FolderId)
            ? BuildCloudFolderBreadcrumb(asset.FolderId)
            : UiLocalization.Text("文件夹路径未加载");
}
