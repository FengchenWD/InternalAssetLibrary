using InternalAssetLibrary.Contracts;
using InternalAssetLibrary.Client.ViewModels;
using System.Text.Json;
using Avalonia.Interactivity;
using InternalAssetLibrary.Client.Core.Http;
using InternalAssetLibrary.Client.Services;

namespace InternalAssetLibrary.Client;

public sealed partial class MainWindow
{
    private sealed record CloudDirectorySnapshot(ApiAssetListQuery Query, string[] Tags,
        IReadOnlyList<ApiTag> AvailableTags, ApiPage<ApiAsset> Result)
    {
        public bool HasMore => Result.Items.Count < Result.Total;
    }

    private CloudDirectorySnapshot? _directory;
    private bool _selectingAll;
    private bool _loadingNextPage;
    private bool _nextPageFailed;

    private static string DirectoryKey(ApiAssetListQuery query) => JsonSerializer.Serialize(query);

    private async Task<ApiPage<ApiAsset>> ReadAssetPageAsync(AssetLibraryApiClient api, ApiAssetListQuery query,
        CancellationToken token)
    {
        var page = await api.ListAssetsAsync(query, token);
        token.ThrowIfCancellationRequested();
        if (page.FilterVersion >= 2 || query.Page != 1) return page;

        // Older servers do not understand anyTag or multi-word searches.
        if (query.AnyTags is not { Length: > 0 } &&
            (query.Search ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length < 2)
            return page;
        var matches = await ListAllAssetsAsync(query with { AnyTags = null }, token);
        if (query.AnyTags is { Length: > 0 } tags)
        {
            var selected = tags.ToHashSet(StringComparer.OrdinalIgnoreCase);
            matches = matches.Where(item => item.Tags.Any(selected.Contains)).ToArray();
        }
        return new ApiPage<ApiAsset>(matches, 1, query.PageSize, matches.Count);
    }

    private static async Task<ApiPage<ApiAsset>> ReadNextAsync(AssetLibraryApiClient api,
        ApiAssetListQuery query, ApiPage<ApiAsset> page, HashSet<Guid> ids, CancellationToken token)
    {
        var next = await api.ListAssetsAsync(query with { Page = page.Page + 1 }, token);
        token.ThrowIfCancellationRequested();
        if (next.Page != page.Page + 1 || next.Total != page.Total || next.Items.Count == 0 ||
            next.Items.Any(asset => !ids.Add(asset.Id)) || ids.Count > next.Total)
            throw new InvalidDataException("素材列表已变化，请刷新后再试。");
        return next;
    }

    private async Task<ApiPage<ApiAsset>> RefreshLoadedPagesAsync(AssetLibraryApiClient api,
        ApiAssetListQuery query, CancellationToken token)
    {
        var pages = _cloudSelectionResultKey == DirectoryKey(query) ? _directory?.Result.Page ?? 1 : 1;
        var page = await ReadAssetPageAsync(api, query, token);
        if (pages == 1 || page.Items.Count >= page.Total) return page;
        var items = page.Items.ToList();
        var ids = items.Select(asset => asset.Id).ToHashSet();
        while (page.Page < pages && items.Count < page.Total)
        {
            page = await ReadNextAsync(api, query, page, ids, token);
            items.AddRange(page.Items);
        }
        return page with { Items = items };
    }

    private void ClearCloudResults()
    {
        _directory = null;
        _cloudSelectionResultKey = null;
        _cloudAssets = [];
        CancelCloudThumbnailLoading();
        CancelPendingHover();
        if (_selectedCloudAsset is not null) CloseDetail_OnClick(null, new RoutedEventArgs());
        _cloudViewport.Clear();
        VisibleCloudAssets.Clear();
        TrimRetainedCards();
        ApplyCloudAssetDisplayMode();
    }

    private void ShowDirectory(CloudDirectorySnapshot directory)
    {
        _directory = directory;
        RememberCloudDirectory(DirectoryKey(directory.Query), directory);
        _nextPageFailed = false;
        RenderCloudAssets(directory.Query, directory.Tags, directory.Result.Items, directory.AvailableTags);
        var result = directory.Result;
        if (directory.HasMore)
            UiLocalization.SetText(CloudSummaryText, "已加载 {0:N0} / {1:N0} 个素材", result.Items.Count, result.Total);
        else UiLocalization.SetText(CloudSummaryText, "共 {0:N0} 个素材", result.Total);
    }

    private void UpdatePagingButton()
    {
        if (CloudMore is null) return;
        CloudMore.IsVisible = _activePage == "shared" && _currentUser != null &&
            _cloudCategoryFilterIndex != 5 && _directory?.HasMore == true;
        CloudMore.IsEnabled = _cloudRefreshCancellation is null && !_isCloudBatchOperationRunning;
        CloudMore.Content = UiLocalization.Text(_nextPageFailed ? "重试" : "加载更多");
    }

    private async void CloudMore_OnClick(object? sender, RoutedEventArgs args) =>
        await LoadMoreAssetsAsync(false);

    private void PrefetchCloudPage()
    {
        if (_nextPageFailed || _directory?.HasMore != true || _cloudRefreshCancellation != null ||
            _activePage != "shared" || _cloudCategoryFilterIndex == 5 || _isCloudBatchOperationRunning) return;
        var scroll = CloudAssetScroll.IsVisible ? CloudAssetScroll : CloudAssetListScroll;
        if (scroll.Viewport.Height > 0 && scroll.Extent.Height > 0 &&
            scroll.Offset.Y + scroll.Viewport.Height * 1.5 >= scroll.Extent.Height)
            _ = LoadMoreAssetsAsync(false);
    }

    private async Task<bool> LoadMoreAssetsAsync(bool all)
    {
        var directory = _directory;
        var api = _api;
        var user = _currentUser?.Id;
        if (all && _loadingNextPage) CancelLatestRefresh(ref _cloudRefreshCancellation);
        if (directory == null || api == null || user == null || _cloudRefreshCancellation != null ||
            _shutdownStarted || _activePage != "shared" || _cloudCategoryFilterIndex == 5) return false;
        if (!directory.HasMore) return true;

        var cancellation = StartLatestRefresh(ref _cloudRefreshCancellation);
        _loadingNextPage = !all;
        var token = cancellation.Token;
        UpdatePagingButton();
        try
        {
            var page = directory.Result;
            var assets = page.Items.ToList();
            var ids = assets.Select(asset => asset.Id).ToHashSet();
            do
            {
                CloudSummaryText.Text = (all ? "正在全选 " : "正在加载 ") + $"{assets.Count:N0} / {page.Total:N0}";
                var next = await ReadNextAsync(api, directory.Query, page, ids, token);
                if (token.IsCancellationRequested || _directory != directory || _api != api || _currentUser?.Id != user ||
                    _shutdownStarted || _activePage != "shared" || _cloudCategoryFilterIndex == 5) return false;
                assets.AddRange(next.Items);
                page = next;
            } while (all && assets.Count < page.Total);

            ShowDirectory(directory with { Result = page with { Items = assets } });
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
        catch (Exception exception)
        {
            if (!token.IsCancellationRequested && _directory == directory && !await HandleSessionFailureAsync(exception))
            {
                _nextPageFailed = true;
                CloudSummaryText.Text = "加载中断，已保留当前结果。" + UserMessage(exception);
            }
            return false;
        }
        finally
        {
            if (_cloudRefreshCancellation == cancellation) _loadingNextPage = false;
            FinishLatestRefresh(ref _cloudRefreshCancellation, cancellation);
            if (!_shutdownStarted) UpdatePagingButton();
        }
    }

    private async Task RefreshCloudAssetsAsync(bool navigation = false)
    {
        if (_api is null || _currentUser is null)
        {
            return;
        }

        if (!navigation) InvalidateCloudNavigationCache();
        var expectedApi = _api;
        _loadingNextPage = false;
        var requestVersion = Interlocked.Increment(ref _cloudRequestVersion);
        var expectedUserId = _currentUser.Id;
        var cancellation = StartLatestRefresh(ref _cloudRefreshCancellation);
        var cancellationToken = cancellation.Token;
        var category = _cloudCategoryFilterIndex switch
        {
            1 => (ApiAssetCategory?)null,
            2 => (ApiAssetCategory?)null,
            3 => ApiAssetCategory.Video,
            4 => ApiAssetCategory.Image,
            _ => (ApiAssetCategory?)null
        };
        var (sort, order) = CloudSortFilter.SelectedIndex switch
        {
            0 => (ApiAssetSort.UploadedAt, ApiSortOrder.Descending),
            1 => (ApiAssetSort.UploadedAt, ApiSortOrder.Ascending),
            2 => (ApiAssetSort.Name, ApiSortOrder.Ascending),
            3 => (ApiAssetSort.Name, ApiSortOrder.Descending),
            4 => (ApiAssetSort.Size, ApiSortOrder.Descending),
            _ => (ApiAssetSort.Name, ApiSortOrder.Ascending)
        };
        var requestedTags = _activeCloudTags;
        var serverTag = requestedTags.Length == 1 ? requestedTags[0] : null;
        UpdatePagingButton();


        try
        {
            if (_cloudCategoryFilterIndex == 5)
            {
                _directory = null;
                var luts = await ListAllSharedCloudLutsAsync(cancellationToken);
                if (requestVersion != Volatile.Read(ref _cloudRequestVersion) ||
                    _currentUser?.Id != expectedUserId || !ReferenceEquals(_api, expectedApi) ||
                    cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                RebuildSharedCloudLuts(luts);
                ApplyCloudAssetDisplayMode();
                UiLocalization.SetText(CloudSummaryText, "共 {0:N0} 个团队 LUT", luts.Count);
                UiLocalization.SetText(CloudConnectionText, "已登录：{0}", _currentUser.DisplayName);
                return;
            }

            var query = new ApiAssetListQuery(
                Search: CloudSearchBox.Text?.Trim(),
                PageSize: 100,
                AudioOnly: _cloudCategoryFilterIndex is 1 or 2,
                AnyTags: requestedTags.Length > 1 ? requestedTags.OrderBy(t => t).ToArray() : null,
                Category: category,
                Tag: serverTag,
                Sort: sort,
                Order: order,
                UploadedFrom: StartOfLocalDateUtc(_cloudFrom),
                UploadedTo: EndOfLocalDateUtc(_cloudTo),
                FolderId: _selectedCloudFolderId,
                IncludeDescendantFolders: _searchChildren &&
                                          !string.IsNullOrWhiteSpace(CloudSearchBox.Text),
                RootOnly: !_allCloudAssets && _selectedCloudFolderId is null &&
                          !(_searchChildren &&
                            !string.IsNullOrWhiteSpace(CloudSearchBox.Text)));
            var key = DirectoryKey(query);
            if (_cloudSelectionResultKey != key)
            {
                if (navigation && _cloudDirectoryCache.TryGetValue(key, out var cached))
                    ShowDirectory(cached);
                else
                {
                    ClearCloudResults();
                    CloudEmptyState.IsVisible = false;
                }
            }
            CloudSummaryText.Text = _directory == null ? "正在读取共享素材…" : "正在更新当前目录…";
            var assetsTask = RefreshLoadedPagesAsync(expectedApi, query, cancellationToken);
            var tagsTask = _navigationTags is { } tags
                ? Task.FromResult(tags) : expectedApi.ListTagsAsync(cancellationToken);
            await Task.WhenAll(assetsTask, tagsTask);
            cancellationToken.ThrowIfCancellationRequested();
            var availableTags = await tagsTask;
            var names = availableTags.Select(tag => tag.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var active = requestedTags.Where(names.Contains).ToArray();
            var result = await assetsTask;
            if (active.Length != requestedTags.Length)
            {
                query = query with { Tag = active.Length == 1 ? active[0] : null,
                    AnyTags = active.Length > 1 ? active.OrderBy(t => t).ToArray() : null };
                key = DirectoryKey(query);
                result = await ReadAssetPageAsync(expectedApi, query, cancellationToken);
            }
            if (requestVersion != _cloudRequestVersion || _currentUser?.Id != expectedUserId ||
                _api != expectedApi || cancellationToken.IsCancellationRequested) return;

            _navigationTags = availableTags;
            var directory = new CloudDirectorySnapshot(query, active, availableTags, result);
            ShowDirectory(directory);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            if (requestVersion != Volatile.Read(ref _cloudRequestVersion) ||
                _currentUser?.Id != expectedUserId || !ReferenceEquals(_api, expectedApi) ||
                cancellationToken.IsCancellationRequested)
            {
                return;
            }

            if (await HandleSessionFailureAsync(exception) ||
                requestVersion != Volatile.Read(ref _cloudRequestVersion) ||
                _currentUser?.Id != expectedUserId || !ReferenceEquals(_api, expectedApi) ||
                cancellationToken.IsCancellationRequested)
            {
                return;
            }

            _isCloudFilterLoading = false;
            if (_directory is null && _cloudCategoryFilterIndex != 5)
            {
                CloudEmptyState.Text = "读取失败，请刷新重试";
                CloudEmptyState.IsVisible = true;
            }
            CloudSummaryText.Text = (_directory is null ? "读取失败，" : "刷新失败，显示上次结果。") + UserMessage(exception);
        }
        finally
        {
            FinishLatestRefresh(ref _cloudRefreshCancellation, cancellation);
            if (!_shutdownStarted) UpdatePagingButton();
        }
    }

    private void RenderCloudAssets(ApiAssetListQuery query, string[] requestedTags,
        IReadOnlyList<ApiAsset> assets, IReadOnlyList<ApiTag> availableTags)
    {
        if (_currentUser is null) return;
        var tagNames = availableTags.Select(tag => tag.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selectedTags = requestedTags.Where(tagNames.Contains).ToArray();
        CloudEmptyState.Text = "当前文件夹暂无符合筛选条件的素材";
        var resultKey = DirectoryKey(query);
        var selectedAssetIds = _cloudSelectionResultKey == resultKey ? VisibleCloudAssets.Where(asset => asset.IsSelected).Select(asset => asset.Id).ToHashSet() : new HashSet<Guid>();
        _cloudSelectionResultKey = resultKey;
        _cloudAssets = assets;
        ClearSharedCloudLuts();
        var detailAssetId = _selectedCloudAsset?.Id;
        _isUpdatingCloudSelection = true;
        try
        {
            var cards = _cloudAssets.Select(asset =>
            {
                var card = CloudCard(asset);
                card.IsSelected = selectedAssetIds.Contains(asset.Id);
                return card;
            }).ToArray();
            var resultsChanged = VisibleCloudAssets.ReplaceWith(cards);
            _cloudViewport.UpdateSource(query.FolderId, resultKey, resultsChanged);
            if (resultsChanged && _activePage == "shared")
            {
                CancelCloudThumbnailLoading();
                CancelPendingHover();
            }
        }
        finally { _isUpdatingCloudSelection = false; }
        TrimRetainedCards();
        ScheduleAdaptiveAssetCardWidthUpdate();
        if (detailAssetId is { } selectedDetailId)
        {
            var refreshedDetail = VisibleCloudAssets.FirstOrDefault(asset => asset.Id == selectedDetailId);
            if (refreshedDetail is null)
            {
                CloseDetail_OnClick(null, new RoutedEventArgs());
            }
            else
            {
                if (!ReferenceEquals(refreshedDetail, _selectedCloudAsset)) SelectCloudAsset(refreshedDetail);
            }
        }
    
        _activeCloudTags = selectedTags;
        if (CloudFilterToggleButton.Flyout?.IsOpen != true)
            UpdateBrowserTagFilters(CloudTagFilters, availableTags.Select(tag => tag.Name), selectedTags);
        UpdateCloudTagFilterLabel();
        ApplyCloudAssetDisplayMode();
        UiLocalization.SetText(CloudSummaryText, "共 {0:N0} 个素材", assets.Count);
        UiLocalization.SetText(CloudConnectionText, "已登录：{0}", _currentUser.DisplayName);
    }
}
