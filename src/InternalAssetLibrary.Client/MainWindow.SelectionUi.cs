using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using InternalAssetLibrary.Client.Services;

namespace InternalAssetLibrary.Client;

public sealed partial class MainWindow
{
    private bool _updatingSelectionActions;

    private int _checkedLocalCount;
    private int _checkedCloudCount;

    private int CurrentDetailSelectionCount() => _searchDetailSelection ? 1 : _activePage switch
    {
        "local" when _isLocalBatchMode => _checkedLocalCount,
        "local" => _selectedLocalAsset is null ? 0 : 1,
        "shared" when _checkedCloudCount > 0 => _checkedCloudCount,
        "shared" => _selectedCloudAsset is null ? 0 : 1,
        _ => 0
    };

    private void UpdateSelectionActions()
    {
        if (_updatingSelectionActions) return;
        _updatingSelectionActions = true;
        try
        {
            var count = CurrentDetailSelectionCount();
            UpdateBrowserPlaybackBar();
            UpdateDetailMediaLayout();
            var editable = _selectedLocalAsset?.MediaType is InternalAssetLibrary.Client.Core.LocalAssets.LocalMediaType.Audio or InternalAssetLibrary.Client.Core.LocalAssets.LocalMediaType.Video ||
                _selectedCloudAsset?.Asset.Category is InternalAssetLibrary.Client.Core.Http.ApiAssetCategory.Bgm or InternalAssetLibrary.Client.Core.Http.ApiAssetCategory.SoundEffect or InternalAssetLibrary.Client.Core.Http.ApiAssetCategory.Video;
            UiLocalization.SetContent(DragAssetButton, _selectedCloudAsset is not null && editable ? "裁剪云端素材" : editable ? "在编辑器中打开" : "在播放器中打开");
            var newlyShown = count > 0 && !DetailExpandButton.IsVisible && !CloudDetailExpandButton.IsVisible;
            DetailExpandButton.IsVisible = count > 0 && _activePage == "local";
            CloudDetailExpandButton.IsVisible = count > 0 && _activePage == "shared";
            DetailExpandButton.IsEnabled = CloudDetailExpandButton.IsEnabled = count == 1;
            ToolTip.SetTip(DetailExpandButton, UiLocalization.Text(count > 1 ? "请单选后查看详情" : "打开素材详情"));
            ToolTip.SetTip(CloudDetailExpandButton, ToolTip.GetTip(DetailExpandButton));
            ArrangeCloudToolbar();
            if (newlyShown) Dispatcher.UIThread.Post(BringDetailSelectionIntoView, DispatcherPriority.Loaded);
            if (count != 1 && _isDetailSidebarExpanded)
            {
                _isDetailSidebarExpanded = false;
                UpdateDetailSidebarLayout(_activePage is "local" or "shared");
            }
        }
        finally { _updatingSelectionActions = false; }
    }

    private void BringDetailSelectionIntoView()
    {
        if (_selectedLocalAsset is { } local) _localViewport.Reveal(VisibleLocalAssets.IndexOf(local));
        if (_selectedCloudAsset is { } cloud) _cloudViewport.Reveal(VisibleCloudAssets.IndexOf(cloud));
    }

    private bool TrySelectSingleDetailAsset()
    {
        if (_searchDetailSelection) return true;
        if (CurrentDetailSelectionCount() != 1) return false;
        if (_activePage == "local" && _isLocalBatchMode) SelectLocalAsset(SelectedLocalBatchAssets().Single());
        else if (_activePage == "shared" && VisibleCloudAssets.Any(item => item.IsSelected)) SelectCloudAsset(VisibleCloudAssets.Single(item => item.IsSelected));
        return true;
    }

    private void UpdateAccountVisuals()
    {
        var displayName = _currentUser is null ? "" : string.IsNullOrWhiteSpace(_currentUser.DisplayName) ? _currentUser.Username : _currentUser.DisplayName;
        var hasAvatar = CurrentUserAvatarImage.IsVisible && CurrentUserAvatarImage.Source is not null;
        CurrentUserInitial.Text = displayName.Length == 0 ? "" : displayName[..1].ToUpperInvariant();
        CurrentUserInitial.IsVisible = !hasAvatar && displayName.Length > 0;
        DefaultUserGlyph.IsVisible = !hasAvatar && displayName.Length == 0;
        CurrentDisplayName.Text = displayName.Length == 0 ? UiLocalization.Text("用户中心") : displayName;
        UiLocalization.SetText(ModeStatusText, _currentUser is null ? "本地模式" : "云端已登录");
        ToolTip.SetTip(CurrentUserAvatarButton, _currentUser is null
            ? UiLocalization.Text("用户中心 / 个人主页")
            : displayName + " · @" + _currentUser.Username + " · " + UiLocalization.Text("个人主页"));
    }

    private ContextMenu CreateLocalBatchContextMenu() => CreateBatchContextMenu(SelectedLocalBatchAssets().Length,
        ("批量另存为", BatchSaveLocalAssetsButton), ("批量加标签", BatchTagLocalAssetsButton),
        ("批量重命名", BatchRenameLocalAssetsButton), ("批量删除", BatchRecycleLocalAssetsButton));

    private ContextMenu CreateCloudBatchContextMenu(bool onlyHidden = false)
    {
        (string Label, Button Action)[] actions =
        [
            ("准备到本地", BatchPrepareCloudAssetsButton), ("批量下载", BatchDownloadCloudAssetsButton),
            ("批量加标签", BatchTagCloudAssetsButton), ("批量移动到文件夹", BatchMoveCloudAssetsButton),
            ("批量移至回收站", BatchRecycleCloudAssetsButton)
        ];
        return CreateBatchContextMenu(VisibleCloudAssets.Count(item => item.IsSelected),
            onlyHidden ? actions.Where(item => !item.Action.IsVisible).ToArray() : actions);
    }

    private static ContextMenu CreateBatchContextMenu(int count, params (string Label, Button Action)[] actions)
    {
        var items = new List<object> { new MenuItem { Header = string.Format(UiLocalization.Text("已选 {0} 项"), count), IsEnabled = false }, new Separator() };
        foreach (var (label, action) in actions)
        {
            var item = new MenuItem { Header = UiLocalization.Text(label), IsEnabled = action.IsEnabled };
            item.Click += (_, _) => { if (action.IsEnabled) action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); };
            items.Add(item);
        }
        return new ContextMenu { ItemsSource = items };
    }

    private void OpenBoundedAssetMenu(ContextMenu menu, Control target, ContextRequestedEventArgs args)
    {
        var point = args.TryGetPosition(this, out var position)
            ? position
            : target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), this) ?? new Point(12, 12);
        menu.MaxWidth = Math.Max(160, ClientSize.Width - 24);
        menu.MaxHeight = Math.Max(120, ClientSize.Height - 24);
        menu.Placement = PlacementMode.Custom;
        menu.CustomPopupPlacementCallback = placement =>
        {
            var x = Math.Clamp(point.X, 8, Math.Max(8, ClientSize.Width - placement.PopupSize.Width - 8));
            var y = Math.Clamp(point.Y, 8, Math.Max(8, ClientSize.Height - placement.PopupSize.Height - 8));
            placement.AnchorRectangle = new Rect(new Point(x, y), new Size(1, 1));
            placement.Anchor = PopupAnchor.TopLeft;
            placement.Gravity = PopupGravity.BottomRight;
            placement.Offset = default;
        };
        menu.PlacementTarget = this;
        menu.Open(target);
    }
}
