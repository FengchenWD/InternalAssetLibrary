using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using InternalAssetLibrary.Client.ViewModels;
using InternalAssetLibrary.Client.Services;

namespace InternalAssetLibrary.Client;

public sealed partial class MainWindow
{
    private Control? _pressedFolderRow;
    private Avalonia.Point _pressedFolderPoint;

    private void FolderSidebarNode_OnPointerPressed(object? sender, PointerPressedEventArgs args)
    {
        _pressedFolderRow = sender is Control row &&
            (args.GetCurrentPoint(row).Properties.IsLeftButtonPressed || args.Pointer.Type == PointerType.Touch)
            ? row : null;
        if (_pressedFolderRow is not null) _pressedFolderPoint = args.GetPosition(_pressedFolderRow);
    }

    private void FolderSidebarNode_OnPointerReleased(object? sender, PointerReleasedEventArgs args)
    {
        var pressedRow = _pressedFolderRow;
        _pressedFolderRow = null;
        if (sender is not Control row ||
            !ReferenceEquals(row, pressedRow) || FileDragService.PastThreshold(_pressedFolderPoint, args.GetPosition(row)) ||
            args.InitialPressMouseButton != MouseButton.Left && args.Pointer.Type != PointerType.Touch ||
            !new Avalonia.Rect(row.Bounds.Size).Contains(args.GetPosition(row)) ||
            row.FindAncestorOfType<TreeViewItem>() is not { } item)
            return;

        // Selection/navigation keeps its existing TreeView handler. Only this
        // item's expansion changes, never ExpandSubTree or descendant states.
        item.IsSelected = true;
        var hasChildren = row.DataContext switch
        {
            CloudFolderNodeViewModel cloud => cloud.Children.Count > 0,
            LocalFolderNodeViewModel local => local.Children.Count > 0,
            _ => false
        };
        if (hasChildren) item.SetCurrentValue(TreeViewItem.IsExpandedProperty, !item.IsExpanded);
        args.Handled = true;
    }

    private void FolderSidebarNode_OnDoubleTapped(object? sender, TappedEventArgs args) =>
        args.Handled = true; // Pointer release already toggled once per click.
}
