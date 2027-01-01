using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Platform;
using InternalAssetLibrary.Client.Services;

namespace InternalAssetLibrary.Client.Controls;

public sealed class MpvVideoHost : NativeControlHost
{
    private const uint WsChild = 0x40000000;
    private const uint WsVisible = 0x10000000;
    private const uint WsClipSiblings = 0x04000000;
    private const uint WsClipChildren = 0x02000000;
    private const uint SsBlackRect = 0x00000004;
    private nint _containerHandle;
    private MpvVideoHost? _presentationTarget;
    private MpvVideoHost? _incomingPresentation;
    private (nint Parent, int Width, int Height) _lastPresentationBounds;
    private bool _parkingCreation;
    private bool _parked;

    public MpvVideoHost() => LayoutUpdated += (_, _) =>
    {
        ResizePresentation();
        _incomingPresentation?.ResizePresentation();
    };

    // libmpv binds this stable child, while Avalonia positions its outer container.
    // Moving the child does not recreate the decoder or rebind an initialized wid.
    public MpvVideoHost? PresentationTarget => _presentationTarget;

    public void PresentIn(MpvVideoHost? target)
    {
        if (ReferenceEquals(_presentationTarget, target)) { ResizePresentation(); return; }
        WindowLifecycleDiagnostics.Event("media.present-in",detail:new{Host=HostHandle.ToInt64(),Target=target?.HostHandle.ToInt64()??0,Role=Name});
        if (HostHandle == 0 || _containerHandle == 0 || target is not null && target._containerHandle == 0) return;
        if (target?._incomingPresentation is { } other && !ReferenceEquals(other, this))
            throw new InvalidOperationException("Video container already presents another surface.");
        var parent = target?._containerHandle ?? _containerHandle;
        if (SetParent(HostHandle, parent) == 0)
            throw new InvalidOperationException($"Could not move video surface (Win32 {Marshal.GetLastWin32Error()}).");
        if (_presentationTarget is { } previous)
        {
            previous._incomingPresentation = null;
            _ = ShowWindow(previous.HostHandle, 5);
        }
        _presentationTarget = target;
        if (target is not null)
        {
            target._incomingPresentation = this;
            _ = ShowWindow(target.HostHandle, 0);
        }
        ResizePresentation();
    }

    private void ResizePresentation()
    {
        var container = _presentationTarget?._containerHandle ?? _containerHandle;
        if (HostHandle == 0 || container == 0 || !GetClientRect(container, out var rect)) return;
        var bounds = (container, Math.Max(1, rect.Right), Math.Max(1, rect.Bottom));
        if (_lastPresentationBounds == bounds) return;
        _lastPresentationBounds = bounds;
        // Native pixels, not logical DIPs: supports the current window's DPI.
        _ = SetWindowPos(HostHandle, 0, 0, 0, bounds.Item2, bounds.Item3, 0x0010);
    }

    public nint HostHandle { get; private set; }

    public bool IsHostReady => HostHandle != 0;

    public event EventHandler<nint>? HostReady;

    public event EventHandler? HostDestroyed;

    public void EnsureParkedHost(IPlatformHandle parent)
    {
        if(HostHandle!=0)return;
        // A permanently hidden CHILD container, never a transparent top-level Window.
        _parkingCreation=true;
        try{_ = CreateNativeControlCore(parent);_parked=true;}
        finally{_parkingCreation=false;}
    }

    public void ReleaseParkedHost()
    {
        if(_parked&&_containerHandle!=0)DestroyNativeControlCore(new PlatformHandle(_containerHandle,"HWND"));
    }

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        if (!OperatingSystem.IsWindows())
        {
            return base.CreateNativeControlCore(parent);
        }

        if(_containerHandle!=0)
        {
            if(SetParent(_containerHandle,parent.Handle)==0)throw new InvalidOperationException("Could not attach the parked media container.");
            _parked=false;
            return new PlatformHandle(_containerHandle,"HWND");
        }

        var handle = CreateWindowExW(
            0,
            "STATIC",
            string.Empty,
            WsChild | (_parkingCreation?0:WsVisible) | WsClipSiblings | WsClipChildren | SsBlackRect,
            0,
            0,
            1,
            1,
            parent.Handle,
            0,
            GetModuleHandleW(null),
            0);
        if (handle == 0)
        {
            throw new InvalidOperationException(
                $"Could not create the media host window (Win32 {Marshal.GetLastWin32Error()}).");
        }

        _containerHandle = handle;
        HostHandle = CreateWindowExW(0, "STATIC", string.Empty,
            WsChild | WsVisible | WsClipSiblings | WsClipChildren | SsBlackRect,
            0, 0, 1, 1, handle, 0, GetModuleHandleW(null), 0);
        if (HostHandle == 0)
        {
            _ = DestroyWindow(handle);
            _containerHandle = 0;
            throw new InvalidOperationException($"Could not create the video surface (Win32 {Marshal.GetLastWin32Error()}).");
        }
        HostReady?.Invoke(this, HostHandle);
        WindowLifecycleDiagnostics.Event("media.host-created",detail:new{Container=handle.ToInt64(),Host=HostHandle.ToInt64(),Parent=parent.Handle.ToInt64(),Role=Name});
        return new PlatformHandle(handle, "HWND");
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        // Return borrowed surfaces before their presentation container is destroyed.
        _incomingPresentation?.PresentIn(null);
        PresentIn(null);
        var handle = control.Handle;
        using var destroyTrace=WindowLifecycleDiagnostics.Phase("media.host-destroy");
        if (handle != 0 && OperatingSystem.IsWindows())
        {
            _ = DestroyWindow(handle);
        }

        HostHandle = 0;
        _containerHandle = 0;
        _parked=false;
        _lastPresentationBounds = default;
        HostDestroyed?.Invoke(this, EventArgs.Empty);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(
        uint extendedStyle,
        string className,
        string windowName,
        uint style,
        int x,
        int y,
        int width,
        int height,
        nint parent,
        nint menu,
        nint instance,
        nint parameter);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint window);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetParent(nint child, nint parent);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint window, int command);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(nint window, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? moduleName);
}
