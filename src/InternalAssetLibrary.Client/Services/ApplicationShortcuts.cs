using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using InternalAssetLibrary.Client.Core.Settings;

namespace InternalAssetLibrary.Client.Services;

internal sealed record ShortcutCommand(string Id,string Name,string Group,string Scope,string DefaultGesture);

internal static class ApplicationShortcuts
{
    public static IReadOnlyList<ShortcutCommand> Commands { get; } = Build();
    static IReadOnlyList<ShortcutCommand> Build()
    {
        var list=new List<ShortcutCommand>
        {
            new("global.open","打开素材库","全局快捷键","global","Ctrl+F1"),
            new("global.search","搜索素材","全局快捷键","global","Ctrl+F2"),
            new("search.open","搜索素材","搜索与导航","app","Ctrl+K"),
            new("nav.local","我的素材","搜索与导航","app","Ctrl+D1"),
            new("nav.cloud","云端素材","搜索与导航","app","Ctrl+D2"),
            new("nav.transfers","传输与回收站","搜索与导航","app","Ctrl+D3"),
            new("nav.settings","设置","搜索与导航","app","Ctrl+OemComma"),
            new("nav.users","用户中心","搜索与导航","app",""),
            new("browser.preview","预览/暂停","素材管理","browser","Space"),
            new("browser.details","素材详情","素材管理","browser","Alt+Return"),
            new("browser.refresh","刷新素材","素材管理","browser","F5"),
            new("browser.upload","上传素材","素材管理","browser","Ctrl+U"),
            new("browser.download","下载云端素材","素材管理","browser","Ctrl+D"),
            new("browser.recycle","云端素材移至回收站","素材管理","browser","Delete"),
            new("folder.create","新建云端文件夹","文件夹与导航","browser","Ctrl+Shift+N"),
            new("folder.back","上级文件夹","文件夹与导航","browser","Alt+Left"),
            new("player.mute","播放器静音","播放器","player","Ctrl+M"),
            new("player.previous","上一个素材","播放器","player","Ctrl+Left"),
            new("player.next","下一个素材","播放器","player","Ctrl+Right"),
            new("editor.play","编辑预览播放/暂停","编辑器","editor","Space"),
            new("editor.in","编辑设置入点","编辑器","editor","I"),
            new("editor.out","编辑设置出点","编辑器","editor","O"),
            new("editor.export","导出/导出并上传","编辑器","editor","Ctrl+E"),
            new("editor.open","打开编辑素材","编辑器","editor","Ctrl+O"),
            new("editor.mute","编辑预览静音（不改导出）","编辑器","editor","Ctrl+M"),
            new("dialog.confirm","对话框确认","其他","dialog","Return"),
            new("dialog.cancel","对话框取消","其他","dialog","Escape"),
            new("details.close","关闭详情","其他","details","Escape"),
            new("search.close","关闭搜索","其他","search","Escape"),
            new("tag.commit","提交新标签","其他","tag","Return"),
            new("wave.backward","波形后退1%","其他","wave","Left"),
            new("wave.forward","波形前进1%","其他","wave","Right")
        };
        var defaults=new PlaybackShortcutSettings();
        list.AddRange(PlaybackShortcutCatalog.Definitions.Select(d=>new ShortcutCommand("player."+d.Action,d.ChineseName,"播放器","player",d.GetGesture(defaults))));
        return list;
    }
    public static ApplicationShortcutSettings Defaults()=>new(){Bindings=Commands.ToDictionary(c=>c.Id,c=>new ShortcutBinding(c.DefaultGesture,c.DefaultGesture.Length>0))};
    public static ApplicationShortcutSettings Load(ClientSettings settings,out bool recovered)
    {
        var result=Defaults() with {GlobalSearchCloudByDefault=settings.Shortcuts?.GlobalSearchCloudByDefault??false};recovered=settings.Shortcuts?.WasRecovered==true;
        foreach(var d in PlaybackShortcutCatalog.Definitions)
            result.Bindings["player."+d.Action]=new(d.GetGesture(settings.PlaybackShortcuts));
        if(settings.Shortcuts?.Bindings is { } stored)
            foreach(var c in Commands)
                if(stored.TryGetValue(c.Id,out var b))
                {
                    if(b is not null&&(!b.Enabled||string.IsNullOrWhiteSpace(b.Gesture)||TryGesture(b.Gesture,out _,out _)))result.Bindings[c.Id]=b??result.Bindings[c.Id];
                    else recovered=true;
                }
        if (settings.Shortcuts is { UpdatedGlobalDefaults: false } previous)
        {
            UpgradeDefault(result, previous, "global.open", Key.D1);
            UpgradeDefault(result, previous, "global.search", Key.D2);
        }
        try{Validate(result);}catch{result=Defaults();recovered=true;}
        return result;
    }
    // Only migrate the old enabled defaults. A manually saved Alt+1/2 remains valid.
    private static void UpgradeDefault(ApplicationShortcutSettings result, ApplicationShortcutSettings previous,
        string id, Key oldKey)
    {
        if (previous.Bindings.TryGetValue(id, out var old) &&
            (old is not { Enabled: true } || !TryGesture(old.Gesture, out var gesture, out _) ||
             gesture.KeyModifiers != KeyModifiers.Alt || gesture.Key != oldKey)) return;

        var target = Commands.First(c => c.Id == id).DefaultGesture;
        if (!TryGesture(target, out var next, out _)) return;
        var taken = result.Bindings.Any(pair => pair.Key != id && pair.Value.Enabled &&
            TryGesture(pair.Value.Gesture, out var other, out _) &&
            other.Key == next.Key && other.KeyModifiers == next.KeyModifiers);
        result.Bindings[id] = taken ? old ?? new ShortcutBinding(Format(oldKey, KeyModifiers.Alt)) : new(target);
    }

    public static ApplicationShortcutSettings Normalize(ApplicationShortcutSettings settings)
    {
        var copy=Defaults() with {GlobalSearchCloudByDefault=settings.GlobalSearchCloudByDefault};
        foreach(var c in Commands)
            if(settings.Bindings.TryGetValue(c.Id,out var value))copy.Bindings[c.Id]=new(value.Gesture?.Trim()??"",value.Enabled);
        Validate(copy);return copy;
    }
    public static void Validate(ApplicationShortcutSettings settings)
    {
        var used=new List<(ShortcutCommand Command,KeyGesture Gesture)>();
        foreach(var c in Commands)
        {
            var b=settings.Bindings[c.Id];if(!b.Enabled||string.IsNullOrWhiteSpace(b.Gesture))continue;
            if(!TryGesture(b.Gesture,out var gesture,out var error))throw new InvalidDataException(c.Name+"："+error);
            if(c.Scope=="global"&&(gesture.KeyModifiers&(KeyModifiers.Control|KeyModifiers.Alt))==0)throw new InvalidDataException(c.Name+"：全局键需要Ctrl或Alt修饰符。");
            foreach(var old in used)
                if(old.Gesture.Key==gesture.Key&&old.Gesture.KeyModifiers==gesture.KeyModifiers&&Overlap(c.Scope,old.Command.Scope))
                    throw new InvalidDataException($"快捷键冲突：{c.Name} 与 {old.Command.Name}（{b.Gesture}）");
            used.Add((c,gesture));
        }
    }
    static bool Overlap(string a,string b)=>a==b||a=="global"||b=="global"||a=="app"||b=="app";
    public static bool TryGesture(string? value,out KeyGesture gesture,out string error)
    {
        error="";gesture=null!;
        try
        {
            // KeyGesture.Parse("Alt+1") treats 1 as the enum's numeric value (Cancel),
            // not the number-row key. Keep friendly text but parse its stable key name.
            var parts=(value??"").Split('+');
            var last=parts[^1].Trim();
            if(last.Length==1&&last[0] is >= '0' and <= '9')parts[^1]="D"+last;
            gesture=KeyGesture.Parse(string.Join('+',parts));var key=gesture.Key;var modifiers=gesture.KeyModifiers;
            if(key==Key.None||key.ToString().EndsWith("Ctrl")||key.ToString().EndsWith("Shift")||key.ToString().EndsWith("Alt")||key.ToString().EndsWith("Win"))throw new FormatException("请按完整组合，不能只有修饰键。");
            if(key==Key.Tab || modifiers==KeyModifiers.Control && key is Key.A or Key.C or Key.V or Key.X or Key.Z or Key.Y)throw new FormatException("该组合用于焦点导航或文字编辑，不能重绑定。");
            if(modifiers.HasFlag(KeyModifiers.Meta))throw new FormatException("Win组合保留给Windows，不接管系统快捷键。");
            if(key==Key.F12||key==Key.Space&&modifiers.HasFlag(KeyModifiers.Alt)||key==Key.F4&&modifiers.HasFlag(KeyModifiers.Alt)||key==Key.Tab&&modifiers.HasFlag(KeyModifiers.Alt)||key==Key.Delete&&modifiers.HasFlag(KeyModifiers.Control)&&modifiers.HasFlag(KeyModifiers.Alt))throw new FormatException("该组合为系统保留行为。");
            return true;
        }
        catch(Exception ex){error=ex.Message;return false;}
    }
    public static string Format(Key key,KeyModifiers mods)
    {
        var p=new List<string>();if(mods.HasFlag(KeyModifiers.Control))p.Add("Ctrl");if(mods.HasFlag(KeyModifiers.Shift))p.Add("Shift");if(mods.HasFlag(KeyModifiers.Alt))p.Add("Alt");if(mods.HasFlag(KeyModifiers.Meta))p.Add("Win");p.Add((int)key>=(int)Key.D0&&(int)key<=(int)Key.D9?((int)key-(int)Key.D0).ToString():key.ToString());return string.Join("+",p);
    }
}

internal static class ShortcutRuntime
{
    public static ApplicationShortcutSettings Settings { get; set; }=ApplicationShortcuts.Defaults();
    public static Action<string>? Capture { get; set; }
    public static bool IsText(object? source)=>source is TextBox||source is Control c&&c.GetVisualAncestors().OfType<TextBox>().Any();
    public static bool IsComposing(object? source)=>source is Control c&&(c as TextBox??c.GetVisualAncestors().OfType<TextBox>().FirstOrDefault()) is { } box&&WindowsImeCompatibility.IsComposing(box);
    public static bool Matches(string id,KeyEventArgs e)
    {
        if(Capture is not null||e.Handled||IsComposing(e.Source)||!Settings.Bindings.TryGetValue(id,out var b)||!b.Enabled||string.IsNullOrWhiteSpace(b.Gesture))return false;
        return ApplicationShortcuts.TryGesture(b.Gesture,out var g,out _)&&g.Matches(e);
    }
    public static string? Match(string scope,KeyEventArgs e)=>ApplicationShortcuts.Commands.FirstOrDefault(c=>c.Scope==scope&&Matches(c.Id,e))?.Id;
}
