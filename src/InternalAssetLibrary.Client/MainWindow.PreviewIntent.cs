using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using InternalAssetLibrary.Client.Controls;
using InternalAssetLibrary.Client.Core.Http;
using InternalAssetLibrary.Client.Core.LocalAssets;
using InternalAssetLibrary.Client.Core.Playback;
using InternalAssetLibrary.Client.ViewModels;

namespace InternalAssetLibrary.Client;

public sealed partial class MainWindow
{
    private long _lastBrowserScroll;
    private CancellationTokenSource? _pendingHover;
    private Border? _hoverRow;
    private object? _hoverCard;

    private void CancelPendingHover()
    {
        _pendingHover?.Cancel();
        _pendingHover = null;
        _hoverRow = null;
    }

    private async Task<bool> DwellAsync(Border row, int delay)
    {
        CancelPendingHover();
        if (_shutdownStarted || _searchPreviewOwned || _isLocalBatchMode && _activePage == "local" ||
            _activePage == "shared" && _checkedCloudCount > 0 ||
            _detailPreviewMode == DetailPreviewMode.Selected &&
            (_detailPreviewCancellation != null || _detailPlayback.State.Status is PlaybackStatus.Playing or PlaybackStatus.Loading))
            return false;

        using var delaySource = new CancellationTokenSource();
        _pendingHover = delaySource;
        _hoverRow = row;
        try
        {
            await Task.Delay(delay, delaySource.Token);
            return row.IsPointerOver && row.IsEffectivelyVisible && !_isDragging && !_shutdownStarted &&
                   !_searchPreviewOwned && Environment.TickCount64 - _lastBrowserScroll >= delay;
        }
        catch (OperationCanceledException) { return false; }
        finally
        {
            if (_pendingHover == delaySource) { _pendingHover = null; _hoverRow = null; }
        }
    }

    private bool IsHoverTarget(object card) => _detailPreviewMode == DetailPreviewMode.Hover &&
        ReferenceEquals(_hoverCard, card);

    private bool PromotePreview(string key)
    {
        if (_detailPreviewRequestedKey != key || _searchPreviewOwned ||
            !(_detailPreviewCancellation != null || _detailPlayback.State.CurrentItemKey == key &&
              _detailPlayback.State.Status is PlaybackStatus.Loading or PlaybackStatus.Playing)) return false;
        _detailPreviewMode = DetailPreviewMode.Selected;
        _hoverCard = null;
        UpdateBrowserPlaybackBar();
        return true;
    }

    private void UpdateRowProgress(PlaybackEngineState state)
    {
        var activeKey = _detailPreviewMode == DetailPreviewMode.Hover
            ? _detailPreviewRequestedKey : _detailPreviewMode == DetailPreviewMode.Selected ? SelectedDetailPlaybackKey() : null;
        foreach (var wave in _rowWaves)
        {
            if (!wave.IsEffectivelyVisible || wave.IsSeeking) continue;
            var key = wave.DataContext is AssetCardViewModel local ? local.PreviewKey :
                (wave.DataContext as CloudAssetCardViewModel)?.PreviewKey;
            var fraction = key != null && key == activeKey && key == state.CurrentItemKey && state.Duration is { TotalSeconds: > 0 } duration
                ? state.Position.TotalSeconds / duration.TotalSeconds : 0;
            if (wave.Position != fraction) wave.Position = fraction;
        }
    }

    private TimeSpan PreviewStart(PlaybackItem item)
    {
        var saved = _previewSession.Begin(item.Key);
        if (item.MediaType != LocalMediaType.Audio) return saved;
        if (_playbackOrigins.TryGetValue(item.Key, out var origin) && origin.CloudAsset is { } cloud)
            return cloud.Category == ApiAssetCategory.SoundEffect ? TimeSpan.Zero : saved;
        return _localViewport.Priority.FirstOrDefault(card => card.PreviewKey == item.Key)?.IsShortAudio == true
            ? TimeSpan.Zero : saved;
    }
}
