using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using InternalAssetLibrary.Client.Services;

namespace InternalAssetLibrary.Client.Controls;

public sealed class ToastHost : StackPanel
{
    static readonly ConditionalWeakTable<Window,ToastHost> Hosts=new();
    public ToastHost(){Spacing=8;Width=300;MaxWidth=300;MaxHeight=300;ClipToBounds=true;HorizontalAlignment=HorizontalAlignment.Right;VerticalAlignment=VerticalAlignment.Bottom;}
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e){base.OnAttachedToVisualTree(e);if(TopLevel.GetTopLevel(this) is Window w){Hosts.Remove(w);Hosts.Add(w,this);Margin=new Thickness(12,12,12,w is MainWindow?84:12);}}
    public static void Show(Window window,string message,ToastSeverity? severity=null)
    {
        if(!Dispatcher.UIThread.CheckAccess()){Dispatcher.UIThread.Post(()=>Show(window,message,severity));return;}
        if(Hosts.TryGetValue(window,out var host))host.Add(message,severity);
    }
    void Add(string message,ToastSeverity? reportedSeverity)
    {
        if(string.IsNullOrWhiteSpace(message))return;
        var severity=reportedSeverity??ToastSemantics.Classify(message);
        var error=severity==ToastSeverity.Error;
        var warning=severity==ToastSeverity.Warning;
        var success=severity==ToastSeverity.Success;
        var color=error?"#FB7185":warning?"#FBBF24":success?"#34D399":"#4CC2FF";
        var box=new Border{Background=new SolidColorBrush(Color.Parse("#252A33")),BorderBrush=new SolidColorBrush(Color.Parse(color)),BorderThickness=new Thickness(2,0,0,0),CornerRadius=new CornerRadius(8),Padding=new Thickness(12),MaxWidth=320};
        var grid=new Grid{ColumnDefinitions=new ColumnDefinitions("*,28")};var text=new TextBlock{Text=message,TextWrapping=TextWrapping.Wrap,Foreground=Brushes.White,MaxHeight=70,MaxLines=4,TextTrimming=TextTrimming.CharacterEllipsis};ToolTip.SetTip(text,message);
        box.Bind(Border.BackgroundProperty,new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("SurfaceRaisedBrush"));
        text.Bind(TextBlock.ForegroundProperty,new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("PrimaryTextBrush"));
        var close=new Button{Content="×",Width=26,Height=26,MinHeight=26,Padding=new Thickness(0),VerticalAlignment=VerticalAlignment.Top};Avalonia.Automation.AutomationProperties.SetName(close,"关闭提示");ToolTip.SetTip(close,"关闭提示");Grid.SetColumn(close,1);close.Click+=(_,_)=>Children.Remove(box);grid.Children.Add(text);grid.Children.Add(close);box.Child=grid;
        while(Children.Count>=3)Children.RemoveAt(0);Children.Add(box);_ = Expire(box,error?12:warning?8:5);
    }
    async Task Expire(Control box,int seconds){await Task.Delay(TimeSpan.FromSeconds(seconds));Children.Remove(box);}
}
