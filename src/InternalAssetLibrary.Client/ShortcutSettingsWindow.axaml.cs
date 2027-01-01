using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using InternalAssetLibrary.Client.Core.Settings;
using InternalAssetLibrary.Client.Services;

namespace InternalAssetLibrary.Client;

public sealed partial class ShortcutSettingsWindow:Window
{
    sealed record Row(ShortcutCommand Command,Border View,TextBox Gesture,CheckBox Enabled);
    readonly List<Row> rows=[];readonly Func<ApplicationShortcutSettings,Task>? save;Row? recording;bool saving;
    public ShortcutSettingsWindow(){InitializeComponent();}
    internal ShortcutSettingsWindow(ApplicationShortcutSettings current,Func<ApplicationShortcutSettings,Task> save,string status):this()
    {
        this.save=save;RegistrationText.Text=status;
        foreach(var c in ApplicationShortcuts.Commands)
        {
            var grid=new Grid{ColumnDefinitions=new ColumnDefinitions("*,180,Auto,Auto,Auto,Auto"),ColumnSpacing=6};
            var title=new StackPanel();title.Children.Add(new TextBlock{Text=c.Name,FontWeight=FontWeight.SemiBold});title.Children.Add(new TextBlock{Text=$"{c.Group} · {(c.Scope=="global"?"Windows 全局":"应用内 / "+c.Scope)}",FontSize=11,Opacity=.7});grid.Children.Add(title);
            var b=current.Bindings[c.Id];var text=new TextBox{Text=b.Gesture,VerticalAlignment=Avalonia.Layout.VerticalAlignment.Center};Grid.SetColumn(text,1);grid.Children.Add(text);
            var enabled=new CheckBox{Content="启用",IsChecked=b.Enabled};Grid.SetColumn(enabled,2);grid.Children.Add(enabled);
            var view=new Border{Child=grid,Padding=new Thickness(10),CornerRadius=new CornerRadius(6)};var row=new Row(c,view,text,enabled);rows.Add(row);RowsPanel.Children.Add(view);
            Add("录入",3,()=>Record(row));Add("清除",4,()=>{StopRecording();text.Text="";enabled.IsChecked=false;});Add("默认",5,()=>Restore(row));
            void Add(string label,int col,Action action){var button=new Button{Content=label,Padding=new Thickness(9,5)};Grid.SetColumn(button,col);button.Click+=(_,_)=>action();grid.Children.Add(button);}
        }
        AddHandler(KeyDownEvent,OnKeyDown,Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Closing+=(_,e)=>{if(saving)e.Cancel=true;};
        Closed+=(_,_)=>StopRecording();
    }
    void Record(Row row)
    {
        recording=row;StatusText.Text="请按组合键；Esc取消录入。也可直接编辑组合文本。";
        ShortcutRuntime.Capture=gesture=>{row.Gesture.Text=gesture;row.Enabled.IsChecked=true;StopRecording();StatusText.Text="已录入；保存时检查作用域与Windows注册冲突。";};
        Focus();
    }
    void StopRecording(){recording=null;ShortcutRuntime.Capture=null;}
    void OnKeyDown(object? sender,KeyEventArgs e)
    {
        if(recording is null)return;
        e.Handled=true;if(e.Key==Key.Escape){StopRecording();StatusText.Text="已取消录入。";return;}
        var name=e.Key.ToString();if(e.Key==Key.None||name.EndsWith("Ctrl")||name.EndsWith("Shift")||name.EndsWith("Alt")||name.EndsWith("Win"))return;
        ShortcutRuntime.Capture?.Invoke(ApplicationShortcuts.Format(e.Key,e.KeyModifiers));
    }
    void Restore(Row row){StopRecording();row.Gesture.Text=row.Command.DefaultGesture;row.Enabled.IsChecked=row.Command.DefaultGesture.Length>0;}
    private void RestoreAll_OnClick(object? s,RoutedEventArgs e){foreach(var r in rows)Restore(r);StatusText.Text="已恢复草稿默认值；保存后生效。";}
    private void Filter_OnChanged(object? s,TextChangedEventArgs e){var q=FilterBox.Text??"";foreach(var row in rows)row.View.IsVisible=(row.Command.Name+row.Command.Group+row.Command.Scope+row.Gesture.Text).Contains(q,StringComparison.OrdinalIgnoreCase);}
    private void Cancel_OnClick(object? s,RoutedEventArgs e){if(!saving)Close();}
    private async void Save_OnClick(object? s,RoutedEventArgs e)
    {
        if(saving||save is null)return;StopRecording();saving=true;
        try{var candidate=new ApplicationShortcutSettings{Bindings=rows.ToDictionary(r=>r.Command.Id,r=>new ShortcutBinding(r.Gesture.Text??"",r.Enabled.IsChecked==true))};await save(ApplicationShortcuts.Normalize(candidate));saving=false;Close();}
        catch(Exception ex){StatusText.Text=ex.Message;}
        finally{saving=false;}
    }
}
