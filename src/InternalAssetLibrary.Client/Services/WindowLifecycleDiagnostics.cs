using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace InternalAssetLibrary.Client.Services;

internal static class WindowLifecycleDiagnostics
{
    static readonly ConditionalWeakTable<Window,object> Attached = new();
    static readonly Channel<(string? Line, TaskCompletionSource? Flush)> Queue = Channel.CreateUnbounded<(string?,TaskCompletionSource?)>(new(){SingleReader=true});
    static readonly Task Writer = Task.Run(WriteLoopAsync);
    static Func<object?>? context;
    static object? lastContext;
    static long operation, eventId;
    static int pendingObservations;
    static long uiHeartbeat=Stopwatch.GetTimestamp();
    static int exiting;
    public static long CurrentOperation => Interlocked.Read(ref operation);
    public static void Configure(Func<object?> provider) => context=provider;
    public static long Operation(string source,Window window)
    {
        var value=Interlocked.Increment(ref operation);Event(source,window,new{Operation=value});return value;
    }
    public static void Initialize()
    {
        var heartbeat=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
        heartbeat.Tick+=(_,_)=>Interlocked.Exchange(ref uiHeartbeat,Stopwatch.GetTimestamp());heartbeat.Start();
        _=Task.Run(async()=>
        {
            var reported=false;
            while(Volatile.Read(ref exiting)==0)
            {
                await Task.Delay(500);var age=Stopwatch.GetElapsedTime(Interlocked.Read(ref uiHeartbeat)).TotalMilliseconds;
                if(age>1500&&!reported){reported=true;Event("ui.heartbeat-stall",detail:new{AgeMs=age});}
                else if(age<500)reported=false;
            }
        });
        AppDomain.CurrentDomain.ProcessExit+=(_,_)=>
        {
            Interlocked.Exchange(ref exiting,1);
            Event("process.exit");Queue.Writer.TryComplete();
            // Only the independent file writer; never waits for UI or native media callbacks.
            try{Writer.Wait(500);}catch{}
        };
        Window.WindowOpenedEvent.AddClassHandler<Window>((window,_)=>Attach(window));
        Button.ClickEvent.AddClassHandler<Button>((button,_)=>
        {
            if(button.Name is "PART_MinimizeButton" or "PART_RestoreButton" or "PART_CloseButton")
                Event("caption.click",TopLevel.GetTopLevel(button) as Window,new{Role=button.Name,Stack=Stack()});
        });
    }
    public static void Attach(Window window)
    {
        if(Attached.TryGetValue(window,out _))return;Attached.Add(window,new());
        window.PropertyChanged+=(_,e)=>
        {
            if(e.Property==Window.WindowStateProperty||e.Property==Window.IsVisibleProperty||e.Property==Window.OpacityProperty)
                Event("property."+e.Property.Name,window,new{Old=e.OldValue?.ToString(),New=e.NewValue?.ToString(),Stack=Stack()});
        };
        window.Activated+=(_,_)=>Event("activated",window);
        window.Deactivated+=(_,_)=>Event("deactivated",window);
        window.Closing+=(_,e)=>Event("closing",window,new{Reason=e.CloseReason.ToString(),e.Cancel,Stack=Stack()});
        window.Closed+=(_,_)=>Event("closed",window);
        window.AddHandler(InputElement.KeyUpEvent,(_,e)=>{if(e.Key==Key.Space)Event("input.space-up",window,new{Modifiers=e.KeyModifiers.ToString(),Stack=Stack()});},Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Win32Properties.AddWndProcHookCallback(window,(nint h,uint msg,nint wp,nint lp,ref bool handled)=>
        {
            if(msg is 0x0005 or 0x0018 or 0x0112 or 0x0021 or 0x0006 or 0x0210)
                Event("native."+msg.ToString("X4"),window,new{Hwnd=h.ToInt64(),WParam=wp.ToInt64(),LParam=lp.ToInt64(),Stack=msg is 0x0005 or 0x0018 or 0x0112?Stack():null,Hit=HitWindow()});
            return 0;
        });
        Event("window.opened",window);CaptureNative("window.opened");
    }
    public static object State(Window w)
    {
        var h=w.TryGetPlatformHandle()?.Handle??0;
        return new{Role=w.GetType().Name,Hwnd=h.ToInt64(),w.IsVisible,w.IsActive,w.IsDialog,w.IsEnabled,
            State=w.WindowState.ToString(),Owner=(w.Owner?.TryGetPlatformHandle()?.Handle??0).ToInt64(),
            NativeVisible=OperatingSystem.IsWindows()&&IsWindowVisible(h),Iconic=OperatingSystem.IsWindows()&&IsIconic(h),
            FocusRole=(w.FocusManager?.GetFocusedElement() as Control)?.Name};
    }
    public static void Event(string source,Window? target=null,object? detail=null)
    {
        try
        {
            var ui=Dispatcher.UIThread.CheckAccess();if(ui&&context is not null)lastContext=context();
            var line=JsonSerializer.Serialize(new{Utc=DateTimeOffset.UtcNow,MonotonicTicks=Stopwatch.GetTimestamp(),Frequency=Stopwatch.Frequency,
                EventId=Interlocked.Increment(ref eventId),Operation=CurrentOperation,Source=source,ProcessId=Environment.ProcessId,
                ManagedThread=Environment.CurrentManagedThreadId,UiThread=ui,Foreground=OperatingSystem.IsWindows()?GetForegroundWindow().ToInt64():0,
                UiHeartbeatAgeMs=Stopwatch.GetElapsedTime(Interlocked.Read(ref uiHeartbeat)).TotalMilliseconds,
                Target=ui&&target is not null?State(target):null,Context=lastContext,PendingOwnedDispatcher=pendingObservations,Detail=detail});
            Queue.Writer.TryWrite((line,null));
        }
        catch{ /* Diagnostics never replace a window or media operation. */ }
    }
    public static IDisposable Phase(string source)
    {
        Event(source+".begin");return new PhaseScope(source,Stopwatch.GetTimestamp());
    }
    sealed class PhaseScope(string source,long start):IDisposable
    {public void Dispose()=>Event(source+".end",detail:new{ElapsedMs=Stopwatch.GetElapsedTime(start).TotalMilliseconds});}
    public static void Observe(Window window,string source)
    {
        Interlocked.Increment(ref pendingObservations);
        Dispatcher.UIThread.Post(()=>{Interlocked.Decrement(ref pendingObservations);Event(source+".dispatched",window);},DispatcherPriority.Background);
    }
    public static void CaptureNative(string source)
    {
        if(!OperatingSystem.IsWindows())return;
        try
        {
            var seen=new HashSet<nint>();var windows=new List<object>();
            void Add(nint h)
            {
                var tid=GetWindowThreadProcessId(h,out var pid);if(pid!=Environment.ProcessId||!seen.Add(h))return;
                var name=new StringBuilder(180);GetClassName(h,name,name.Capacity);GetWindowRect(h,out var rect);
                windows.Add(new{Hwnd=h.ToInt64(),Pid=pid,Tid=tid,Parent=GetParent(h).ToInt64(),Owner=GetWindow(h,4).ToInt64(),Class=name.ToString(),
                    Style=GetWindowLongPtr(h,-16).ToInt64(),ExStyle=GetWindowLongPtr(h,-20).ToInt64(),Visible=IsWindowVisible(h),Iconic=IsIconic(h),
                    Enabled=IsWindowEnabled(h),Left=rect.Left,Top=rect.Top,Right=rect.Right,Bottom=rect.Bottom});
            }
            EnumWindows((h,_)=>{GetWindowThreadProcessId(h,out var pid);if(pid==Environment.ProcessId){Add(h);EnumChildWindows(h,(child,_)=>{Add(child);return true;},0);}return true;},0);
            Event("hwnd.snapshot."+source,detail:new{Windows=windows,Hit=HitWindow()});
        }catch{}
    }
    static long HitWindow()=>OperatingSystem.IsWindows()&&GetCursorPos(out var p)?WindowFromPoint(p).ToInt64():0;
    static string[] Stack()=>new StackTrace(2).GetFrames().Take(22).Select(f=>f.GetMethod()).Where(m=>m is not null).Select(m=>m!.DeclaringType?.FullName+"."+m.Name).ToArray();
    public static async Task FlushAsync()
    {
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);Queue.Writer.TryWrite((null,done));
        try{await done.Task.WaitAsync(TimeSpan.FromSeconds(2));}catch(TimeoutException){}
    }
    static async Task WriteLoopAsync()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DiagnosticsDirectory);
            await using var stream=new StreamWriter(Path.Combine(AppPaths.DiagnosticsDirectory,$"window-lifecycle-{Environment.ProcessId}.jsonl"),true,new UTF8Encoding(false));
            await foreach(var entry in Queue.Reader.ReadAllAsync())
            {if(entry.Line is not null)await stream.WriteLineAsync(entry.Line);else{await stream.FlushAsync();entry.Flush?.TrySetResult();}}
        }catch{while(Queue.Reader.TryRead(out var item))item.Flush?.TrySetResult();}
    }
    [StructLayout(LayoutKind.Sequential)]struct Rect{public int Left,Top,Right,Bottom;}
    [StructLayout(LayoutKind.Sequential)]struct Point{public int X,Y;}
    delegate bool EnumWindow(nint h,nint p);
    [DllImport("user32.dll")]static extern bool EnumWindows(EnumWindow callback,nint p);
    [DllImport("user32.dll")]static extern bool EnumChildWindows(nint parent,EnumWindow callback,nint p);
    [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(nint h,out uint pid);
    [DllImport("user32.dll")]static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")]static extern bool IsWindowEnabled(nint h);
    [DllImport("user32.dll")]static extern bool IsIconic(nint h);
    [DllImport("user32.dll")]static extern nint GetParent(nint h);
    [DllImport("user32.dll")]static extern nint GetWindow(nint h,uint command);
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")]static extern nint GetWindowLongPtr(nint h,int index);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int GetClassName(nint h,StringBuilder text,int maximum);
    [DllImport("user32.dll")]static extern bool GetWindowRect(nint h,out Rect rect);
    [DllImport("user32.dll")]static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")]static extern nint WindowFromPoint(Point point);
}
