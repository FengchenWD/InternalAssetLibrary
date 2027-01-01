using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using InternalAssetLibrary.Client.Controls;
using InternalAssetLibrary.Client.Core.Http;
using InternalAssetLibrary.Client.Core.LocalAssets;
using InternalAssetLibrary.Client.Core.Playback;
using InternalAssetLibrary.Client.Services;

namespace InternalAssetLibrary.Client;

internal sealed record AssetSearchHit(string Name,string Path,string Type,object Asset,Guid? AccountId)
{
    public string Key=>Asset switch{LocalAsset a=>"local:"+a.Id.ToString("N"),ApiAsset a=>$"cloud:{a.Id:N}:{a.CurrentVersionId:N}",_=>throw new InvalidOperationException("未知素材类型。")};
    public LocalMediaType MediaType=>Asset switch{LocalAsset a=>a.MediaType,ApiAsset a when a.Category==ApiAssetCategory.Video=>LocalMediaType.Video,ApiAsset a when a.Category==ApiAssetCategory.Image=>LocalMediaType.Image,ApiAsset a when a.Category is ApiAssetCategory.Bgm or ApiAssetCategory.SoundEffect=>LocalMediaType.Audio,_=>throw new InvalidDataException("不支持的素材类别，请刷新或检查服务版本。")};
    public string Revision=>Asset is LocalAsset local?AssetPreviewStatus.Revision(local):Key;
    public string StateLabel=>UiLocalization.Text(Asset is ApiAsset { OriginalAvailability: "missing" } ? "文件丢失" : AssetPreviewStatus.Label(Key,Revision,Asset is LocalAsset local&&!local.IsAvailable?"暂不可用":"可用"));
    public string Metadata
    {
        get
        {
            var (extension,size,seconds)=Asset switch{LocalAsset a=>(a.Extension,a.SizeBytes,(double?)null),ApiAsset a=>(a.Extension,a.SizeBytes,a.DurationSeconds),_=>("",0L,(double?)null)};
            var bytes=size>=1048576?$"{size/1048576d:0.#} MB":$"{size/1024d:0.#} KB";
            return $"{(Asset is LocalAsset?"本地":"云端")} · {(MediaType==LocalMediaType.Audio?"音频":MediaType==LocalMediaType.Video?"视频":"图片")} · {extension.TrimStart('.').ToUpperInvariant()} · {bytes}"+(seconds is { } value?" · "+TimeSpan.FromSeconds(value).ToString(@"hh\:mm\:ss"):"");
        }
    }
}
internal sealed record AssetSearchFolder(string Key,string Path,Guid? FolderId,string? RelativeDirectory,bool RootOnly=false,bool Cloud=false)
{
    public static AssetSearchFolder All {get;}=new("all","所有文件夹",null,null);
    public override string ToString()=>Path;
}
internal sealed record AssetSearchRequest(string Query,int Type,string Tag,int Sort,AssetSearchFolder? Folder=null, bool Descendants=true);
internal sealed record AssetSearchResults(IReadOnlyList<AssetSearchHit> Hits,string Notice="", bool HasMore=false);
internal sealed record SearchWorkspaceActions(
    Func<AssetSearchHit,CancellationToken,Task<string>> PrepareFile,
    Func<AssetSearchHit,CancellationToken,Task> Preview,
    Func<AssetSearchHit,Task> Details,Func<Task> StopPreview,
    Func<string,double,Task> Control,Action RefreshVideo);

internal sealed class AssetSearchWindow:Window
{
    readonly Func<AssetSearchRequest,CancellationToken,IAsyncEnumerable<AssetSearchResults>> search;
    readonly SearchWorkspaceActions actions;
    readonly Func<IReadOnlyList<AssetSearchFolder>> folders;
    IReadOnlyList<AssetSearchFolder> folderSnapshot=[];
    readonly CheckBox descendants = new() { Content = "包含子文件夹", IsChecked = true };
    readonly Button loadNext = new() { Content = "加载更多", IsVisible = false };
    TaskCompletionSource? nextPage;
    internal AssetSearchRequest Filters => new(Query, type.SelectedIndex, tag.Text ?? "", sort.SelectedIndex,
        folder.SelectedItem as AssetSearchFolder, descendants.IsChecked == true);

    internal void RestoreFilters(AssetSearchRequest? saved)
    {
        if (saved is null) return;
        type.SelectedIndex = saved.Type;
        sort.SelectedIndex = saved.Sort;
        tag.Text = saved.Tag;
        descendants.IsChecked = saved.Descendants;
        SyncFolders();
        folder.SelectedItem = folderSnapshot.FirstOrDefault(item => item.Key == saved.Folder?.Key) ?? AssetSearchFolder.All;
    }

    readonly ComboBox folder=new(){Width=210,MaxDropDownHeight=300};
    bool updatingFolders;
    string folderNotice="";
    readonly ViewModels.AssetCardCollection<AssetSearchHit> rows=[];
    readonly ComboBox type=new(){ItemsSource=new[]{"全部类型","音频","视频","图片"},SelectedIndex=0,Width=105};
    readonly ComboBox sort=new(){ItemsSource=new[]{"名称 A-Z","时间从新到旧","文件大小","时间从旧到新"},SelectedIndex=0,Width=120};
    readonly TextBox tag=new(){Watermark="标签",Width=130};
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap};
    readonly TextBlock dragStatus=new(){TextWrapping=TextWrapping.Wrap,Opacity=.8};
    readonly TextBlock previewName=new(){Text="选择素材以预览",FontWeight=FontWeight.SemiBold,TextWrapping=TextWrapping.Wrap,MaxLines=2,TextTrimming=TextTrimming.CharacterEllipsis};
    readonly TextBlock previewMeta=new(){TextWrapping=TextWrapping.Wrap,Opacity=.7};
    readonly TextBlock previewStatus=new(){TextWrapping=TextWrapping.Wrap};
    readonly TextBlock time=new(){Text="00:00 / --:--",VerticalAlignment=VerticalAlignment.Center};
    readonly Button play=new(){Content="▶",MinWidth=34};readonly Button mute=new(){Content="扬声器",Padding=new Thickness(6)};
    readonly Slider position=new(){Minimum=0,Maximum=1,HorizontalAlignment=HorizontalAlignment.Stretch};
    readonly Slider volume=new(){Minimum=0,Maximum=100,Width=65};
    readonly Image image=new(){Stretch=Stretch.Uniform};readonly MediaWaveformView waveform=new();
    readonly ListBox results=new();readonly Grid body=new(){ColumnDefinitions=new ColumnDefinitions("1.25*,*"),ColumnSpacing=12};
    readonly CancellationTokenSource lifetime=new();CancellationTokenSource? cancellation,previewCancellation;
    readonly Dictionary<string,(CancellationTokenSource Cancellation,Task<string> Task)> prepared=[];
    int generation,previewGeneration;bool ready,updatingRows,suppressMedia,closed,allowClose,dragStarting,nativeDrag,pointerHeld,seeking;
    AssetSearchHit? previewHit,pressedHit;Point? pointerStart;long gestureVersion;
    Task? closeTask;Bitmap? ownedArtwork;IReadOnlyList<AssetSearchHit>? deferredHits;
    public TextBox SearchBox {get;}=new(){Watermark="搜索素材名称、标签或关键词"};
    public MpvVideoHost VideoHost {get;}=new(){IsVisible=false};
    public string Query=>SearchBox.Text??"";
    public bool OwnsPreview {get;private set;}
    public bool IsDragging=>nativeDrag||dragStarting&&pointerHeld;
    public string? PreviewKey {get;set;}
    public AssetSearchHit? PreviewHit=>previewHit;

    public AssetSearchWindow(string query,Func<AssetSearchRequest,CancellationToken,IAsyncEnumerable<AssetSearchResults>> search,SearchWorkspaceActions actions,Func<IReadOnlyList<AssetSearchFolder>> folders)
    {
        this.search=search;this.actions=actions;this.folders=folders;Title="搜索素材";Width=840;Height=560;MinWidth=480;MinHeight=360;WindowStartupLocation=WindowStartupLocation.CenterScreen;
        WindowPlacement.Attach(this, "search");
        var grid=new Grid{Margin=new Thickness(12),RowDefinitions=new RowDefinitions("Auto,Auto,*,Auto"),RowSpacing=6};
        var header=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto"),ColumnSpacing=6};header.Children.Add(SearchBox);grid.Children.Add(header);
        var filterToggle=new Button{Content="筛选",Padding=new Thickness(8,4)};Grid.SetColumn(filterToggle,1);header.Children.Add(filterToggle);
        folder.ItemTemplate=new FuncDataTemplate<AssetSearchFolder>((item,_)=>{var text=new TextBlock{Text=item?.Path,TextTrimming=TextTrimming.CharacterEllipsis};ToolTip.SetTip(text,new TextBlock{Text=item?.Path,TextWrapping=TextWrapping.Wrap,MaxWidth=420});return text;});
        ToolTip.SetTip(folder,"选择搜索目录");
        ToolTip.SetTip(sort, "本地按文件修改时间，云端按上传时间");
        descendants.IsCheckedChanged += (_, _) => { if (ready) _ = RefreshAsync(); };
        loadNext.Click += (_, _) => nextPage?.TrySetResult();
        var filters=new WrapPanel{Orientation=Orientation.Horizontal};foreach(var c in new Control[]{type,sort,tag,folder,descendants}){c.Margin=new Thickness(0,0,6,4);filters.Children.Add(c);}Grid.SetRow(filters,1);grid.Children.Add(filters);
        var filtersExpanded=false;
        filterToggle.Click+=(_,_)=>{filtersExpanded=!filtersExpanded;ApplyCompactLayout();};
        results.Styles.Add(new Avalonia.Styling.Style(x => Avalonia.Styling.Selectors.OfType<ListBoxItem>(x))
        {
            Setters = { new Avalonia.Styling.Setter(ListBoxItem.PaddingProperty, new Thickness(4,2)) }
        });
        results.ItemsSource=rows;results.ItemTemplate=new FuncDataTemplate<AssetSearchHit>((hit,_)=>
        {
            if(hit is null)return new Border();
            var box=new StackPanel{Spacing=1};box.Children.Add(new TextBlock{Text=hit.Name,TextTrimming=TextTrimming.CharacterEllipsis,FontWeight=FontWeight.SemiBold});
            box.Children.Add(new TextBlock{Text=hit.Metadata+" · "+hit.StateLabel,Tag=hit,FontSize=11,Opacity=.85,TextTrimming=TextTrimming.CharacterEllipsis});
            var row=new Border{Child=box,Padding=new Thickness(4,2),Background=Brushes.Transparent,Focusable=true};ToolTip.SetTip(row,new TextBlock{Text=hit.Name+"\n"+hit.Path+"\n按住拖出文件",TextWrapping=TextWrapping.Wrap,MaxWidth=420});
            row.AddHandler(PointerPressedEvent,(s,e)=>RowPressed(row,hit,e),RoutingStrategies.Tunnel);
            row.AddHandler(PointerMovedEvent,async(s,e)=>await RowMovedAsync(row,e),RoutingStrategies.Tunnel);
            row.AddHandler(PointerReleasedEvent,(s,e)=>{pointerHeld=false;if(!nativeDrag){ResetGesture();e.Pointer.Capture(null);}},RoutingStrategies.Tunnel);
            row.PointerCaptureLost+=(_,_)=>{if(!nativeDrag)ResetGesture();};
            return row;
        });body.Children.Add(results);
        var preview=new Grid{RowDefinitions=new RowDefinitions("Auto,Auto,*,Auto,Auto,Auto"),RowSpacing=4};
        var previewHeader=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto"),ColumnSpacing=4};previewHeader.Children.Add(previewName);
        var details=new Button{Content="详情",Padding=new Thickness(6)};details.Click+=async(_,_)=>await OpenDetailsAsync();Grid.SetColumn(details,1);previewHeader.Children.Add(details);preview.Children.Add(previewHeader);
        previewMeta.MaxLines=1;previewMeta.TextTrimming=TextTrimming.CharacterEllipsis;Grid.SetRow(previewMeta,1);preview.Children.Add(previewMeta);
        var viewport=new Grid{MinHeight=60,ClipToBounds=true,Background=Brushes.Black};viewport.Children.Add(image);viewport.Children.Add(waveform);viewport.Children.Add(VideoHost);Grid.SetRow(viewport,2);preview.Children.Add(viewport);
        Grid.SetRow(previewStatus,3);preview.Children.Add(previewStatus);
        var controls=new Grid{ColumnDefinitions=new ColumnDefinitions("Auto,*"),ColumnSpacing=6};controls.Children.Add(play);Grid.SetColumn(position,1);controls.Children.Add(position);Grid.SetRow(controls,4);preview.Children.Add(controls);
        var audio=new WrapPanel{Orientation=Orientation.Horizontal};audio.Children.Add(mute);audio.Children.Add(volume);time.FontSize=11;time.Margin=new Thickness(4,0,0,0);audio.Children.Add(time);Grid.SetRow(audio,5);preview.Children.Add(audio);
        Grid.SetColumn(preview,1);body.Children.Add(preview);Grid.SetRow(body,2);grid.Children.Add(body);
        var footer=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto"),ColumnSpacing=6};var messages=new StackPanel{Spacing=3};messages.Children.Add(status);messages.Children.Add(dragStatus);footer.Children.Add(messages);
        var footerButtons=new StackPanel{Orientation=Orientation.Horizontal,Spacing=6};var previewToggle=new Button{Content="收起预览"};previewToggle.Click+=(_,_)=>{preview.IsVisible=!preview.IsVisible;body.ColumnDefinitions[1].Width=preview.IsVisible?new GridLength(1,GridUnitType.Star):new GridLength(0);previewToggle.Content=preview.IsVisible?"收起预览":"显示预览";};footerButtons.Children.Add(loadNext);footerButtons.Children.Add(previewToggle);
        var close=new Button{Content="关闭"};close.Click+=async(_,_)=>await CloseWorkspaceAsync();footerButtons.Children.Add(close);Grid.SetColumn(footerButtons,1);footer.Children.Add(footerButtons);Grid.SetRow(footer,3);grid.Children.Add(footer);Content=grid;
        play.Click+=async(_,_)=>await MediaAsync("play",0);mute.Click+=async(_,_)=>await MediaAsync("mute",0);
        position.PropertyChanged+=async(_,e)=>{if(e.Property==Slider.ValueProperty&&!suppressMedia)await MediaAsync("seek",position.Value);};
        volume.PropertyChanged+=async(_,e)=>{if(e.Property==Slider.ValueProperty&&!suppressMedia)await MediaAsync("volume",volume.Value);};
        position.AddHandler(PointerPressedEvent,(_,_)=>seeking=true,RoutingStrategies.Tunnel);position.AddHandler(PointerReleasedEvent,(_,_)=>seeking=false,RoutingStrategies.Tunnel);position.PointerCaptureLost+=(_,_)=>seeking=false;
        waveform.SeekRequested+=async(_,fraction)=>await MediaAsync("seek",fraction*position.Maximum);
        VideoHost.HostReady+=(_,_)=>{if(!closed)actions.RefreshVideo();};
        SearchBox.Text=query;SearchBox.TextChanged+=(_,_)=>{if(ready)WindowsImeCompatibility.DeferSearch(SearchBox,()=>_ = RefreshAsync());};
        tag.TextChanged+=(_,_)=>{if(ready)WindowsImeCompatibility.DeferSearch(tag,()=>_ = RefreshAsync());};
        foreach(var combo in new[]{type,sort})combo.SelectionChanged+=(_,_)=>{if(ready)_=RefreshAsync();};
        folder.SelectionChanged+=(_,_)=>{if(ready&&!updatingFolders)_=RefreshAsync();};
        results.SelectionChanged+=async(_,_)=>{if(!updatingRows&&ready)await PreviewSelectionAsync();};
        AddHandler(KeyDownEvent, async (_,e) =>
        {
            if (WindowsImeCompatibility.IsComposing(SearchBox)) return;
            if (e.Key is Key.Down or Key.Up && SearchBox.IsFocused && rows.Count > 0)
            {
                e.Handled = true;
                results.SelectedIndex = Math.Clamp(results.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, rows.Count - 1);
                results.ScrollIntoView(results.SelectedIndex);
                return;
            }
            if (ShortcutRuntime.Matches("search.open",e)){e.Handled=true;FocusSearch();}else if(ShortcutRuntime.Matches("search.close",e)){e.Handled=true;await CloseWorkspaceAsync();}},RoutingStrategies.Tunnel);
        Opened+=(_,_)=>{ApplyCompactLayout();ready=true;_ = RefreshAsync();};
        Closing+=(_,e)=>{if(allowClose)return;e.Cancel=true;if(nativeDrag){dragStatus.Text="请先结束或取消当前拖放。";return;}_=CloseWorkspaceAsync();};
        AssetPreviewStatus.Changed+=PreviewStatusChanged;
        Closed+=(_,_)=>{AssetPreviewStatus.Changed-=PreviewStatusChanged;closed=true;ready=false;DisposeArtwork();lifetime.Dispose();};
        void ApplyCompactLayout()
        {
            var compact=Bounds.Width<640||Bounds.Height<480;
            filters.IsVisible=!compact||filtersExpanded;
            filterToggle.IsVisible=compact;
            filterToggle.Content=filtersExpanded?"收起筛选":"筛选";
            body.ColumnDefinitions[0].Width=new GridLength(Bounds.Width<760?1.45:1.6,GridUnitType.Star);
            previewMeta.IsVisible=!compact;
            previewName.MaxLines=compact?1:2;
            previewStatus.MaxLines=compact?1:3;
            previewStatus.TextTrimming=TextTrimming.CharacterEllipsis;
            ToolTip.SetTip(previewStatus,previewStatus.Text);
            time.IsVisible=!compact;
            volume.IsVisible=true;
            status.MaxLines=1;status.TextTrimming=TextTrimming.CharacterEllipsis;
            dragStatus.MaxLines=1;dragStatus.TextTrimming=TextTrimming.CharacterEllipsis;
        }
        SizeChanged+=(_,_)=>ApplyCompactLayout();
        ResetPreviewVisuals();
    }
    public void FocusSearch(){if(IsDragging||closed)return;WindowActivationCoordinator.Restore(this,"global.search");Dispatcher.UIThread.Post(()=>{if(!closed)SearchBox.Focus();},DispatcherPriority.Input);}
    void ResetFolderSelection(){updatingFolders=true;try{folder.ItemsSource=new[]{AssetSearchFolder.All};folder.SelectedIndex=0;folderSnapshot=[];folderNotice="";}finally{updatingFolders=false;}}
    void SyncFolders()
    {
        var snapshot=folders();if(snapshot.SequenceEqual(folderSnapshot))return;
        var previous=folder.SelectedItem as AssetSearchFolder;folderSnapshot=snapshot;
        updatingFolders=true;
        try{folder.ItemsSource=snapshot;folder.SelectedItem=snapshot.FirstOrDefault(f=>f.Key==previous?.Key)??AssetSearchFolder.All;
            if(previous is not null&&previous.Key!="all"&&((AssetSearchFolder)folder.SelectedItem).Key=="all")folderNotice="目录已不可用，已切换至所有文件夹。";
        }finally{updatingFolders=false;}
    }
    public void FoldersChanged(bool cloud){if(ready&&!folders().SequenceEqual(folderSnapshot))_ = RefreshAsync();}
    internal async Task RefreshAsync()
    {
        cancellation?.Cancel();cancellation?.Dispose();cancellation=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);var token=cancellation.Token;var request=++generation;SyncFolders();status.Text="正在搜索…";
        try
        {
            loadNext.IsVisible = false;
            await foreach(var update in search(Filters,token))
            {
                if(!ready||token.IsCancellationRequested||request!=generation)return;
                if(nativeDrag)deferredHits=update.Hits;else ApplyHits(update.Hits);
                status.Text=$"{update.Hits.Count} 个结果"+(update.Notice.Length>0?" · "+update.Notice:"")+(folderNotice.Length>0?" · "+folderNotice:"");
                if (update.HasMore)
                {
                    nextPage = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    loadNext.IsVisible = true;
                    await nextPage.Task.WaitAsync(token);
                    token.ThrowIfCancellationRequested();
                    loadNext.IsVisible = false;
                    status.Text = "正在加载更多云端素材…";
                }
            }
        }
        catch(OperationCanceledException){}
        catch(Exception ex){if(request==generation&&ready){ApplyHits([]);status.Text=ex.Message;}}
    }
    void ApplyHits(IReadOnlyList<AssetSearchHit> hits)
    {
        var previous=(results.SelectedItem as AssetSearchHit)?.Key;updatingRows=true;
        try
        {
            rows.ReplaceWith(hits);
            results.SelectedItem = hits.FirstOrDefault(h => h.Key == previous);
            if (results.SelectedIndex >= 0) results.ScrollIntoView(results.SelectedIndex);
        }
        finally { updatingRows=false; }
        if(previous is not null&&results.SelectedItem is null){ResetGesture();CancelPreparation();_=ClearPreviewAsync();}
        else if(results.SelectedItem is AssetSearchHit retained&&OwnsPreview){previewHit=retained;previewName.Text=retained.Name;previewMeta.Text=retained.Metadata;}
    }
    internal async Task<string> PrepareFileAsync(AssetSearchHit hit,CancellationToken token)
    {
        if(!prepared.TryGetValue(hit.Key,out var entry)||entry.Task.IsCanceled||entry.Task.IsFaulted||entry.Task.IsCompletedSuccessfully&&!File.Exists(entry.Task.Result))
        {
            var cancel=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);entry=(cancel,actions.PrepareFile(hit,cancel.Token));prepared[hit.Key]=entry;
        }
        return await entry.Task.WaitAsync(token);
    }
    async Task PreviewSelectionAsync()
    {
        var hit=results.SelectedItem as AssetSearchHit;
        if(hit is null){await ClearPreviewAsync();return;}
        if(previewHit?.Key==hit.Key&&OwnsPreview)return;
        previewCancellation?.Cancel();previewCancellation?.Dispose();previewCancellation=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);var token=previewCancellation.Token;var version=++previewGeneration;
        previewHit=hit;OwnsPreview=true;PreviewKey=null;ResetPreviewVisuals();previewName.Text=hit.Name;ToolTip.SetTip(previewName,hit.Name);previewMeta.Text=hit.Metadata;previewStatus.Text="正在准备预览…";
        waveform.IsVisible=hit.MediaType==LocalMediaType.Audio;image.IsVisible=hit.MediaType==LocalMediaType.Image;VideoHost.IsVisible=hit.MediaType==LocalMediaType.Video;
        var attempt=AssetPreviewStatus.Begin(hit.Key,hit.Revision);
        try
        {
            await Task.Delay(hit.Asset is ApiAsset ? 120 : 35, token);
            await actions.Preview(hit, token);
            if (version == previewGeneration && !token.IsCancellationRequested)
            {
                if (hit.MediaType == LocalMediaType.Image) AssetPreviewStatus.Complete(attempt, PreviewCondition.Ready);
                previewStatus.Text = hit.MediaType == LocalMediaType.Image ? "图片预览" : "";
            }
        }
        catch(OperationCanceledException){AssetPreviewStatus.Cancel(attempt);}
        catch(Exception ex){if(version==previewGeneration&&!closed){if(hit.Asset is LocalAsset local)AssetPreviewStatus.Fail(attempt,local.FullPath);else AssetPreviewStatus.Complete(attempt,PreviewCondition.Failed);previewStatus.Text="预览失败："+ex.Message;OwnsPreview=false;await actions.StopPreview();}}
    }
    void PreviewStatusChanged(string key)
    {
        if(closed)return;
        foreach(var text in results.GetVisualDescendants().OfType<TextBlock>())
            if(text.Tag is AssetSearchHit hit&&hit.Key==key)text.Text=hit.Metadata+" · "+hit.StateLabel;
        if(previewHit is {} selected&&selected.Key==key)previewMeta.Text=selected.Metadata+" · "+selected.StateLabel;
    }
    internal async Task ClearPreviewAsync()
    {
        previewCancellation?.Cancel();previewGeneration++;OwnsPreview=false;PreviewKey=null;previewHit=null;ResetPreviewVisuals();
        try{await actions.StopPreview();}catch(ObjectDisposedException)when(closed){}
    }
    void ResetPreviewVisuals(){DisposeArtwork();image.IsVisible=false;waveform.Source=null;waveform.IsVisible=false;VideoHost.IsVisible=false;play.IsEnabled=position.IsEnabled=mute.IsEnabled=volume.IsEnabled=false;time.Text="00:00 / --:--";previewName.Text="选择素材以预览";previewMeta.Text="";}
    public void SetArtwork(Bitmap bitmap){DisposeArtwork();ownedArtwork=bitmap;if(previewHit?.MediaType==LocalMediaType.Audio)waveform.Source=bitmap;else image.Source=bitmap;}
    void DisposeArtwork(){image.Source=null;waveform.Source=null;ownedArtwork?.Dispose();ownedArtwork=null;}
    public void UpdatePlayback(PlaybackEngineState state,double currentVolume,bool muted)
    {
        if(!OwnsPreview||closed)return;
        var same=PreviewKey is not null&&state.CurrentItemKey==PreviewKey;var media=same&&state.Duration is {TotalSeconds:>0};
        suppressMedia=true;position.Maximum=Math.Max(1,same?state.Duration?.TotalSeconds??1:1);if(!seeking)position.Value=same?Math.Clamp(state.Position.TotalSeconds,0,position.Maximum):0;volume.Value=currentVolume;suppressMedia=false;
        play.IsEnabled=mute.IsEnabled=volume.IsEnabled=media;position.IsEnabled=media;play.Content=state.Status==PlaybackStatus.Playing&&same?"Ⅱ":"▶";mute.Content=muted?"静音":"扬声器";
        time.Text=same?$"{Clock(state.Position)} / {Clock(state.Duration)}":"00:00 / --:--";waveform.Position=position.Value/position.Maximum;
        if(same&&state.Status==PlaybackStatus.Failed)previewStatus.Text="播放失败："+state.Error;
    }
    static string Clock(TimeSpan? value)=>value is {} t?(t.TotalHours>=1?t.ToString(@"hh\:mm\:ss"):t.ToString(@"mm\:ss")):"--:--";
    async Task MediaAsync(string command,double value){if(closed)return;try{if(!OwnsPreview&&command=="play")await PreviewSelectionAsync();else if(OwnsPreview)await actions.Control(command,value);}catch(Exception ex){previewStatus.Text=ex.Message;}}
    async Task OpenDetailsAsync(){if(results.SelectedItem is not AssetSearchHit hit)return;try{await ClearPreviewAsync();await actions.Details(hit);}catch(Exception ex){status.Text=ex.Message;}}
    void RowPressed(Control row,AssetSearchHit hit,PointerPressedEventArgs e)
    {
        if(!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed||nativeDrag)return;
        ResetGesture();pressedHit=hit;pointerHeld=true;pointerStart=e.GetPosition(this);results.SelectedItem=hit;row.Focus();e.Pointer.Capture(row);e.Handled=true;
    }
    async Task RowMovedAsync(Control row,PointerEventArgs e)
    {
        if(dragStarting||nativeDrag||pressedHit is not {} hit||pointerStart is not {} origin||!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed||!FileDragService.PastThreshold(origin,e.GetPosition(this)))return;
        var version=gestureVersion;dragStarting=true;pointerStart=null;
        try
        {
            dragStatus.Text="正在准备可拖出的本地文件…";var path=await PrepareFileAsync(hit,lifetime.Token);var file=await FileDragService.ResolveAsync(this,path,lifetime.Token);
            if(!CanContinueDrag(version)||!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed){dragStatus.Text="素材已准备好，请重新拖动一次。";return;}
            // Check account/permissions again even when the preparation task was cached.
            await actions.PrepareFile(hit,lifetime.Token);
            if(!CanContinueDrag(version)||!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)return;
            var data=FileDragService.CreateData([file]);nativeDrag=true;e.Pointer.Capture(null);dragStatus.Text="正在拖出："+hit.Name;
            var effect=await FileDragService.RunAsync(e,data);dragStatus.Text=effect==DragDropEffects.None?"拖放已取消，原文件保持不变。":"文件拖放已交给目标软件。";
        }
        catch(OperationCanceledException){if(!closed)dragStatus.Text="已取消准备或拖放。";}
        catch(Exception ex){if(!closed)dragStatus.Text="无法拖出："+ex.Message;}
        finally{nativeDrag=false;dragStarting=false;ResetGesture();if(deferredHits is {} hits){deferredHits=null;if(ready)ApplyHits(hits);}}
    }
    bool CanContinueDrag(long version)=>!closed&&pointerHeld&&pressedHit is not null&&version==gestureVersion;
    void ResetGesture(){gestureVersion++;pressedHit=null;pointerStart=null;pointerHeld=false;}
    void CancelPreparation(){foreach(var x in prepared.Values){x.Cancellation.Cancel();x.Cancellation.Dispose();}prepared.Clear();}
    public async void AccountChanged(){cancellation?.Cancel();generation++;deferredHits=null;
        var wasReady=ready;
        ready=false;
        SearchBox.Text="";tag.Text="";type.SelectedIndex=0;sort.SelectedIndex=0;
        ResetFolderSelection();ready=wasReady;CancelPreparation();ResetGesture();updatingRows=true;rows.Clear();updatingRows=false;await ClearPreviewAsync();if(ready)await RefreshAsync();}
    public Task CloseWorkspaceAsync()
    {
        if(closeTask is not null)return closeTask;
        if(nativeDrag){dragStatus.Text="请先结束或取消当前拖放。";return Task.CompletedTask;}
        return closeTask=CloseCoreAsync();
    }
    async Task CloseCoreAsync()
    {
        using var trace=WindowLifecycleDiagnostics.Phase("search.close");
        ready=false;cancellation?.Cancel();lifetime.Cancel();CancelPreparation();ResetGesture();
        try{await ClearPreviewAsync();}finally{allowClose=true;Close();}
    }
}
