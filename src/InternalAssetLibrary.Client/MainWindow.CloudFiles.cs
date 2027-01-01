using Avalonia.Controls;
using Avalonia.Interactivity;
using InternalAssetLibrary.Contracts;
using InternalAssetLibrary.Client.Core.Downloads;
using InternalAssetLibrary.Client.Core.Http;
using InternalAssetLibrary.Client.Core.Transfers;
using InternalAssetLibrary.Client.Services;
using InternalAssetLibrary.Client.ViewModels;

namespace InternalAssetLibrary.Client;

public sealed partial class MainWindow
{
    private async void PrepareCloudFiles_OnClick(object? sender, RoutedEventArgs args)
    {
        var assets = sender is MenuItem { Tag: CloudAssetCardViewModel card }
            ? new[] { card.Asset }
            : VisibleCloudAssets.Where(c => c.IsSelected).Select(c => c.Asset).ToArray();
        if (assets.Length == 0) return;
        try { await PrepareCloudFilesAsync(assets); }
        catch (OperationCanceledException) { }
        catch (Exception error) { CloudSummaryText.Text = UserMessage(error); }
    }

    private async Task<List<string>> PrepareCloudFilesAsync(ApiAsset[] assets)
    {
        if (assets.Any(item => !item.HasOriginal))
        {
            throw new InvalidOperationException(UiLocalization.Text("所选素材中有原文件尚未上传完成的项目。"));
        }
        var api = _api;
        var accountId = _currentUser?.Id;
        var transfers = _transferService;
        if (api is null || accountId is null || transfers is null || !HasCurrentUserPermission("assets.download"))
            throw new InvalidOperationException("当前账号没有素材下载权限。");
        void CheckDragAccount()
        {
            if (!ReferenceEquals(api, _api) || _currentUser?.Id != accountId ||
                !HasCurrentUserPermission("assets.download")) throw new OperationCanceledException();
        }
        var keys = assets.Select(a => new DownloadAssetKey(a.Id, a.CurrentVersionId)).ToHashSet();
        var available = await Task.Run(() => _downloadRegistry.FindExistingAsync(keys));
        string? downloadDirectory = null;
        var paths = new List<string>(assets.Length);
        foreach (var item in assets)
        {
            CheckDragAccount();
            available.TryGetValue(new DownloadAssetKey(item.Id, item.CurrentVersionId), out var path);
            if (path is null)
            {
                downloadDirectory ??= await PersistentCloudDragDirectoryAsync();
                CheckDragAccount();
                CloudSummaryText.Text = $"正在准备原件（{paths.Count + 1}/{assets.Length}）…";
                path = await EnsureCloudAssetDownloadedAsync(item, downloadDirectory);
                CheckDragAccount();
            }
            if (path is null)
            {
                throw new IOException(UiLocalization.Text("无法准备云端素材文件。"));
            }
            paths.Add(path);
        }
        CheckDragAccount();
        CloudSummaryText.Text = $"已就绪，可拖出 {paths.Count} 个原件";
        return paths;
    }

    private async Task<string> PersistentCloudDragDirectoryAsync()
    {
        if (_settings.DownloadToDefaultDirectory &&
            !string.IsNullOrWhiteSpace(_settings.PersistentDownloadDirectory) &&
            Directory.Exists(_settings.PersistentDownloadDirectory))
        {
            return _settings.PersistentDownloadDirectory;
        }

        var selectedDirectory = await ChooseDownloadDirectoryAsync(
            UiLocalization.Text("选择本次拖出素材的保存目录"));
        if (selectedDirectory is null)
        {
            throw new OperationCanceledException();
        }

        return selectedDirectory;
    }

    private async Task<string?> ResolveCloudPreviewPathAsync(
        ApiAsset asset,
        bool allowOriginalDownload,
        CancellationToken cancellationToken = default)
    {
        var derivativeService = _cloudDerivativeService;
        var transferService = _transferService;
        if (!allowOriginalDownload && !HasCurrentUserPermission("assets.preview"))
            throw new InvalidOperationException("当前账号没有预览权限。");
        var session = _api;
        if (transferService is not null)
        {
            var existing = await Task.Run(() => transferService.FindDownloadedAsync(
                asset, cancellationToken: cancellationToken), cancellationToken);
            if (session != _api) throw new OperationCanceledException();
            if (existing is not null)
            {
                if (!allowOriginalDownload && _activePage == "shared" &&
                    _cloudViewport.Priority.FirstOrDefault(card => card.IsAudio && card.Id == asset.Id &&
                        card.Asset.CurrentVersionId == asset.CurrentVersionId) is { } visible)
                    ObserveNavigationTask(UpgradeCloudWaveAsync(visible, existing.FullPath, cancellationToken), "cached-cloud-wave");
                return existing.FullPath;
            }
        }

        if (derivativeService is not null &&
            asset.Category is ApiAssetCategory.Bgm or ApiAssetCategory.SoundEffect or ApiAssetCategory.Video)
        {
            try
            {
                var proxyPath = await Task.Run(() => derivativeService.GetCachedDerivativeAsync(
                    asset, AssetDerivativeKind.Proxy, cancellationToken), cancellationToken);
                if (session != _api) throw new OperationCanceledException();
                if (proxyPath is not null)
                {
                    return proxyPath;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch when (allowOriginalDownload)
            {
                // A damaged or temporarily unreachable proxy may fall back to the verified original.
            }
        }

        if (!allowOriginalDownload && asset.Category == ApiAssetCategory.Image && derivativeService != null)
        {
            var image = await Task.Run(() => derivativeService.GetCachedDerivativeAsync(asset, AssetDerivativeKind.Thumbnail, cancellationToken), cancellationToken);
            if (session != _api) throw new OperationCanceledException();
            return image;
        }

        return allowOriginalDownload
            ? await EnsureCloudAssetDownloadedAsync(asset, cancellationToken: cancellationToken)
            : null;
    }

    private async Task<string?> EnsureCloudAssetDownloadedAsync(
        ApiAsset asset,
        string? operationDirectory = null,
        CancellationToken cancellationToken = default)
    {
        if (_transferService is null)
        {
            return null;
        }

        var origin = _api?.BaseAddress.AbsoluteUri;
        var userId = _currentUser?.Id;
        void CheckAccount()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (origin == null || userId == null || origin != _api?.BaseAddress.AbsoluteUri ||
                userId != _currentUser?.Id || !HasCurrentUserPermission("assets.download"))
                throw new OperationCanceledException();
        }
        CheckAccount();
        var existing = await _transferService.FindDownloadedAsync(
            asset,
            cancellationToken: cancellationToken);
        CheckAccount();
        if (existing is not null &&
            (string.IsNullOrWhiteSpace(operationDirectory) ||
             LocalPathComparer.Equals(
                 Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetDirectoryName(existing.FullPath)!)),
                 Path.TrimEndingDirectorySeparator(Path.GetFullPath(operationDirectory)))))
        {
            return existing.FullPath;
        }

        if (!asset.HasOriginal)
        {
            throw new InvalidOperationException(UiLocalization.Text("素材原文件尚未上传完成。"));
        }

        var targetDirectory = operationDirectory;
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(targetDirectory) && _settings.DownloadToDefaultDirectory)
        {
            if (string.IsNullOrWhiteSpace(_settings.PersistentDownloadDirectory))
            {
                var selectedDirectory = await ChooseDownloadDirectoryAsync(
                    UiLocalization.Text("首次下载前选择素材默认保存目录"));
                if (selectedDirectory is null)
                {
                    throw new OperationCanceledException();
                }

                cancellationToken.ThrowIfCancellationRequested();

                targetDirectory = selectedDirectory;
            }
            else targetDirectory = _settings.PersistentDownloadDirectory;
        }
        else if (string.IsNullOrWhiteSpace(targetDirectory))
        {
            targetDirectory = await ChooseDownloadDirectoryAsync(
                UiLocalization.Text("选择本次下载的保存目录"));
            if (targetDirectory is null)
            {
                throw new OperationCanceledException();
            }

            cancellationToken.ThrowIfCancellationRequested();
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(targetDirectory);

        CheckAccount();
        var pending = _transferExecutions.Values.FirstOrDefault(task =>
            !task.Record.Upload && task.Record.UserId == userId && task.Record.ServerOrigin == origin &&
            task.Record.Asset?.Id == asset.Id && task.Record.Asset.CurrentVersionId == asset.CurrentVersionId &&
            LocalPathComparer.Equals(Path.TrimEndingDirectorySeparator(task.Record.TargetDirectory!), Path.TrimEndingDirectorySeparator(targetDirectory)) &&
            task.Control.State is not (TransferTaskState.Completed or TransferTaskState.Canceled));
        if (pending is not null)
        {
            if (pending.Control.State is TransferTaskState.Paused or TransferTaskState.Failed or TransferTaskState.Canceling)
                throw new IOException("已有下载任务，请在传输列表中查看或继续。");
            var result = await AwaitTransferAttemptAsync(pending).WaitAsync(cancellationToken);
            CheckAccount();
            return result.Path;
        }
        var job = StartTransfer(new TransferTaskRecord(Guid.NewGuid(), _api!.BaseAddress.AbsoluteUri,
            _currentUser!.Id, asset.OriginalFileName, false) { Asset = asset, TargetDirectory = targetDirectory });
        using var registration = cancellationToken.Register(job.Control.Cancel);
        var downloaded = await AwaitTransferAttemptAsync(job);
        CheckAccount();
        return downloaded.Path;
    }

    private async Task<string?> ChooseDownloadDirectoryAsync(string title)
    {
        var destinationWindow = new CloudDownloadDestinationWindow(
            LocalFolderNodes,
            _settings.DownloadToDefaultDirectory)
        {
            Title = UiLocalization.Text(title)
        };
        var destination = await destinationWindow.ShowDialog<CloudDownloadDestination?>(this);
        if (destination is null)
        {
            return null;
        }

        await ApplyDownloadDestinationAsync(destination);
        return destination.DirectoryPath;
    }
}
