using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace InternalAssetLibrary.Client.Services;

// Managed caption buttons must not consume Alt+Space as a focused Button's Space click.
internal static class WindowSystemMenu
{
    static bool initialized;
    static readonly ConditionalWeakTable<Window,object> Attached=new();
    public static void Initialize()
    {
        if(initialized||!OperatingSystem.IsWindows())return;initialized=true;
        Window.WindowOpenedEvent.AddClassHandler<Window>((window,openedArgs)=>
        {
            if(Attached.TryGetValue(window,out _))return;Attached.Add(window,new object());
            window.AddHandler(InputElement.KeyDownEvent,(_,args)=>
            {
                if(args.Key!=Key.Space||!args.KeyModifiers.HasFlag(KeyModifiers.Alt)||window.WindowState==WindowState.FullScreen)return;
                args.Handled=true;Dispatcher.UIThread.Post(()=>Show(window));
            },RoutingStrategies.Tunnel);
        });
    }
    static void Show(Window window)
    {
        var handle=window.TryGetPlatformHandle()?.Handle??IntPtr.Zero;if(handle==IntPtr.Zero)return;
        var menu=GetSystemMenu(handle,false);if(menu==IntPtr.Zero)return;
        var normal=window.WindowState==WindowState.Normal;
        EnableMenuItem(menu,0xF120,normal?1u:0u); // restore
        EnableMenuItem(menu,0xF010,normal?0u:1u); // move
        EnableMenuItem(menu,0xF000,normal&&window.CanResize?0u:1u);
        EnableMenuItem(menu,0xF020,window.CanMinimize?0u:1u);
        EnableMenuItem(menu,0xF030,window.CanMaximize&&normal?0u:1u);
        EnableMenuItem(menu,0xF060,0); // existing Closing handlers still decide whether to close
        var command=TrackPopupMenuEx(menu,0x100,window.Position.X+(int)(8*window.RenderScaling),window.Position.Y+(int)(36*window.RenderScaling),handle,IntPtr.Zero);
        if(command!=0)PostMessage(handle,0x112,(IntPtr)command,IntPtr.Zero);
    }
    [DllImport("user32.dll")] static extern IntPtr GetSystemMenu(IntPtr window,[MarshalAs(UnmanagedType.Bool)]bool revert);
    [DllImport("user32.dll")] static extern uint EnableMenuItem(IntPtr menu,uint command,uint flags);
    [DllImport("user32.dll")] static extern uint TrackPopupMenuEx(IntPtr menu,uint flags,int x,int y,IntPtr window,IntPtr parameters);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] static extern bool PostMessage(IntPtr window,uint message,IntPtr wParam,IntPtr lParam);
}
