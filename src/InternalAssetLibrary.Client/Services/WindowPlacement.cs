using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace InternalAssetLibrary.Client.Services;

// Positions are physical pixels; sizes are DIP. Pinning is intentionally session-only.
internal sealed class WindowPlacement
{
    private sealed record Placement(double Width, double Height, int X, int Y, bool Maximized);
    private readonly Window _window;
    private readonly string _path;
    private readonly double _minimumWidth, _minimumHeight;
    private Placement? _normal;
    private bool _opened, _queued;

    public static void Attach(Window window, string key) => _ = new WindowPlacement(window, key);

    private WindowPlacement(Window window, string key)
    {
        _window = window;
        _minimumWidth = window.MinWidth;
        _minimumHeight = window.MinHeight;
        _path = Path.Combine(AppPaths.RootDirectory, "window-" + key + ".json");
        window.Opened += OnOpened;
        window.SizeChanged += (_, _) => RememberNormal();
        window.PositionChanged += (_, _) => RememberNormal();
        window.PropertyChanged += (_, e) =>
        {
            if (e.Property.Name == "RenderScaling") QueueClamp();
        };
        window.Screens.Changed += ScreensChanged;
        window.Closed += (_, _) =>
        {
            window.Screens.Changed -= ScreensChanged;
            if (_normal is null) return;
            var value = _normal with { Maximized = window.WindowState == WindowState.Maximized };
            try
            {
                Directory.CreateDirectory(AppPaths.RootDirectory);
                File.WriteAllText(_path, JsonSerializer.Serialize(value));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { ClientDiagnostics.WriteException("window-placement-save", ex, isFatal: false); }
        };
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        if (_opened) { QueueClamp(); return; } // Tray restore does not reload the old geometry.
        Placement? saved = null;
        try
        {
            if (File.Exists(_path)) saved = JsonSerializer.Deserialize<Placement>(File.ReadAllText(_path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { ClientDiagnostics.WriteException("window-placement-load", ex, isFatal: false); }
        if (saved is { Width: > 0, Height: > 0 } && double.IsFinite(saved.Width) && double.IsFinite(saved.Height))
        {
            _window.Width = Math.Max(_minimumWidth, saved.Width);
            _window.Height = Math.Max(_minimumHeight, saved.Height);
            _window.Position = new PixelPoint(saved.X, saved.Y);
        }
        Clamp();
        _opened = true;
        RememberNormal();
        if (saved?.Maximized == true) _window.WindowState = WindowState.Maximized;
    }

    private void ScreensChanged(object? sender, EventArgs e) => QueueClamp();
    private void QueueClamp()
    {
        if (!_opened || _queued) return;
        _queued = true;
        Dispatcher.UIThread.Post(() => { _queued = false; if (_window.IsVisible) Clamp(); }, DispatcherPriority.Loaded);
    }

    private void Clamp()
    {
        if (_window.WindowState != WindowState.Normal) return;
        var screen = _window.Screens.ScreenFromWindow(_window) ?? _window.Screens.Primary;
        if (screen is null) return;
        var area = screen.WorkingArea;
        var scale = screen.Scaling;
        var width = Math.Max(1, area.Width / scale - 8);
        var height = Math.Max(1, area.Height / scale - 8);
        _window.MinWidth = Math.Min(_minimumWidth, width);
        _window.MinHeight = Math.Min(_minimumHeight, height);
        _window.Width = Math.Clamp(_window.Width, _window.MinWidth, width);
        _window.Height = Math.Clamp(_window.Height, _window.MinHeight, height);
        var x = Math.Clamp(_window.Position.X, area.X, Math.Max(area.X, area.Right - (int)Math.Ceiling(_window.Width * scale)));
        var y = Math.Clamp(_window.Position.Y, area.Y, Math.Max(area.Y, area.Bottom - (int)Math.Ceiling(_window.Height * scale)));
        if (_window.Position != new PixelPoint(x, y)) _window.Position = new PixelPoint(x, y);
    }

    private void RememberNormal()
    {
        if (!_opened || _window.WindowState != WindowState.Normal || !_window.IsVisible) return;
        _normal = new Placement(_window.Width, _window.Height, _window.Position.X, _window.Position.Y, false);
    }
}
