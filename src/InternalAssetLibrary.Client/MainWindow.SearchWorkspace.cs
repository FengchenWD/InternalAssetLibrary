using Avalonia.Media.Imaging;
using InternalAssetLibrary.Client.Core.Http;
using InternalAssetLibrary.Client.Core.LocalAssets;
using InternalAssetLibrary.Client.Core.Playback;
namespace InternalAssetLibrary.Client;

public sealed partial class MainWindow
{
    readonly SemaphoreSlim _searchPreviewGate=new(1,1);
    bool _searchPreviewOwned;
    private void ValidateSearchHit(AssetSearchHit hit, bool download = false)
    {
        if(_shutdownStarted)throw new OperationCanceledException();
        if(hit.AccountId is {} account && (_currentUser?.Id!=account || _api is null || !HasCurrentUserPermission("assets.browse") || !HasCurrentUserPermission(download ? "assets.download" : "assets.preview")))
            throw new InvalidOperationException(download ? "请检查当前账号的下载权限。" : "请检查当前账号的预览权限。");
    }
    private async Task<string> PrepareSearchFileAsync(AssetSearchHit hit,CancellationToken token)
    {
        ValidateSearchHit(hit, download: true);token.ThrowIfCancellationRequested();
        if(hit.Asset is LocalAsset local)
        {
            if(!local.IsAvailable||!File.Exists(local.FullPath))throw new IOException("本地素材当前不可读取。");
            return local.FullPath;
        }
        if(hit.Asset is not ApiAsset cloud||!cloud.HasOriginal||_transferService is null)throw new InvalidOperationException("云端素材没有可读取的原文件。");
        var capturedApi=_api;
        var cached=await _transferService.FindDownloadedAsync(cloud,cancellationToken:token);
        var path=cached?.FullPath;
        if(path is null)
        {
            // The configured download folder is user-owned persistent storage; first use may precede its creation.
            if(_settings.DownloadToDefaultDirectory&&!string.IsNullOrWhiteSpace(_settings.PersistentDownloadDirectory))
                Directory.CreateDirectory(_settings.PersistentDownloadDirectory);
            var directory=await PersistentCloudDragDirectoryAsync();ValidateSearchHit(hit, download: true);token.ThrowIfCancellationRequested();
            path=await EnsureCloudAssetDownloadedAsync(cloud,directory,token);
        }
        ValidateSearchHit(hit, download: true);token.ThrowIfCancellationRequested();
        if(!ReferenceEquals(capturedApi,_api))throw new OperationCanceledException();
        return path is not null&&File.Exists(path)?path:throw new IOException("云端文件尚未准备好。");
    }
    private async Task PreviewSearchFileAsync(AssetSearchHit hit, CancellationToken token)
    {
        var window=_assetSearchWindow??throw new OperationCanceledException();
        await _searchPreviewGate.WaitAsync(token);
        try
        {
            ValidateSearchHit(hit);token.ThrowIfCancellationRequested();
            var enteringSearch = !_searchPreviewOwned;
            _searchPreviewOwned=true;
            if (enteringSearch)
            {
                await _playerPlayback.PauseAsync();
                await EditorWorkspace.PausePreviewForSearchAsync();
            }
            if (_detailPlayback.State.Status == PlaybackStatus.Playing)
                await Task.Run(() => _detailPlayback.PauseAsync(token), token);
            string path;
            if (hit.Asset is LocalAsset source)
            {
                if (!source.IsAvailable) throw new IOException("本地素材不可用。");
                path = source.FullPath;
            }
            else
            {
                var cloud = (ApiAsset)hit.Asset;
                path = await ResolveCloudPreviewPathAsync(cloud, false, token)
                    ?? throw new IOException("云端预览尚未就绪，可拖出或下载原件。");
            }
            token.ThrowIfCancellationRequested();
            ValidateSearchHit(hit);
            var staticImage = hit.MediaType == LocalMediaType.Image && !await Task.Run(() => IsAnimatedImage(path), token);
            if (staticImage)
                await StopDetailPreviewAsync(savePosition:true);
            token.ThrowIfCancellationRequested();
            _isDetailSidebarExpanded=false;_detailWindow?.Hide();
            if (staticImage)
            {
                var thumbnail=await _mediaThumbnailService.GetOrCreateAsync(path,960,token);token.ThrowIfCancellationRequested();
                if(thumbnail is null)throw new IOException("无法生成图片预览。");
                await ShowSearchArtworkAsync(window, thumbnail.CachePath, token);
            }
            else
            {
                var item=hit.Asset is LocalAsset local?CreateLocalPlaybackItem(local):CreateCloudPlaybackItem((ApiAsset)hit.Asset,path);
                window.PreviewKey=item.Key;
                var operation=BeginDetailPreviewOperation(DetailPreviewMode.Selected,item.Key);
                var registration=token.Register(()=>operation.Source.Cancel());
                try{await OpenDetailPreviewAsync(item,operation);token.ThrowIfCancellationRequested();}
                finally{registration.Dispose();FinishDetailPreviewOperation(operation);}
                if(_detailPlayback.State.Status==PlaybackStatus.Failed)throw new IOException(_detailPlayback.State.Error??"播放失败。");
                if(hit.MediaType==LocalMediaType.Audio)
                {
                    var wave=await _mediaThumbnailService.GetOrCreateWaveformAsync(path,960,token);token.ThrowIfCancellationRequested();
                    if (wave != null) await ShowSearchArtworkAsync(window, wave.CachePath, token);
                }
            }
            UpdateBrowserPlaybackBar();
        }
        finally{_searchPreviewGate.Release();}
    }
    private static async Task ShowSearchArtworkAsync(AssetSearchWindow window, string path, CancellationToken token)
    {
        var bitmap = await Task.Run(() => new Bitmap(path), token);
        if (token.IsCancellationRequested) bitmap.Dispose();
        else window.SetArtwork(bitmap);
    }

    private async Task ReleaseSearchPreviewAsync()
    {
        await _searchPreviewGate.WaitAsync();
        try
        {
            if(!_searchPreviewOwned)return;
            _searchPreviewOwned=false;
            DetailVideoHost.PresentIn(null);
            if(!_playbackDisposed)await StopDetailPreviewAsync(savePosition:true);
        }
        finally{_searchPreviewGate.Release();}
    }
    private async Task ControlSearchPreviewAsync(string command,double value)
    {
        if(!_searchPreviewOwned||_assetSearchWindow?.PreviewHit is not {} hit)return;
        ValidateSearchHit(hit);
        PlaybackOperationResult result=PlaybackOperationResult.Success;
        switch(command)
        {
            case "play":result=await _detailPlayback.PlayPauseAsync();break;
            case "seek":result=await _detailPlayback.SeekAsync(TimeSpan.FromSeconds(value));break;
            case "mute":result=await _detailPlayback.SetMutedAsync(!_detailPlayback.IsMuted);break;
            case "volume":await SetMasterVolumeFromUiAsync(value);if(value>0&&_detailPlayback.IsMuted)result=await _detailPlayback.SetMutedAsync(false);break;
        }
        if(!result.Succeeded)throw new InvalidOperationException(result.Diagnostic??"预览控制失败。");
        UpdateBrowserPlaybackBar();
    }
}
