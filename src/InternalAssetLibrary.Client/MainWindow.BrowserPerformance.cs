using Avalonia.Media.Imaging;
using InternalAssetLibrary.Client.Core.Http;
using InternalAssetLibrary.Client.Core.LocalAssets;
using InternalAssetLibrary.Client.ViewModels;

namespace InternalAssetLibrary.Client;

public sealed partial class MainWindow
{
    private sealed record LocalCardEntry(LocalAsset Source, string? Root, AssetCardViewModel Card, long Used);
    private sealed record CloudCardEntry(ApiAsset Source, string Path, CloudAssetCardViewModel Card, long Used);
    private readonly Dictionary<Guid, LocalCardEntry> _localCardCache = [];
    private readonly Dictionary<Guid, CloudCardEntry> _cloudCardCache = [];
    private readonly Dictionary<string, CloudDirectorySnapshot> _cloudDirectoryCache = [];
    private IReadOnlyList<ApiTag>? _navigationTags;
    private long _cardUse;
    private CloudAssetCardViewModel[] _observedCloudCards = [];
    private bool _cloudSelectionRefreshPending;

    private AssetCardViewModel LocalCard(LocalAsset source, string? root)
    {
        if (_localCardCache.TryGetValue(source.Id, out var previous))
        {
            if (previous.Root == root && (previous.Source with { Tags = source.Tags }) == source && previous.Source.Tags.SequenceEqual(source.Tags))
            {
                _localCardCache[source.Id] = previous with { Used = ++_cardUse };
                return previous.Card;
            }
            previous.Card.Dispose();
        }
        var card = AssetCardViewModel.FromLocalAsset(source, root);
        _localCardCache[source.Id] = new(source, root, card, ++_cardUse);
        return card;
    }

    private CloudAssetCardViewModel CloudCard(ApiAsset source)
    {
        var path = BuildCloudAssetFolderPath(source);
        if (_cloudCardCache.TryGetValue(source.Id, out var previous))
        {
            if (previous.Path == path && (previous.Source with { Tags = source.Tags }) == source && previous.Source.Tags.SequenceEqual(source.Tags))
            {
                _cloudCardCache[source.Id] = previous with { Used = ++_cardUse };
                return previous.Card;
            }
            previous.Card.Dispose();
        }
        var card = new CloudAssetCardViewModel(source, path);
        _cloudCardCache[source.Id] = new(source, path, card, ++_cardUse);
        return card;
    }

    private void TrimRetainedCards()
    {
        // Only off-screen cards consume this allowance. Active results remain complete.
        var localIds = VisibleLocalAssets.Select(c => c.Id).ToHashSet();
        var cloudIds = VisibleCloudAssets.Select(c => c.Id).ToHashSet();
        var candidates = _localCardCache.Values.Where(e => !localIds.Contains(e.Source.Id))
            .Select(e => (e.Used, Image: e.Card.Thumbnail, Remove: (Action)(() => { _localCardCache.Remove(e.Source.Id); e.Card.Dispose(); })))
            .Concat(_cloudCardCache.Values.Where(e => !cloudIds.Contains(e.Source.Id))
                .Select(e => (e.Used, Image: e.Card.Thumbnail, Remove: (Action)(() => { _cloudCardCache.Remove(e.Source.Id); e.Card.Dispose(); })))).OrderByDescending(e => e.Used).ToArray();
        long bytes = 0;
        for (var i = 0; i < candidates.Length; i++)
        {
            var entry = candidates[i];
            bytes += entry.Image is { } image ? (long)image.PixelSize.Width * image.PixelSize.Height * 4 : 0;
            if (i >= 192 || bytes > 32L * 1024 * 1024) entry.Remove();
        }
    }

    private void CloudCardsChanged()
    {
        foreach (var card in _observedCloudCards) card.PropertyChanged -= CloudSelectionPropertyChanged;
        _observedCloudCards = VisibleCloudAssets.ToArray();
        foreach (var card in _observedCloudCards) card.PropertyChanged += CloudSelectionPropertyChanged;
        if (_isLoading || _cloudSelectionRefreshPending) return;
        _cloudSelectionRefreshPending = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _cloudSelectionRefreshPending = false;
            if (!_shutdownStarted) UpdateCloudSelectionState();
        });
    }

    private void InvalidateCloudNavigationCache()
    {
        _cloudDirectoryCache.Clear();
        _navigationTags = null;
    }

    private void UpdateBrowserTagFilters(AssetCardCollection<CloudTagFilterItemViewModel> target,
        IEnumerable<string> names, IReadOnlyCollection<string> selected)
    {
        var tags = names.Order(StringComparer.OrdinalIgnoreCase).ToArray();
        var active = selected.ToHashSet(StringComparer.OrdinalIgnoreCase);
        active.IntersectWith(tags);
        if (target.Count == tags.Length + 1 && target[0].IsAll && target[0].IsSelected == (active.Count == 0) &&
            target.Skip(1).Select(t => (t.Name, t.IsSelected)).SequenceEqual(tags.Select(t => (t, active.Contains(t))))) return;
        var localLoading = _isLocalFilterLoading;
        var cloudLoading = _isCloudFilterLoading;
        _isLocalFilterLoading = _isCloudFilterLoading = true;
        try
        {
            target.ReplaceWith(new[] { new CloudTagFilterItemViewModel("全部标签", true, active.Count == 0) }
                .Concat(tags.Select(t => new CloudTagFilterItemViewModel(t, false, active.Contains(t)))).ToArray());
        }
        finally { _isLocalFilterLoading = localLoading; _isCloudFilterLoading = cloudLoading; }
    }

    private void RememberCloudDirectory(string key, CloudDirectorySnapshot directory)
    {
        _cloudDirectoryCache.Remove(key);
        _cloudDirectoryCache[key] = directory;
        // Session-only metadata; no downloaded file contents or account tokens.
        while (_cloudDirectoryCache.Count > 8 || _cloudDirectoryCache.Count > 1 && _cloudDirectoryCache.Values.Sum(v => v.Result.Items.Count) > 4096)
            _cloudDirectoryCache.Remove(_cloudDirectoryCache.Keys.First());
    }
}
