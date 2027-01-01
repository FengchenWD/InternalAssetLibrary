using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using InternalAssetLibrary.Client.Controls;
using InternalAssetLibrary.Client.Core.Settings;
using InternalAssetLibrary.Client.Services;
using InternalAssetLibrary.Client.ViewModels;

namespace InternalAssetLibrary.Client;

public sealed partial class MainWindow
{
    private readonly AssetViewport<AssetCardViewModel> _localViewport = new();
    private readonly AssetViewport<CloudAssetCardViewModel> _cloudViewport = new();

    private readonly HashSet<MediaWaveformView> _rowWaves = [];
    private bool RowSelectionActive() => _activePage == "local" ? _isLocalBatchMode : _checkedCloudCount > 0;

    private void RowWave_Loaded(object? sender, RoutedEventArgs args)
    {
        var wave = (MediaWaveformView)sender!;
        wave.SelectionActive = RowSelectionActive;
        _rowWaves.Add(wave);
    }

    private void RowWave_Unloaded(object? sender, RoutedEventArgs args)
    {
        var wave = (MediaWaveformView)sender!;
        wave.SelectionActive = null;
        _rowWaves.Remove(wave);
    }

    private bool _resizingFolders;

    private void InitializeBrowserViews()
    {
        LocalFolderSplitter.DragStarted += (_, _) => _resizingFolders = true;
        LocalFolderSplitter.DragCompleted += async (_, _) =>
        {
            _resizingFolders = false;
            if (!LocalFolderSplitter.IsVisible) return;
            _settings = _settings with { BrowserFolderWidth = Math.Clamp(LocalFolderColumn.ActualWidth, MinimumFolderWidth, MaximumFolderWidth) };
            try { await _settingsStore.SaveAsync(_settings); }
            catch (Exception error) { ShowTransientNotification("视图设置保存失败：{0}", UserMessage(error)); }
        };
        ScalingChanged += (_, _) => ScheduleAdaptiveAssetCardWidthUpdate();
        foreach (var scroll in new[] { LocalAssetScroll, LocalAssetListScroll, CloudAssetScroll, CloudAssetListScroll })
        {
            scroll.ScrollChanged += (_, args) =>
            {
                if (args.OffsetDelta.Y != 0)
                {
                    _lastBrowserScroll = Environment.TickCount64;
                    CancelPendingHover();
                    CloseLocalImagePreview();
                    if (_detailPreviewMode == DetailPreviewMode.Hover && _detailPreviewRequestedKey is { } key)
                        ObserveNavigationTask(EndHoverPreviewAsync(key), "scroll-preview");
                }
                ScheduleAdaptiveAssetCardWidthUpdate();
            };
        }
        foreach (var summary in new[] { LocalSummaryText, CloudSummaryText })
            summary.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBlock.TextProperty && summary == (_activePage == "local" ? LocalSummaryText : CloudSummaryText))
                    BrowserFeedback.Text = summary.Text;
            };
        AssetPreviewStatus.Changed += RefreshVisiblePreview;
        Closed += (_, _) => AssetPreviewStatus.Changed -= RefreshVisiblePreview;
        TileSizeSlider.ValueChanged += (_, _) => ScheduleAdaptiveAssetCardWidthUpdate();
        TileSizeButton.Flyout!.Closed += async (_, _) =>
        {
            if (_settings.BrowserTileSize == (int)TileSizeSlider.Value) return;
            _settings = _settings with { BrowserTileSize = (int)TileSizeSlider.Value };
            try { await SaveSettingsAsync(); }
            catch (Exception error) { ShowTransientNotification("视图设置保存失败：{0}", UserMessage(error)); }
        };
    }

    private void RefreshVisiblePreview(string key)
    {
        if (key.StartsWith("local:", StringComparison.Ordinal))
            _localViewport.Priority.FirstOrDefault(card => card.PreviewKey == key)?.RefreshPreviewStatus();
        else
        {
            _cloudViewport.Priority.FirstOrDefault(card => card.PreviewKey == key)?.RefreshPreviewStatus();
            foreach (var card in ProfileAssets.Where(card => card.PreviewKey == key)) card.RefreshPreviewStatus();
        }
    }

    private void WorkspaceView_OnClick(object? sender, RoutedEventArgs args)
    {
        if (_activePage == "shared") CloudViewMode_OnClick(sender, args);
        else LocalViewMode_OnClick(sender, args);
    }

    private void LutTiles_OnSizeChanged(object? sender, SizeChangedEventArgs args)
    {
        var width = args.NewSize.Width;
        if (width <= 0) return;
        var columns = BrowserMetrics.Columns(width, 232);
        LutTiles.Tag = Math.Max(138, Math.Floor((width - 1) / columns) - 12);
    }

    private void UpdateBrowserTools()
    {
        BrowserStatus.IsVisible = _activePage is "local" or "shared";
        var mode = _activePage == "local" ? _settings.LocalAssetDisplayMode : _settings.CloudAssetDisplayMode;
        RowMode.Classes.Set("selected", mode == AssetDisplayMode.List);
        TileMode.Classes.Set("selected", mode == AssetDisplayMode.Grid);
        TileSizeButton.IsVisible = mode == AssetDisplayMode.Grid && (_activePage != "shared" || _cloudCategoryFilterIndex != 5);
        UpdatePagingButton();
        BrowserFeedback.Text = (_activePage == "local" ? LocalSummaryText : CloudSummaryText).Text;
    }

    private void RenderBrowserViewport()
    {
        if (_activePage == "local")
        {
            if (_localViewport.Render(VisibleLocalAssets, LocalAssetScroll, LocalAssetListScroll,
                _settings.LocalAssetDisplayMode, IsCompactWindow, TileSizeSlider.Value, RenderScaling,
                (card, width) => card.CardWidth = width,
                card => { if (card != _selectedLocalAsset && card.HasThumbnail) card.SetThumbnail(null); }))
                StartLocalThumbnailLoading();
        }
        else if (_activePage == "shared" && _cloudCategoryFilterIndex != 5)
        {
            if (_cloudViewport.Render(VisibleCloudAssets, CloudAssetScroll, CloudAssetListScroll,
                _settings.CloudAssetDisplayMode, IsCompactWindow, TileSizeSlider.Value, RenderScaling,
                (card, width) => card.CardWidth = width,
                card => { if (card != _selectedCloudAsset && card.HasThumbnail) card.SetThumbnail(null); }))
                StartCloudThumbnailLoading();
            PrefetchCloudPage();
        }
    }

    // Keep the full scroll extent while realizing only whole rows around the viewport.
    private sealed class AssetViewport<T> where T : class
    {
        private ItemsControl? _items;
        private ScrollViewer? _scroll;
        private T[] _window = [];
        private int _start;
        private double _rowHeight;
        private (Guid? Id, string? Path) _folder;
        private bool _resetOffset;
        private readonly Dictionary<(Guid? Id, string? Path), int> _positions = [];

        private void SavePosition()
        {
            if (_scroll is null || _rowHeight <= 0 || _resetOffset) return;
            _positions.Remove(_folder);
            _positions[_folder] = (int)Math.Floor(_scroll.Offset.Y / _rowHeight) * Columns;
            if (_positions.Count > 32) _positions.Remove(_positions.Keys.First());
        }
        private int _scrollRevision;
        public int WavePixels { get; private set; } = 320;
        public int Columns { get; private set; } = 1;
        public T[] Priority { get; private set; } = [];
        public bool Contains(T card) => Array.IndexOf(_window, card) >= 0;

        public bool NeedsReload { get; set; }

        public void UpdateSource(Guid? folderId, string? path, bool resultsChanged)
        {
            var folder = (folderId, path);
            if (_folder != folder)
            {
                SavePosition();
                _folder = folder;
                _resetOffset = true;
            }
            if (resultsChanged || _resetOffset) _scrollRevision++;
        }

        public void Clear(bool forget = false)
        {
            if (forget) _positions.Clear();
            else SavePosition();
            _scrollRevision++;
            _resetOffset = true;
            if (_scroll?.Content is Canvas canvas) canvas.Height = 0;
            if (_items != null) _items.ItemsSource = null;
            _items = null;
            _scroll = null;
            _window = Priority = [];
            _start = 0;
        }

        public bool Render(IReadOnlyList<T> source, ScrollViewer grid, ScrollViewer list,
            AssetDisplayMode mode, bool compact, double size, double scale, Action<T, double> resize, Action<T> release)
        {
            if (source.Count == 0)
            {
                foreach (var previous in _window) release(previous);
                Clear();
                return false;
            }
            var tiles = mode == AssetDisplayMode.Grid;
            var scroll = tiles ? grid : list;
            var viewport = scroll.Viewport;
            if (!double.IsFinite(viewport.Width) || !double.IsFinite(viewport.Height) ||
                viewport.Width <= 0 || viewport.Height <= 0) return false;
            var canvas = (Canvas)scroll.Content!;
            var items = (ItemsControl)canvas.Children[0];
            var width = Math.Floor(viewport.Width);
            var columns = tiles ? BrowserMetrics.Columns(width, size) : 1;
            var height = tiles
                ? (compact ? BrowserMetrics.SmallTileHeight : BrowserMetrics.TileHeight) + BrowserMetrics.TileGap
                : compact ? BrowserMetrics.SmallRowHeight : BrowserMetrics.RowHeight;
            var total = (int)Math.Ceiling((double)source.Count / columns);
            var restoring = _resetOffset;
            if (_resetOffset)
            {
                scroll.Offset = default;
                _scroll = null;
                _resetOffset = false;
            }
            var top = restoring ? (double)(_positions.GetValueOrDefault(_folder) / columns) * height : scroll.Offset.Y;
            var changed = restoring || _items != items || Columns != columns || _rowHeight != height;
            if (changed && _scroll is not null && _rowHeight > 0)
                top = Math.Floor(Math.Floor(_scroll.Offset.Y / _rowHeight) * Columns / columns) * height;
            if (_items != null && _items != items) _items.ItemsSource = null;
            _items = items;
            _scroll = scroll;
            _rowHeight = height;
            Columns = columns;
            canvas.Height = total * height;
            items.Width = width;
            top = double.IsFinite(top) ? Math.Clamp(top, 0, Math.Max(0, canvas.Height - viewport.Height)) : 0;
            if (changed)
            {
                var revision = ++_scrollRevision;
                var offset = scroll.Offset;
                if (Math.Abs(top - offset.Y) > .5)
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (revision == _scrollRevision && scroll.Offset == offset)
                            scroll.Offset = new Vector(0, top);
                    }, DispatcherPriority.Loaded);
            }
            var first = Math.Min(total - 1, (int)(top / height));
            var count = (int)Math.Min(total, Math.Ceiling(viewport.Height / height) + 1);
            // Bound every row boundary to this result set, including a partial final grid row.
            int AtRow(long row) => (int)Math.Clamp(row * columns, 0L, source.Count);
            var afterVisible = (long)first + count;
            var buffer = Math.Max(2, count / 2);
            // Keep the existing controls until the visible rows approach a buffer edge.
            var margin = Math.Max(1, buffer / 2);
            var keep = !changed && _window.Length > 0 && _start + _window.Length <= source.Count &&
                _start <= AtRow(first - margin) && _start + _window.Length >= AtRow(afterVisible + margin);
            var start = keep ? _start : AtRow(first - buffer);
            var end = keep ? start + _window.Length : AtRow(afterVisible + buffer);
            var cellWidth = Math.Max(1, Math.Floor((width - 1) / columns) - BrowserMetrics.TileGap);
            var available = width - 83;
            var waveWidth = tiles ? cellWidth : available - Math.Clamp(available * .35, 138, 340);
            var tier = (waveWidth * scale) switch { <= 320 => 320, <= 640 => 640, _ => 1024 };
            var upgrade = tier > WavePixels;
            WavePixels = tier;
            var same = !changed && start == _start && end - start == _window.Length;
            for (var i = start; i < end; i++)
            {
                var card = source[i];
                if (tiles) resize(card, cellWidth);
                if (same && !ReferenceEquals(card, _window[i - start])) same = false;
            }
            var reload = NeedsReload;
            NeedsReload = false;
            if (same && !reload && !upgrade) return false;
            var next = same ? _window : new T[end - start];
            if (!same)
                for (var i = start; i < end; i++) next[i - start] = source[i];

            // Visible cards first, then earlier rows nearest first, then the remaining buffer.
            var visible = AtRow(first) - start;
            var tail = AtRow(afterVisible) - start;
            var priority = next;
            if (visible > 0)
            {
                priority = new T[next.Length];
                Array.Copy(next, visible, priority, 0, tail - visible);
                for (var i = 0; i < visible; i++) priority[tail - 1 - i] = next[i];
                Array.Copy(next, tail, priority, tail, next.Length - tail);
            }
            Priority = priority;
            if (same) return true;
            foreach (var card in _window.Except(next)) release(card);
            _window = next;
            _start = start;
            Canvas.SetTop(items, start / columns * height);
            items.ItemsSource = next;
            return true;
        }

        public void Reveal(int index)
        {
            if (_scroll is null || index < 0 || _resetOffset) return;
            _scrollRevision++;
            var y = index / Columns * _rowHeight;
            var top = _scroll.Offset.Y;
            if (y < top) top = y;
            else if (y + _rowHeight > top + _scroll.Viewport.Height)
                top = y + _rowHeight - _scroll.Viewport.Height;
            _scroll.Offset = new Vector(0, Math.Max(0, top));
        }
    }
}
