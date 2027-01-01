using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace InternalAssetLibrary.Client.Controls;

public sealed class WindowPinButton : Button
{
    private Window? _window;

    public WindowPinButton()
    {
        Focusable = false;
        Content = new PathIcon
        {
            Width = 14, Height = 14,
            Data = Geometry.Parse("M8,1 L16,1 L16,3 L14,4 L14,9 L18,13 L18,15 L13,15 L13,22 L11,24 L11,15 L6,15 L6,13 L10,9 L10,4 L8,3 Z")
        };
        Click += (_, e) =>
        {
            if (_window is not null) _window.Topmost = !_window.Topmost;
            e.Handled = true;
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this) as Window;
        IsVisible = _window is MainWindow or AssetSearchWindow;
        if (_window is not null) _window.PropertyChanged += WindowChanged;
        UpdateState();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_window is not null) _window.PropertyChanged -= WindowChanged;
        _window = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void WindowChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.TopmostProperty) UpdateState();
    }

    private void UpdateState()
    {
        Classes.Set("pinned", _window?.Topmost == true);
        var label = _window?.Topmost == true ? "取消置顶" : "置顶窗口";
        ToolTip.SetTip(this, label);
        Avalonia.Automation.AutomationProperties.SetName(this, label);
    }
}
