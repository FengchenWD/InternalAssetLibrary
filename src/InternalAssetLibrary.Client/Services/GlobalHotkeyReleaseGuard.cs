using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace InternalAssetLibrary.Client.Services;

// RegisterHotKey consumes the key-down in the previous foreground application.
// Its key-up can arrive at the newly focused Button, whose OnKeyUp clicks even without a key-down.
internal static class GlobalHotkeyReleaseGuard
{
    static readonly ConditionalWeakTable<Window,object> Attached=new();
    static Key? pending;
    public static void Initialize()=>Window.WindowOpenedEvent.AddClassHandler<Window>((window,openedArgs)=>
    {
        if(Attached.TryGetValue(window,out _))return;Attached.Add(window,new());
        window.AddHandler(InputElement.KeyDownEvent,(_,e)=>
        {
            // A new ordinary press proves any unreceived release belonged to an older gesture.
            if(e.Key is not (Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin))Clear();
        },RoutingStrategies.Tunnel);
        window.AddHandler(InputElement.KeyUpEvent,(_,e)=>
        {
            if(pending!=e.Key)return;
            pending=null;e.Handled=true;
            WindowLifecycleDiagnostics.Event("hotkey.release-consumed",window,new{Key=e.Key.ToString()});
        },RoutingStrategies.Tunnel);
    });
    public static void Arm(Key key)
    {
        pending=key;WindowLifecycleDiagnostics.Event("hotkey.release-armed",detail:new{Key=key.ToString()});
    }
    public static void Clear()=>pending=null;
}
