using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using InternalAssetLibrary.Client.Core.Http;
using InternalAssetLibrary.Client.Core.LocalAssets;
using InternalAssetLibrary.Client.Core.Settings;
using InternalAssetLibrary.Client.Services;
using InternalAssetLibrary.Client.ViewModels;

namespace InternalAssetLibrary.Client;

public sealed partial class MainWindow
{
    GlobalHotkeyService? _globalHotkeys;
    readonly Dictionary<string,string> _globalShortcutErrors=[];
    AssetSearchWindow? _assetSearchWindow;
    ShortcutSettingsWindow? _shortcutSettingsWindow;
    bool _searchDetailSelection;
    private AssetSearchRequest? _lastSearch;
    IDisposable? _searchSelectedCard;

    private void InitializeUnifiedShortcuts()
    {
        WindowLifecycleDiagnostics.Configure(()=>new{Main=WindowLifecycleDiagnostics.State(this),Search=_assetSearchWindow is {} search?WindowLifecycleDiagnostics.State(search):null,
            CloseAction=_settings.CloseAction.ToString(),_settings.AskOnClose,_closeDecisionInProgress,_shutdownStarted,SearchOwnsMedia=_searchPreviewOwned,
            DetailMedia=_detailPlayback?.CurrentItem?.MediaType.ToString(),PlayerMedia=_playerPlayback?.CurrentItem?.MediaType.ToString(),
            UploadTasks=UploadTransferItems.Count,DownloadTasks=DownloadTransferItems.Count});
        if (_globalHotkeys is not null) return;
        ShortcutRuntime.Settings=ApplicationShortcuts.Load(_settings,out var recovered);
        if (!recovered && _settings.Shortcuts is { UpdatedGlobalDefaults: false })
            _settings = _settings with { Shortcuts = ShortcutRuntime.Settings };
        if(recovered)ShowTransientNotification("快捷键配置无效，已使用安全默认值；原文件未因恢复而立即改写。");
        try
        {
            _globalHotkeys=new GlobalHotkeyService();_globalHotkeys.Pressed+=GlobalShortcutPressed;
            var startup=ApplicationShortcuts.Defaults();foreach(var key in startup.Bindings.Keys.ToArray())startup.Bindings[key]=startup.Bindings[key] with{Enabled=false};
            foreach(var command in ApplicationShortcuts.Commands.Where(c=>c.Scope=="global"))
            {
                startup.Bindings[command.Id]=ShortcutRuntime.Settings.Bindings[command.Id];
                try{using var update=_globalHotkeys.Prepare(startup);update.Commit();}
                catch (Exception ex)
                {
                    _globalShortcutErrors[command.Id] = ex.Message;
                    startup.Bindings[command.Id] = startup.Bindings[command.Id] with { Enabled = false };
                }
            }
            if (_globalShortcutErrors.Count > 0)
                ShowTransientNotification(UiLocalization.Format("{0} 个全局快捷键不可用，请查看快捷键设置。", _globalShortcutErrors.Count));
        }
        catch(Exception ex){_globalShortcutErrors["platform"]=ex.Message;ShowTransientNotification("全局快捷键不可用："+ex.Message);}
    }
    private void DisposeUnifiedShortcuts()
    {
        ShortcutRuntime.Capture=null;_globalHotkeys?.Dispose();_globalHotkeys=null;
        _assetSearchWindow?.Close();_shortcutSettingsWindow?.Close();_searchSelectedCard?.Dispose();
    }
    private async Task SaveUnifiedShortcutsAsync(ApplicationShortcutSettings candidate)
    {
        var normalized=ApplicationShortcuts.Normalize(candidate);
        if(_globalHotkeys is null&&ApplicationShortcuts.Commands.Any(c=>c.Scope=="global"&&normalized.Bindings[c.Id].Enabled&&!string.IsNullOrWhiteSpace(normalized.Bindings[c.Id].Gesture)))throw new InvalidOperationException("Windows全局服务不可用；请先禁用全局项或重新启动客户端。");
        using var update=_globalHotkeys?.Prepare(normalized);
        var settings=_settings with{Shortcuts=normalized};
        await _settingsStore.SaveAsync(settings); // Keep old registrations/mapping until the atomic settings write succeeds.
        update?.Commit();_settings=settings;ShortcutRuntime.Settings=normalized;_globalShortcutErrors.Clear();
        OperationFeedback.Report(this,"快捷键设置已保存。",ToastSeverity.Success);
    }
    private void OpenShortcutSettings_OnClick(object? sender,RoutedEventArgs e)=>OpenShortcutSettings();
    private async void OpenShortcutSettings()
    {
        if(_shortcutSettingsWindow is { } open){open.Activate();return;}
        var status=string.Join("；",ApplicationShortcuts.Commands.Where(c=>c.Scope=="global").Select(c=>c.Name+"："+(_globalHotkeys?.ActiveCommands.ContainsKey(c.Id)==true?"已注册 "+_globalHotkeys.ActiveCommands[c.Id]:_globalShortcutErrors.GetValueOrDefault(c.Id,"未启用/未注册"))));
        _shortcutSettingsWindow=new ShortcutSettingsWindow(ShortcutRuntime.Settings,SaveUnifiedShortcutsAsync,status){Icon=Icon};
        try{await _shortcutSettingsWindow.ShowDialog(this);}finally{_shortcutSettingsWindow=null;ShortcutRuntime.Capture=null;}
    }
    private void GlobalShortcutPressed(string id)
    {
        WindowLifecycleDiagnostics.Event("hotkey.received",this,new{Command=id});
        if(_shutdownStarted||ShortcutRuntime.Capture is not null||_assetSearchWindow?.IsDragging==true)return;
        if(id=="global.search")_ = OpenGlobalSearchSafelyAsync();
        else if(id=="global.open")RestoreForShortcut();
    }
    private void RestoreForShortcut()
    {
        WindowActivationCoordinator.Restore(this,"global.open");
    }
    private Task OpenGlobalSearchSafelyAsync()
    {
        if(WindowActivationCoordinator.HasModal(this))
        {
            WindowActivationCoordinator.Restore(this,"search.modal");
            ShowTransientNotification("请完成当前对话框后再次搜索。");
        }
        else if(!_shutdownStarted)OpenAssetSearch();
        return Task.CompletedTask;
    }
    private void OpenAssetSearch()
    {
        if(_assetSearchWindow is { } existing){existing.FocusSearch();return;}
        _assetSearchWindow=new AssetSearchWindow(_lastSearch?.Query ?? "",SearchAssetsAsync,
            new SearchWorkspaceActions(PrepareSearchFileAsync,PreviewSearchFileAsync,hit=>OpenSearchHitAsync(hit,true),ReleaseSearchPreviewAsync,ControlSearchPreviewAsync,UpdateBrowserPlaybackBar),SearchFoldersAsync){Icon=Icon};
        var window=_assetSearchWindow;
        window.RestoreFilters(_lastSearch);
        window.Position=WindowActivationCoordinator.LaunchPoint();
        window.Closed+=(_,_)=>{_lastSearch=window.Filters;_assetSearchWindow=null;};
        window.ShowActivated=false;window.Show();window.ShowActivated=true;window.FocusSearch();
    }
    private async IAsyncEnumerable<AssetSearchResults> SearchAssetsAsync(
        AssetSearchRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        var folder = request.Folder;
        var hits = new List<AssetSearchHit>();
        if (folder?.Cloud != true)
        {
            var types = request.Type switch { 1 => new[] { LocalMediaType.Audio }, 2 => [LocalMediaType.Video], 3 => [LocalMediaType.Image], _ => Array.Empty<LocalMediaType>() };
            var catalog = _catalog;
            hits.AddRange(await Task.Run(() =>
            {
                var roots = catalog.Folders.ToDictionary(f => f.Id, f => Path.GetFileName(Path.TrimEndingDirectorySeparator(f.Path)));
                var candidates = LocalAssetSearch.Scope(catalog.Assets, folder?.FolderId, folder?.RelativeDirectory);
                if (!request.Descendants && folder?.FolderId != null)
                    candidates = candidates.Where(asset => StringComparer.OrdinalIgnoreCase.Equals(
                        NormalizeSearchDirectory(Path.GetDirectoryName(asset.RelativePath)), folder.RelativeDirectory)).ToArray();
                var matches = LocalAssetSearch.Apply(candidates, new LocalAssetQuery
                {
                    SearchText = request.Query, Tags = string.IsNullOrWhiteSpace(request.Tag) ? [] : [request.Tag.Trim()], MediaTypes = types
                });
                token.ThrowIfCancellationRequested();
                return matches.Select(a => new AssetSearchHit(a.FileName,
                    roots.GetValueOrDefault(a.FolderId) + "/" + a.RelativePath, a.MediaType.ToString(), a, null)).ToArray();
            }, token));
        }
        if (folder is { Cloud: false, FolderId: not null })
        {
            yield return new(SortSearchHits(hits, request.Sort));
            yield break;
        }
        var api = _api;
        var user = _currentUser?.Id;
        if (api is null || user is null || !HasCurrentUserPermission("assets.browse"))
        {
            yield return new(SortSearchHits(hits, request.Sort), "云端未登录或无浏览权限；本地搜索可用。");
            yield break;
        }
        // Local matches appear immediately; cloud latency/failure cannot hide them.
        yield return new(SortSearchHits(hits, request.Sort), "正在搜索云端…");
        var query = new ApiAssetListQuery(Search: request.Query, PageSize: 100,
            Category: request.Type switch { 2 => ApiAssetCategory.Video, 3 => ApiAssetCategory.Image, _ => null },
            AudioOnly: request.Type == 1, Tag: string.IsNullOrWhiteSpace(request.Tag) ? null : request.Tag.Trim(),
            FolderId: folder?.Cloud == true ? folder.FolderId : null,
            RootOnly: folder?.RootOnly == true && !request.Descendants,
            IncludeDescendantFolders: request.Descendants,
            Sort: request.Sort switch { 1 or 3 => ApiAssetSort.UploadedAt, 2 => ApiAssetSort.Size, _ => ApiAssetSort.Name },
            Order: request.Sort is 1 or 2 ? ApiSortOrder.Descending : ApiSortOrder.Ascending);
        var ids = new HashSet<Guid>();
        while (true)
        {
            ApiPage<ApiAsset>? page = null;
            try
            {
                if (query.Page == 1 && _cloudFolders.Count == 0) await RefreshCloudFoldersAsync(token);
                page = await ReadAssetPageAsync(api, query, token);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { /* Keep the local results and all completed pages. */ }
            token.ThrowIfCancellationRequested();
            if (_currentUser?.Id != user || _api != api) throw new OperationCanceledException();
            if (page == null)
            {
                yield return new(SortSearchHits(hits, request.Sort), "云端读取失败，已保留现有结果。");
                yield break;
            }
            hits.AddRange(page.Items.Where(asset => ids.Add(asset.Id)).Select(asset =>
                new AssetSearchHit(asset.Name, BuildCloudAssetFolderPath(asset),
                    asset.Category is ApiAssetCategory.Bgm or ApiAssetCategory.SoundEffect ? "音频" : asset.Category.ToString(), asset, user)));
            var more = page.Items.Count > 0 && page.Page * page.PageSize < page.Total;
            yield return new(SortSearchHits(hits, request.Sort), more ? $"云端已加载 {ids.Count} / {page.Total}" : "", more);
            if (!more) yield break;
            query = query with { Page = query.Page + 1 };
        }
    }

    private static IReadOnlyList<AssetSearchHit> SortSearchHits(IEnumerable<AssetSearchHit> hits, int sort) =>
        (sort switch
        {
            1 => hits.OrderByDescending(h => h.Asset is LocalAsset local ? local.LastWriteTimeUtc : ((ApiAsset)h.Asset).UploadedAt),
            3 => hits.OrderBy(h => h.Asset is LocalAsset local ? local.LastWriteTimeUtc : ((ApiAsset)h.Asset).UploadedAt),
            2 => hits.OrderByDescending(h => h.Asset is LocalAsset local ? local.SizeBytes : ((ApiAsset)h.Asset).SizeBytes),
            _ => hits.OrderBy(h => h.Name, StringComparer.OrdinalIgnoreCase)
        }).ThenBy(h => h.Key, StringComparer.Ordinal).ToArray();

    private async Task OpenSearchHitAsync(AssetSearchHit hit,bool details)
    {
        if(hit.AccountId is { } account&&_currentUser?.Id!=account)throw new InvalidOperationException("账号已切换，请重新搜索。");
        IDisposable card;
        if(hit.Asset is LocalAsset local){var vm=AssetCardViewModel.FromLocalAsset(local);SelectLocalAsset(vm);card=vm;}
        else if(hit.Asset is ApiAsset cloud){var vm=new CloudAssetCardViewModel(cloud,hit.Path);SelectCloudAsset(vm);card=vm;}
        else return;
        _searchSelectedCard?.Dispose();_searchSelectedCard=card;_searchDetailSelection=true;UpdateSelectionActions();
        _isDetailSidebarExpanded=true;ShowDetailWindow();
        if(details)return; // Search video/image preview uses the existing visible render host even over an editor.
        await _playerPlayback.PauseAsync();await EditorWorkspace.PausePreviewForSearchAsync();
        if(_selectedLocalAsset is { } selected)await BeginSelectedLocalPreviewAsync(selected);
        else if(_selectedCloudAsset is { } selectedCloud)await BeginSelectedCloudPreviewAsync(selectedCloud);
    }
    private void TransferHub_OnClick(object? sender,RoutedEventArgs e)=>NavigateTo("transfers");
    private void OpenWebAdmin_OnClick(object? sender,RoutedEventArgs e)
    {
        if(_currentUser?.IsAdmin!=true||_serverOrigin is null){ShowTransientNotification("网页管理需要连接服务并使用管理员账号。");return;}
        try{var uri=new Uri(_serverOrigin.GetLeftPart(UriPartial.Authority)+"/admin");Process.Start(new ProcessStartInfo(uri.AbsoluteUri){UseShellExecute=true});}
        catch(Exception ex){ShowTransientNotification("无法打开网页管理："+ex.Message);}
    }
    private async Task DispatchShortcutAsync(string command)
    {
        switch(command)
        {
            case "search.open":await OpenGlobalSearchSafelyAsync();return;
            case "nav.local":NavigateTo("local");return;case "nav.cloud":NavigateTo("shared");return;
            case "nav.transfers":NavigateTo("transfers");return;case "nav.settings":NavigateTo("settings");return;
            case "nav.users":CurrentUserAvatar_OnClick(null,new RoutedEventArgs());return;
            case "folder.back":if(_activePage=="shared")CloudFolderBack_OnClick(null,new RoutedEventArgs());return;
            case "folder.create":if(_activePage=="shared")CreateCloudFolder_OnClick(null,new RoutedEventArgs());return;
            case "browser.refresh":if(_activePage=="shared")await RefreshCloudLibraryAsync();else RefreshLocal_OnClick(null,new RoutedEventArgs());return;
            case "browser.preview":DetailPlayPause_OnClick(null,new RoutedEventArgs());return;
            case "browser.details":if(TrySelectSingleDetailAsset()){_isDetailSidebarExpanded=true;UpdateDetailSidebarLayout(true);}return;
            case "browser.upload":ToolbarUpload_OnClick(null,new RoutedEventArgs());return;
            case "browser.download":
                if (_activePage != "shared") return;
                if (VisibleCloudAssets.Any(x => x.IsSelected))
                {
                    if (BatchDownloadCloudAssetsButton.IsEnabled) BatchDownloadCloudAssets_OnClick(null, new RoutedEventArgs());
                }
                else if (TrySelectSingleDetailAsset()) DownloadSelectedCloudAsset_OnClick(null, new RoutedEventArgs());
                return;
            case "browser.recycle":
                if (_activePage != "shared") return;
                if (VisibleCloudAssets.Any(x => x.IsSelected))
                {
                    if (BatchRecycleCloudAssetsButton.IsEnabled) BatchRecycleCloudAssets_OnClick(null, new RoutedEventArgs());
                    else ShowTransientNotification("当前所选素材不支持批量移入回收站。");
                }
                else if (TrySelectSingleDetailAsset()) RecycleSelectedCloudAsset_OnClick(null, new RoutedEventArgs());
                return;
            case "player.mute":await _playerPlayback.SetMutedAsync(!_playerPlayback.IsMuted);return;
            case "player.previous":PlayerPrevious_OnClick(null,new RoutedEventArgs());return;case "player.next":PlayerNext_OnClick(null,new RoutedEventArgs());return;
        }
        if(command.StartsWith("player.")&&Enum.TryParse<PlaybackShortcutAction>(command[7..],out var playback)){await ExecutePlaybackShortcutAsync(playback);return;}
        if(command.StartsWith("editor."))
        {
            if(command=="editor.export"&&_editorWorkflowCancellation is not null){ConfirmEditorWorkflow_OnClick(null,new RoutedEventArgs());return;}
            if(command=="editor.open"&&_editorWorkflowCancellation is not null){ShowTransientNotification("当前编辑任务已锁定源素材，请先完成或取消。");return;}
            await EditorWorkspace.ExecuteShortcutAsync(command);
        }
    }
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] static extern bool SetForegroundWindow(IntPtr window);
}
