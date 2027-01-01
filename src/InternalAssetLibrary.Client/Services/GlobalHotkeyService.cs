using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia.Input;
using Avalonia.Win32.Input;
using InternalAssetLibrary.Client.Core.Settings;

namespace InternalAssetLibrary.Client.Services;

// RegisterHotKey needs a pumping thread. This message-only window lives on Avalonia's UI thread.
internal sealed class GlobalHotkeyService : IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate IntPtr Procedure(IntPtr h,uint m,IntPtr w,IntPtr l);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct WindowClass
    {public uint Style;public IntPtr Proc;public int ClassExtra,WindowExtra;public IntPtr Instance,Icon,Cursor,Background;public string? Menu;public string Name;}
    readonly Procedure procedure;readonly string className="Ytwq.Hotkeys."+Guid.NewGuid().ToString("N");
    readonly IntPtr instance;readonly Dictionary<string,int> physical=new(StringComparer.Ordinal);
    Dictionary<string,string> commands=new(StringComparer.Ordinal);int nextId=0x4100;bool disposed;
    public IntPtr WindowHandle { get; }
    public IReadOnlyDictionary<string,string> ActiveCommands=>commands;
    public IReadOnlyDictionary<string,int> NativeRegistrations=>physical;
    public event Action<string>? Pressed;
    public GlobalHotkeyService()
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("全局快捷键仅支持Windows。");
        procedure=WndProc;instance=GetModuleHandle(null);
        var wc=new WindowClass{Name=className,Instance=instance,Proc=Marshal.GetFunctionPointerForDelegate(procedure)};
        if(RegisterClass(ref wc)==0)throw new Win32Exception(Marshal.GetLastWin32Error());
        WindowHandle=CreateWindowEx(0,className,"",0,0,0,0,0,new IntPtr(-3),IntPtr.Zero,instance,IntPtr.Zero);
        if(WindowHandle==IntPtr.Zero){UnregisterClass(className,instance);throw new Win32Exception(Marshal.GetLastWin32Error());}
    }
    public Update Prepare(ApplicationShortcutSettings settings)
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        var desired=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var c in ApplicationShortcuts.Commands.Where(c=>c.Scope=="global"))
        {
            var b=settings.Bindings[c.Id];if(!b.Enabled||string.IsNullOrWhiteSpace(b.Gesture))continue;
            if(!ApplicationShortcuts.TryGesture(b.Gesture,out var g,out var error))throw new InvalidDataException(error);
            desired[c.Id]=ApplicationShortcuts.Format(g.Key,g.KeyModifiers);
        }
        var staged=new List<string>();
        try
        {
            foreach(var key in desired.Values.Distinct(StringComparer.Ordinal))
            {
                if(physical.ContainsKey(key))continue;
                if(!ApplicationShortcuts.TryGesture(key,out var g,out var error))throw new InvalidDataException(error);var mods=0x4000u;
                if(g.KeyModifiers.HasFlag(KeyModifiers.Alt))mods|=1;if(g.KeyModifiers.HasFlag(KeyModifiers.Control))mods|=2;if(g.KeyModifiers.HasFlag(KeyModifiers.Shift))mods|=4;
                var id=nextId++;
                if(!RegisterHotKey(WindowHandle,id,mods,(uint)KeyInterop.VirtualKeyFromKey(g.Key)))
                {
                    var code = Marshal.GetLastWin32Error();
                    throw new InvalidOperationException(code == 1409
                        ? $"{key} 已被其他程序占用，请在快捷键设置里换一个组合。原有效绑定保留。"
                        : $"无法注册 {key}（Windows 错误 {code}）。原有效绑定保留。");
                }
                physical.Add(key,id);staged.Add(key);
            }
            return new Update(this,desired,staged);
        }
        catch{foreach(var key in staged)Release(key);throw;}
    }
    internal sealed class Update(GlobalHotkeyService owner,Dictionary<string,string> desired,List<string> staged):IDisposable
    {
        bool committed;
        public void Commit()
        {
            owner.commands=desired;committed=true;
            foreach(var key in owner.physical.Keys.Where(k=>!desired.Values.Contains(k,StringComparer.Ordinal)).ToArray())owner.Release(key);
        }
        public void Dispose(){if(!committed)foreach(var key in staged)owner.Release(key);}
    }
    void Release(string key){if(physical.Remove(key,out var id))UnregisterHotKey(WindowHandle,id);}
    IntPtr WndProc(IntPtr h,uint message,IntPtr w,IntPtr l)
    {
        if(message==0x0312)
        {
            try
            {
                var gesture=physical.FirstOrDefault(p=>p.Value==w.ToInt32()).Key;
                if(gesture is not null)
                {
                    if(ApplicationShortcuts.TryGesture(gesture,out var parsed,out _))GlobalHotkeyReleaseGuard.Arm(parsed.Key);
                    if(ShortcutRuntime.Capture is { } capture)capture(gesture);
                    else if(commands.FirstOrDefault(p=>p.Value==gesture).Key is { } command)Pressed?.Invoke(command);
                }
            }
            catch(Exception ex){ClientDiagnostics.WriteException("global-shortcut-dispatch",ex,isFatal:false);}
            return IntPtr.Zero;
        }
        return DefWindowProc(h,message,w,l);
    }
    public void Dispose()
    {
        if(disposed)return;disposed=true;GlobalHotkeyReleaseGuard.Clear();foreach(var key in physical.Keys.ToArray())Release(key);commands.Clear();DestroyWindow(WindowHandle);UnregisterClass(className,instance);GC.KeepAlive(procedure);
    }
    [DllImport("user32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] static extern bool RegisterHotKey(IntPtr h,int id,uint modifiers,uint key);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] static extern bool UnregisterHotKey(IntPtr h,int id);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern ushort RegisterClass(ref WindowClass c);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool UnregisterClass(string name,IntPtr instance);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr CreateWindowEx(uint e,string c,string n,uint s,int x,int y,int w,int h,IntPtr parent,IntPtr menu,IntPtr instance,IntPtr param);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr DefWindowProc(IntPtr h,uint m,IntPtr w,IntPtr l);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);
}
