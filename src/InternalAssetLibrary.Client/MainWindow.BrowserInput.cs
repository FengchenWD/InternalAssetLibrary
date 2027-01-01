using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using InternalAssetLibrary.Client.Controls;
using InternalAssetLibrary.Client.Core.Playback;
using InternalAssetLibrary.Client.Services;
using InternalAssetLibrary.Client.ViewModels;

namespace InternalAssetLibrary.Client;

public sealed partial class MainWindow
{
    private object? _rangeAnchor;
    private object? _pressedCard;
    private bool _collapseOnRelease;

    private void AssetCheck_OnClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not CheckBox check) return;
        CancelPendingHover();
        if (check.DataContext is AssetCardViewModel local)
        {
            local.IsBatchSelected = check.IsChecked == true;
            UpdateLocalSelectionState();
        }
        else if (check.DataContext is CloudAssetCardViewModel cloud)
        {
            cloud.IsSelected = check.IsChecked == true;
            UpdateCloudSelectionState();
        }
        _keyboardEnd = _rangeAnchor = check.DataContext;
        SyncCheckedTarget();
    }

    private void SyncCheckedTarget()
    {
        object? target = _activePage == "local"
            ? SelectedLocalBatchAssets().FirstOrDefault()
            : VisibleCloudAssets.FirstOrDefault(card => card.IsSelected);
        if (target is null) CloseDetail_OnClick(null, new RoutedEventArgs());
        else SelectBrowserCard(target, false);
    }

    private void SelectBrowserCard(object card, bool preview)
    {
        CancelPendingHover();
        CloseLocalImagePreview();
        if (card is AssetCardViewModel local)
        {
            SelectLocalAsset(local);
            if (preview) { ObserveNavigationTask(BeginSelectedLocalPreviewAsync(local), "local-preview"); return; }
        }
        else if (card is CloudAssetCardViewModel cloud)
        {
            SelectCloudAsset(cloud);
            if (preview) { ObserveNavigationTask(BeginSelectedCloudPreviewAsync(cloud), "cloud-preview"); return; }
        }
        if (_detailPreviewMode != DetailPreviewMode.None)
            ObserveNavigationTask(StopDetailPreviewAsync(true), "stop-selection-preview");
    }

    private void ChangeRange(object card, KeyModifiers modifiers)
    {
        _keyboardEnd = card;
        var shift = modifiers.HasFlag(KeyModifiers.Shift);
        var control = modifiers.HasFlag(KeyModifiers.Control);
        if (card is AssetCardViewModel local)
        {
            var anchor = _rangeAnchor as AssetCardViewModel ?? _selectedLocalAsset;
            if (!_isLocalBatchMode)
            {
                LocalBatchModeButton.IsChecked = true;
                LocalBatchMode_OnClick(null, new RoutedEventArgs());
                if (control && anchor != null) anchor.IsBatchSelected = true;
            }
            if (shift) SetRange(VisibleLocalAssets, anchor, local, control, (item, value) => item.IsBatchSelected = value);
            else local.IsBatchSelected = !local.IsBatchSelected;
            UpdateLocalSelectionState();
        }
        else if (card is CloudAssetCardViewModel cloud)
        {
            var anchor = _rangeAnchor as CloudAssetCardViewModel ?? _selectedCloudAsset;
            _isUpdatingCloudSelection = true;
            try
            {
                if (control && !VisibleCloudAssets.Any(x => x.IsSelected) && anchor != null) anchor.IsSelected = true;
                if (shift) SetRange(VisibleCloudAssets, anchor, cloud, control, (item, value) => item.IsSelected = value);
                else cloud.IsSelected = !cloud.IsSelected;
            }
            finally { _isUpdatingCloudSelection = false; }
            UpdateCloudSelectionState();
        }
        if (!shift) _rangeAnchor = card;
        SyncCheckedTarget();
    }

    private static void SetRange<T>(IList<T> items, T? anchor, T target, bool additive, Action<T, bool> set) where T : class
    {
        var last = items.IndexOf(target);
        var first = anchor == null ? last : items.IndexOf(anchor);
        if (first < 0) first = last;
        for (var i = 0; i < items.Count; i++)
        {
            var inside = i >= Math.Min(first, last) && i <= Math.Max(first, last);
            if (inside || !additive) set(items[i], inside);
        }
    }

    private void ClearBrowserChecks()
    {
        if (_activePage == "local" && _isLocalBatchMode)
        {
            LocalBatchModeButton.IsChecked = false;
            LocalBatchMode_OnClick(null, new RoutedEventArgs());
        }
        if (_activePage == "shared" && VisibleCloudAssets.Any(x => x.IsSelected))
        {
            _isUpdatingCloudSelection = true;
            try { foreach (var item in VisibleCloudAssets) item.IsSelected = false; }
            finally { _isUpdatingCloudSelection = false; }
            UpdateCloudSelectionState();
        }
    }

    private void AssetCard_OnPointerPressed(object? sender, PointerPressedEventArgs args)
    {
        if (sender is not Border { DataContext: { } card } row || !args.GetCurrentPoint(this).Properties.IsLeftButtonPressed ||
            OriginatesFromCheckBox(args)) return;
        CancelPendingHover();
        row.Focus();
        if ((args.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift)) != 0)
        {
            ChangeRange(card, args.KeyModifiers);
            return;
        }
        if (args.Source is MediaWaveformView && RowSelectionActive())
        {
            ChangeRange(card, KeyModifiers.None);
            return;
        }
        _keyboardEnd = _rangeAnchor = card;
        var selected = card is AssetCardViewModel { IsBatchSelected: true } or CloudAssetCardViewModel { IsSelected: true };
        if (_explicitLocalBatch && card is AssetCardViewModel && !selected)
        {
            ChangeRange(card, KeyModifiers.None);
            return;
        }
        if (!selected)
        {
            ClearBrowserChecks();
            SelectBrowserCard(card, _settings.SingleClickPreviewEnabled || IsHoverTarget(card));
        }
        BeginDragGesture(args.GetPosition(this), (card as AssetCardViewModel)?.FullPath);
        _pressedCard = card;
        _collapseOnRelease = selected;
    }

    private void AssetCard_OnPointerReleased(object? sender, PointerReleasedEventArgs args)
    {
        if (_collapseOnRelease && _dragStart != null && sender is Border { DataContext: { } card } &&
            ReferenceEquals(card, _pressedCard))
        {
            if (_explicitLocalBatch && card is AssetCardViewModel)
                ChangeRange(card, KeyModifiers.None);
            else
            {
                ClearBrowserChecks();
                SelectBrowserCard(card, _settings.SingleClickPreviewEnabled);
            }
        }
        ResetPendingDragGesture();
    }

    private bool HandleBrowserKey(KeyEventArgs args)
    {
        if (_activePage is not ("local" or "shared") || _activePage == "shared" && _cloudCategoryFilterIndex == 5 ||
            IsTextEntryTarget(args.Source) || args.Source is Slider or ComboBox or TreeViewItem ||
            args.Source is Control control && control.GetVisualAncestors().Any(x => x is TreeView or ComboBox or Slider))
            return false;
        var local = _activePage == "local";
        var count = local ? VisibleLocalAssets.Count : VisibleCloudAssets.Count;
        if (args.Key == Key.Escape)
        {
            ClearBrowserChecks();
            CloseDetail_OnClick(null, new RoutedEventArgs());
            _keyboardEnd = _rangeAnchor = null;
            return true;
        }
        if (count == 0) return false;
        if (args.Key == Key.A && args.KeyModifiers == KeyModifiers.Control)
        {
            if (!local && _directory?.HasMore == true)
            {
                CloudSelectAll_OnChanged(null, new RoutedEventArgs());
                return true;
            }
            _rangeAnchor = local ? VisibleLocalAssets[0] : VisibleCloudAssets[0];
            ChangeRange(local ? VisibleLocalAssets[^1] : VisibleCloudAssets[^1], KeyModifiers.Shift);
            return true;
        }
        var cols = local ? _localViewport.Columns : _cloudViewport.Columns;
        if (args.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift)) return false;
        var delta = args.Key switch { Key.Up => -cols, Key.Down => cols, Key.Left when cols > 1 => -1, Key.Right when cols > 1 => 1, _ => 0 };
        if (delta == 0 || args.Source is MediaWaveformView && args.Key is Key.Left or Key.Right) return false;
        var index = local ? VisibleLocalAssets.IndexOf(_selectedLocalAsset!) : VisibleCloudAssets.IndexOf(_selectedCloudAsset!);
        if (args.KeyModifiers == KeyModifiers.Shift && _keyboardEnd is { } end)
            index = local && end is AssetCardViewModel l ? VisibleLocalAssets.IndexOf(l) :
                !local && end is CloudAssetCardViewModel r ? VisibleCloudAssets.IndexOf(r) : index;
        index = index < 0 ? 0 : Math.Clamp(index + delta, 0, count - 1);
        object card = local ? VisibleLocalAssets[index] : VisibleCloudAssets[index];
        _keyboardEnd = card;
        if (args.KeyModifiers == KeyModifiers.Shift) ChangeRange(card, args.KeyModifiers);
        else
        {
            ClearBrowserChecks();
            _rangeAnchor = card;
            SelectBrowserCard(card, true);
        }
        if (local) _localViewport.Reveal(index); else _cloudViewport.Reveal(index);
        return true;
    }

    private object? _keyboardEnd;
    private long _rowSeekSequence;
    private async void RowWave_SeekRequested(object? sender, double fraction)
    {
        if (sender is not MediaWaveformView { DataContext: { } card } wave || RowSelectionActive()) return;
        var request = ++_rowSeekSequence;
        CancelPendingHover();
        _keyboardEnd = _rangeAnchor = card;
        var key = card is AssetCardViewModel local ? local.PreviewKey : ((CloudAssetCardViewModel)card).PreviewKey;
        if (card is AssetCardViewModel l) SelectLocalAsset(l);
        else SelectCloudAsset((CloudAssetCardViewModel)card);
        if (!PromotePreview(key))
        {
            TimeSpan? start = wave.DurationSeconds > 0 ? TimeSpan.FromSeconds(wave.DurationSeconds * fraction) : null;
            if (card is AssetCardViewModel a) await BeginSelectedLocalPreviewAsync(a, start);
            else await BeginSelectedCloudPreviewAsync((CloudAssetCardViewModel)card, start);
            if (start.HasValue) return;
        }
        var generation = _detailPreviewGeneration;
        for (var i = 0; i < 80 && request == _rowSeekSequence && generation == _detailPreviewGeneration && SelectedDetailPlaybackKey() == key; i++)
        {
            var state = _detailPlayback.State;
            if (state.CurrentItemKey == key && state.Status is PlaybackStatus.Playing or PlaybackStatus.Paused &&
                state.Duration is { TotalSeconds: > 0 } duration)
            {
                DebounceSeek(_detailPlayback, fraction * duration.TotalSeconds, false);
                return;
            }
            if (_detailPreviewRequestedKey != key || state.CurrentItemKey == key && state.Status == PlaybackStatus.Failed) return;
            await Task.Delay(25);
        }
    }
}
