using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Threading;

namespace InternalAssetLibrary.Client.Services;

// Called synchronously from WM_HOTKEY: do not defer the foreground request or retry it.
internal static class WindowActivationCoordinator
{
    static long sequence;
    [StructLayout(LayoutKind.Sequential)] struct Rectangle { public int Left, Top, Right, Bottom; }
    public static Avalonia.PixelPoint LaunchPoint()
    {
        if (OperatingSystem.IsWindows() && GetWindowRect(GetForegroundWindow(), out var rectangle))
            return new((rectangle.Left + rectangle.Right) / 2, (rectangle.Top + rectangle.Bottom) / 2);
        return new(0, 0);
    }
    public static Window OperableWindow(Window root)
    {
        var seen = new HashSet<Window>();
        while (seen.Add(root))
        {
            var dialog = root.OwnedWindows.Where(w => w.IsDialog)
                .OrderBy(w => w.IsActive).LastOrDefault();
            if (dialog is null) break;
            root = dialog;
        }
        return root;
    }

    public static bool HasModal(Window root) => !root.IsEnabled || !ReferenceEquals(root, OperableWindow(root)) ||
        OperatingSystem.IsWindows() && Handle(root) != 0 && !IsWindowEnabled(Handle(root));

    public static void Restore(Window root, string command)
    {
        WindowLifecycleDiagnostics.Operation("restore."+command,root);
        var id = Interlocked.Increment(ref sequence);
        var target = OperableWindow(root);
        Write(id, command, "before", root, target, null);
        var owners = new Stack<Window>();
        for (Window? owner = target; owner is not null; owner = owner.Owner as Window) owners.Push(owner);
        while (owners.TryPop(out var owner))
        {
            if (!owner.IsVisible)
            {
                var activated = owner.ShowActivated;
                try { owner.ShowActivated = false; owner.Show(); }
                finally { owner.ShowActivated = activated; }
            }
            if (owner.WindowState == WindowState.Minimized)
            {
                if (OperatingSystem.IsWindows()) ShowWindow(Handle(owner), 9);
                else owner.WindowState = WindowState.Normal;
            }
        }
        bool? foreground = null;
        if (OperatingSystem.IsWindows())
        {
            var handle = Handle(target);
            // A native file picker is not an Avalonia Window. Respect its disabled owner.
            var visited = new HashSet<nint>();
            while (!IsWindowEnabled(handle) && visited.Add(handle))
            {
                var popup = GetLastActivePopup(handle);
                GetWindowThreadProcessId(popup, out var pid);
                if (popup == handle || pid != Environment.ProcessId || !IsWindowVisible(popup)) break;
                handle = popup;
            }
            if (IsIconic(handle)) ShowWindow(handle, 9);
            foreground = handle != 0 && SetForegroundWindow(handle);
        }
        else target.Activate();
        Write(id, command, "requested", root, target, foreground);
        WindowLifecycleDiagnostics.Event("restore.requested",target,new{Command=command,ForegroundResult=foreground});
        WindowLifecycleDiagnostics.Observe(target,"restore");
        // Observation only; never steal focus again if another application becomes foreground.
        var watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        watch.Tick += (_, _) => { watch.Stop(); Write(id, command, "observed", root, target, foreground); };
        watch.Start();
    }

    static nint Handle(WindowBase w) => w.TryGetPlatformHandle()?.Handle ?? 0;
    static object State(Window w) => new { Type = w.GetType().Name, Handle = Handle(w).ToInt64(),
        w.IsVisible, w.IsEnabled, w.IsActive, w.IsDialog, NativeEnabled = !OperatingSystem.IsWindows() || IsWindowEnabled(Handle(w)),
        WindowState = w.WindowState.ToString(), Owner = w.Owner is {} owner ? Handle(owner).ToInt64() : 0 };
    static void Write(long id, string command, string phase, Window root, Window target, bool? result)
    {
        try
        {
            var handle = OperatingSystem.IsWindows() ? GetForegroundWindow() : 0;
            uint pid = 0;
            if (handle != 0) GetWindowThreadProcessId(handle, out pid);
            Directory.CreateDirectory(AppPaths.DiagnosticsDirectory);
            File.AppendAllText(Path.Combine(AppPaths.DiagnosticsDirectory, "window-activation.jsonl"),
                JsonSerializer.Serialize(new { Utc = DateTimeOffset.UtcNow, Sequence = id, Command = command, Phase = phase,
                    Root = State(root), Target = State(target), SetForegroundSucceeded = result,
                    ForegroundHandle = handle.ToInt64(), ForegroundProcessId = pid,
                    ForegroundIsTarget = handle != 0 && handle == Handle(target) }) + Environment.NewLine);
        }
        catch { /* Diagnostics cannot change window behaviour. No user text or credentials are logged. */ }
    }
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool GetWindowRect(nint h, out Rectangle rectangle);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool SetForegroundWindow(nint h);
    [DllImport("user32.dll")] static extern nint GetLastActivePopup(nint h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint h, out uint pid);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool IsWindowEnabled(nint h);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool IsIconic(nint h);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool ShowWindow(nint h, int command);
}
