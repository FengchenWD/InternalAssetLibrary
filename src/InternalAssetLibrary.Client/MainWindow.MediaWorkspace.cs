using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using InternalAssetLibrary.Client.Core.Http;
using InternalAssetLibrary.Client.Core.LocalAssets;
using InternalAssetLibrary.Client.Core.Playback;
using InternalAssetLibrary.Client.Services;
using InternalAssetLibrary.Client.ViewModels;

namespace InternalAssetLibrary.Client;

public sealed partial class MainWindow
{
    private Window? _detailWindow;
    private bool _detailWindowInitialized;
    private bool _mediaModeSwitching;
    private bool _openingWorkspaceAsset;

    private void InitializeDetailWindow()
    {
        // Reuse the existing controls, bindings and permission-aware actions. Move once,
        // before playback initialization; an initialized mpv engine cannot rebind HWNDs.
        MainContentGrid.Children.Remove(DetailSidebar);
        DetailSidebar.Margin = new Thickness(12);
        DetailSidebar.DataContext = this;
        _detailWindow = new Window
        {
            Title = "素材详情", Icon = Icon,
            Width = 560, Height = 780, MinWidth = 420, MinHeight = 560,
            ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = DetailSidebar, DataContext = this
        };
        _detailWindow.Bind(BackgroundProperty, new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("PageBackgroundBrush"));
        _detailWindow.Closing += (_, args) =>
        {
            if (_shutdownStarted || _shutdownCompleted) return;
            args.Cancel = true;
            _isDetailSidebarExpanded = false;
            _detailWindow.Hide();
            UpdateSelectionActions();
            UpdateBrowserPlaybackBar();
        };
        DetailAudioWaveform.SeekRequested += async (_, fraction) => { if (_detailPlayback.State.Duration is { } duration) await _detailPlayback.SeekAsync(TimeSpan.FromSeconds(fraction * duration.TotalSeconds)); };
        _detailWindow.KeyDown += (_, args) =>
        {
            if (!ShortcutRuntime.Matches("details.close",args)) return;
            _isDetailSidebarExpanded = false;
            _detailWindow.Hide();
            UpdateBrowserPlaybackBar();
            args.Handled = true;
        };
        Closed += (_, _) => { _shutdownCompleted = true; _detailWindow.Close(); };
    }

    private void EnsureDetailPreviewHost()
    {
        if (_detailWindow is null || _detailWindowInitialized) return;
        // The engine needs a stable HWND, not a temporarily visible transparent details window.
        using var hostTrace=WindowLifecycleDiagnostics.Phase("detail-host.initialize");
        WindowLifecycleDiagnostics.CaptureNative("before-detail-host");
        DetailVideoHost.EnsureParkedHost(TryGetPlatformHandle()??throw new InvalidOperationException("Main native window is not available."));
        _detailWindowInitialized = true;
        WindowLifecycleDiagnostics.CaptureNative("after-detail-host");
    }

    private void ShowDetailWindow()
    {
        EnsureDetailPreviewHost();
        var newlyShown = _detailWindow?.IsVisible != true;
        _detailWindow!.Show(this);
        if (newlyShown)
        {
            if (_selectedLocalAsset is { } local) { BeginLocalDetailArtworkLoad(local); _ = RefreshSelectedMarkerSummaryAsync(local.Id); }
            else if (_selectedCloudAsset is { } cloud) { BeginCloudDetailArtworkLoad(cloud); _ = RefreshCloudMarkerSummaryAsync(cloud.Asset); }
        }
        _detailWindow.Activate();
        UpdateBrowserPlaybackBar();
    }

    private MenuItem WorkspaceMenuItem(string label, object asset, bool edit, bool details = false)
    {
        if (edit && asset is CloudAssetCardViewModel) label = "裁剪云端素材";
        var local = asset as AssetCardViewModel;
        var cloud = asset as CloudAssetCardViewModel;
        var accessible = local is not null ? local.IsAvailable && File.Exists(local.FullPath)
            : cloud?.Asset.HasOriginal == true && HasCurrentUserPermission("assets.download");
        var canEdit = local is not null ? local.MediaType is LocalMediaType.Audio or LocalMediaType.Video
            : cloud?.Asset.Category is ApiAssetCategory.Bgm or ApiAssetCategory.SoundEffect or ApiAssetCategory.Video;
        var item = new MenuItem { Header = UiLocalization.Text(label), IsEnabled = details || accessible && (!edit || canEdit && (cloud is null || CanEditCloudSource(cloud.Asset))) };
        item.Click += async (_, _) =>
        {
            if (local is not null) SelectLocalAsset(local);
            else if (cloud is not null) SelectCloudAsset(cloud);
            if (details)
            {
                if (!TrySelectSingleDetailAsset()) return;
                _isDetailSidebarExpanded = true;
                UpdateDetailSidebarLayout(true);
            }
            else if (edit && cloud is not null) await EditCloudSourceWorkflowAsync(cloud);
            else await OpenSelectedWorkspaceAssetAsync(edit);
        };
        return item;
    }

    private async Task OpenSelectedWorkspaceAssetAsync(bool edit)
    {
        if (_openingWorkspaceAsset || !TrySelectSingleDetailAsset()) return;
        _openingWorkspaceAsset = true;
        var previousPage = _activePage;
        using var cancellation = new CancellationTokenSource();
        _cloudAssetOpenCancellation = cancellation;
        try
        {
            PlaybackItem? item = null;
            if (_selectedLocalAsset is { } local && local.IsAvailable && File.Exists(local.FullPath))
                item = CreateLocalPlaybackItem(local);
            else if (_selectedCloudAsset is { } cloud && cloud.Asset.HasOriginal && HasCurrentUserPermission("assets.download"))
            {
                var path = await EnsureCloudAssetDownloadedAsync(cloud.Asset, cancellationToken: cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                if (path is not null) item = CreateCloudPlaybackItem(cloud.Asset, path);
            }
            if (item is null) return;
            if (edit && item.MediaType is not (LocalMediaType.Audio or LocalMediaType.Video))
            {
                ShowTransientNotification("编辑模式仅支持音频和视频。");
                return;
            }
            var position = _detailPlayback.CurrentItem?.Key == item.Key ? _detailPlayback.State.Position : TimeSpan.Zero;
            _isDetailSidebarExpanded = false;
            NavigateTo(edit ? "editor" : "player");
            if (edit)
            {
                if (!await EditorWorkspace.OpenForWorkspaceAsync(item.Source, position))
                {
                    NavigateTo(previousPage);
                    ShowTransientNotification("未打开编辑源，已保留原有编辑内容。");
                }
            }
            else await OpenPlayerItemAsync(item);
        }
        catch (OperationCanceledException) { ShowTransientNotification("已取消打开素材。"); }
        catch (Exception error)
        {
            ClientDiagnostics.WriteException("open-workspace-asset", error, isFatal: false);
            ShowTransientNotification("打开素材失败：{0}", UserMessage(error));
        }
        finally
        {
            if (ReferenceEquals(_cloudAssetOpenCancellation, cancellation)) _cloudAssetOpenCancellation = null;
            _openingWorkspaceAsset = false;
        }
    }

    private async void MediaMode_OnClick(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: string mode }) await SwitchMediaModeAsync(mode);
    }

    private async Task SwitchMediaModeAsync(string mode)
    {
        if (_editorWorkflowCancellation is not null) { ShowTransientNotification("请先完成或取消当前编辑任务。"); return; }
        if (_mediaModeSwitching || mode == _activePage || mode is not ("player" or "editor")) return;
        _mediaModeSwitching = true;
        var previousPage = _activePage;
        try
        {
            var item = _playerPlayback.CurrentItem;
            var position = _playerPlayback.State.Position;
            var editorSource = EditorWorkspace.SourcePath;
            var editorPosition = EditorWorkspace.PlaybackPosition;
            if (mode == "editor" && item is not null && item.MediaType is not (LocalMediaType.Audio or LocalMediaType.Video))
            {
                ShowTransientNotification("该素材不支持编辑；编辑模式仅支持音频和视频。");
                return;
            }
            NavigateTo(mode);
            if (mode == "editor" && item is not null)
            {
                if (!await EditorWorkspace.OpenForWorkspaceAsync(item.Source, position))
                {
                    NavigateTo(previousPage);
                    ShowTransientNotification("未切换编辑源，已保留原有编辑内容。");
                }
            }
            else if (mode == "player" && editorSource is not null)
            {
                if (item?.Source != editorSource && CreateExternalPlaybackItem(editorSource) is { } editorItem)
                    await OpenPlayerItemAsync(editorItem);
                await _playerPlayback.PauseAsync();
                await _playerPlayback.SeekAsync(editorPosition);
            }
        }
        catch (Exception error)
        {
            NavigateTo(previousPage);
            ClientDiagnostics.WriteException("switch-media-mode", error, isFatal: false);
            ShowTransientNotification("模式切换失败：{0}", UserMessage(error));
        }
        finally { _mediaModeSwitching = false; }
    }

    private bool _suppressBrowserPosition;
    private bool _browserSeeking;
    private bool? _playerQueueExpanded;
    private string? _detailLayoutKind;

    private void UpdateBrowserPlaybackBar()
    {
        if (_detailPlayback is null) return;
        var hovering = _detailPreviewMode == DetailPreviewMode.Hover;
        var local = hovering ? _hoverCard as ViewModels.AssetCardViewModel : _selectedLocalAsset;
        var cloud = hovering ? _hoverCard as ViewModels.CloudAssetCardViewModel : _selectedCloudAsset;
        var previewable = local?.MediaType is LocalMediaType.Audio or LocalMediaType.Video ||
            cloud?.Asset.Category is ApiAssetCategory.Bgm or ApiAssetCategory.SoundEffect or ApiAssetCategory.Video;
        var state = _detailPlayback.State;
        var count = CurrentDetailSelectionCount();
        BrowserPlaybackBar.IsVisible = !_searchPreviewOwned && _activePage is "local" or "shared" && previewable &&
            (count == 1 || hovering);
        BrowserPlayerButton.IsEnabled = !hovering && count == 1;
        var target = hovering ? _detailPreviewRequestedKey : SelectedDetailPlaybackKey();
        var same = target != null && target == state.CurrentItemKey && _detailPlayback.CurrentItem?.Key == target;
        var knownSeconds = local?.WaveDuration ?? cloud?.WaveDuration ?? 0;
        var totalSeconds = same && state.Duration is { TotalSeconds: > 0 } total ? total.TotalSeconds : knownSeconds;
        BrowserPlayPauseButton.IsEnabled = !hovering;
        BrowserPlaybackTitle.Text = (hovering ? UiLocalization.Text("试听") + " · " : "") + (local?.Name ?? cloud?.Name);
        ToolTip.SetTip(BrowserPlaybackTitle, BrowserPlaybackTitle.Text);
        var elapsed = same ? FormatPlaybackTime(state.Position) : "00:00";
        var duration = totalSeconds > 0 ? FormatPlaybackTime(TimeSpan.FromSeconds(totalSeconds)) : "--:--";
        _playbackElapsed = elapsed;
        _playbackClock = $"{elapsed} / {duration}";
        BrowserPlayPauseButton.Content = same && state.Status == PlaybackStatus.Playing ? "Ⅱ" : "▶";
        var error = same && state.Status == PlaybackStatus.Failed ? state.Error : null;
        if (!string.IsNullOrWhiteSpace(error))
        {
            ToolTip.SetTip(BrowserPlaybackTitle, BrowserPlaybackTitle.Text + "\n预览失败：" + error);
            BrowserPlaybackTitle.Text = "预览失败 · " + BrowserPlaybackTitle.Text;
        }
        _suppressBrowserPosition = true;
        BrowserPositionSlider.Maximum = totalSeconds > 0 ? totalSeconds : 1;
        if (!_browserSeeking) BrowserPositionSlider.Value = same && totalSeconds > 0 ? Math.Clamp(state.Position.TotalSeconds, 0, BrowserPositionSlider.Maximum) : 0;
        BrowserPositionSlider.IsEnabled = !hovering && same && state.Duration > TimeSpan.Zero;
        _suppressBrowserPosition = false;
        BrowserEditButton.IsEnabled = !hovering && count == 1 && previewable && (cloud is null || CanEditCloudSource(cloud.Asset));
        var video = local?.MediaType == LocalMediaType.Video || cloud?.Asset.Category == ApiAssetCategory.Video;
        BrowserVideoViewport.IsVisible = BrowserPlaybackBar.IsVisible && video && _detailWindow?.IsVisible != true;
        var hasFrame = same && state.HasRenderableVideoFrame && state.Status is PlaybackStatus.Playing or PlaybackStatus.Paused;
        BrowserVideoHost.IsVisible = hasFrame;
        BrowserVideoMessage.IsVisible = !hasFrame;
        BrowserVideoMessage.Text = error is not null ? "视频无法预览" : state.Status == PlaybackStatus.Loading ? "载入视频…" : "视频预览";
        ToolTip.SetTip(BrowserVideoViewport, error ?? "实时视频 · 完整观看请打开播放器");
        var search=_assetSearchWindow;
        search?.UpdatePlayback(state,_settings.MasterVolume,_detailPlayback.IsMuted);
        var searchVideo=_searchPreviewOwned && search is {OwnsPreview:true} && search.VideoHost.IsVisible && search.PreviewKey==state.CurrentItemKey && state.HasRenderableVideoFrame;
        DetailVideoHost.PresentIn(searchVideo ? search!.VideoHost : BrowserVideoViewport.IsVisible && hasFrame ? BrowserVideoHost : null);
        UpdateBrowserVolumeIcon();
        UpdateBrowserPlaybackLayout();
    }

    private string _playbackElapsed = "00:00";
    private string _playbackClock = "00:00 / --:--";

    private void BrowserPlaybackBar_OnSizeChanged(object? sender, SizeChangedEventArgs args) => UpdateBrowserPlaybackLayout();
    private void UpdateBrowserPlaybackLayout()
    {
        if (BrowserPlayerButton is null) return;
        var width = BrowserPlaybackBar.Bounds.Width;
        var compact = width < 675;
        var tight = IsCompactWindow;
        var video = BrowserVideoViewport.IsVisible;
        BrowserPlaybackBar.Height = tight ? 40 : video ? 60 : 48;
        BrowserPlaybackBar.Padding = tight ? new Thickness(4, 2) : new Thickness(7, 4);
        BrowserPlaybackBar.Margin = new Thickness(0, 4, 0, 0);
        BrowserPlaybackTime.IsVisible = width >= (video ? 445 : 370);
        BrowserPlaybackTime.Text = width >= (video ? 580 : 500) ? _playbackClock : _playbackElapsed;
        BrowserVideoViewport.Width = tight ? 60 : 92;
        BrowserVideoViewport.Height = tight ? 32 : 50;
        BrowserPlaybackTitle.MaxWidth = Math.Clamp((width - (video ? 360 : 275)) * .42, 48, 220);
        BrowserPlayerButton.Content = compact ? "▷" : "播放器";
        BrowserEditButton.Content = compact ? "✎" : "编辑";
        BrowserPlayerButton.MinWidth = compact ? 32 : 0;
        BrowserEditButton.MinWidth = compact ? 32 : 0;
    }

    private void BrowserPosition_OnChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs args)
    {
        if (!_suppressBrowserPosition && _detailPlayback is not null && _detailPlayback.CurrentItem?.Key == SelectedDetailPlaybackKey())
            DebounceSeek(_detailPlayback, args.NewValue, isPlayer: false);
    }
    private async void BrowserMute_OnClick(object? sender, RoutedEventArgs args)
    {
        if (_detailPlayback is null) return;
        var result = await _detailPlayback.SetMutedAsync(!_detailPlayback.IsMuted);
        if (!result.Succeeded) ShowTransientNotification("静音操作失败，请重试。");
        UpdateBrowserVolumeIcon();
    }
    private async void BrowserVolume_OnChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs args)
    {
        UpdateBrowserVolumeIcon();
        await SetMasterVolumeFromUiAsync(args.NewValue);
        if (!_suppressVolumeChange && args.NewValue>0 && _detailPlayback?.IsMuted==true) await _detailPlayback.SetMutedAsync(false);
        UpdateBrowserVolumeIcon();
    }

    private void UpdateBrowserVolumeIcon()
    {
        if (BrowserVolumeGlyph is null || BrowserVolumeSlider is null) return;
        var volume = BrowserVolumeSlider.Value;
        var muted = volume <= 0 || _detailPlayback?.IsMuted == true;
        var resource = muted ? "PreviewSpeakerMuted" : volume < 50 ? "PreviewSpeakerLow" : "PreviewSpeakerHigh";
        BrowserVolumeGlyph.Data = (Geometry)Resources[resource]!;
        if (BrowserMuteGlyph is not null) BrowserMuteGlyph.Data = (Geometry)Resources[muted ? "PreviewSpeakerMuted" : "PreviewSpeakerHigh"]!;
        if (BrowserVolumeLabel is not null) BrowserVolumeLabel.Text = $"音量 {volume:0}%" + (muted && volume > 0 ? " · 已静音" : "");
    }

    private void PlayerQueueToggle_OnClick(object? sender, RoutedEventArgs args)
    {
        _playerQueueExpanded = !PlayerSidePane.IsVisible;
        UpdatePlayerQueueLayout();
    }
    private void UpdatePlayerQueueLayout()
    {
        var show = _playerQueueExpanded ?? (PlayerQueueItems.Count > 1);
        PlayerSidePane.IsVisible = show;
        PlayerPreviewLayout.ColumnDefinitions[1].Width = new GridLength(show ? 260 : 0);
        PlayerQueueToggle.Content = show ? "收起队列" : "播放队列 / 标记";
    }
    private void UpdateDetailMediaLayout()
    {
        var type = _selectedLocalAsset?.MediaType.ToString() ?? _selectedCloudAsset?.Asset.Category.ToString();
        var audio = type is "Audio" or "Bgm" or "SoundEffect";
        DetailAudioWaveform.IsVisible = audio;
        if (_detailLayoutKind == type) return;
        _detailLayoutKind = type;
        DetailExpandedContent.RowDefinitions[1].Height = new GridLength(audio ? 130 : type is "Image" ? 220 : 190);
        if (_detailWindow is not null) _detailWindow.Height = audio ? 640 : 760;
    }

    private async void PlayerStop_OnClick(object? sender, RoutedEventArgs args) => await _playerPlayback.StopAsync();

    private async void BrowserStop_OnClick(object? sender, RoutedEventArgs args) => await StopDetailPreviewAsync(savePosition: true);
    private async void BrowserOpenPlayer_OnClick(object? sender, RoutedEventArgs args) => await OpenSelectedWorkspaceAssetAsync(edit: false);

    private async Task ObserveIsolatedBrowserPreviewAsync()
    {
#if ISOLATED_TEST_DISTRIBUTION
        // Explicit opt-in integration observation of the real packaged UI. No input
        // injection, alternate player, account, network or production configuration.
        if (Environment.GetEnvironmentVariable("YTWQ_PREVIEW_VISUAL_CHECK") != "1") return;
        try
        {
            var sample = VisibleLocalAssets.First(item => item.Name == "动态彩条_有声音_24秒");
            _detailPlayback.RepeatMode = PlaybackRepeatMode.One;
            SelectLocalAsset(sample);
            await BeginSelectedLocalPreviewAsync(sample);
            foreach (var size in new[] { (1380, 860), (1120, 780), (960, 740), (960, 680) })
            {
                Width = size.Item1; Height = size.Item2;
                await File.AppendAllTextAsync(Path.Combine(AppPaths.RootDirectory, "visual-check.txt"),
                    $"{DateTimeOffset.UtcNow:O} size={Width}x{Height} scale={RenderScaling} status={_detailPlayback.State.Status} source={sample.Name}\n");
                await Task.Delay(TimeSpan.FromSeconds(35));
            }
        }
        catch (Exception error) { ClientDiagnostics.WriteException("isolated-visual-check", error, isFatal: false); }
        finally { RequestApplicationExit(); }
#else
        await Task.CompletedTask;
#endif
    }
}
