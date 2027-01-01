using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.Threading;

namespace InternalAssetLibrary.Client.Services;

// Avalonia 11.3.7 already renders NativeMenu with this transient Win32 tray popup.
// Keep its menu commands/deactivation lifecycle; exclude only our full-window chrome.
internal static class TrayMenuAppearance
{
    private static bool _initialized;
    public static void Initialize()
    {
        if (_initialized) return;
        _initialized = true;
        Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window.Name?.StartsWith("AvaloniaTrayPopupRoot_", StringComparison.Ordinal) != true) return;
            window.Title = "汀五素材管理器托盘菜单";
            window.Classes.Add("yunting-tray-menu");
            window.RequestedThemeVariant = ThemeVariant.Dark;
            Dispatcher.UIThread.Post(() => ClampToWorkingArea(window), DispatcherPriority.Loaded);
        });
    }

    private static void ClampToWorkingArea(Window window)
    {
        if (!window.IsVisible) return;
        var screen = window.Screens.ScreenFromPoint(window.Position) ?? window.Screens.Primary;
        if (screen is null) return;
        var area = screen.WorkingArea;
        var width = (int)Math.Ceiling(window.Bounds.Width * window.RenderScaling);
        var height = (int)Math.Ceiling(window.Bounds.Height * window.RenderScaling);
        window.Position = new PixelPoint(
            Math.Clamp(window.Position.X, area.X, Math.Max(area.X, area.Right - width)),
            Math.Clamp(window.Position.Y, area.Y, Math.Max(area.Y, area.Bottom - height)));
    }
}
