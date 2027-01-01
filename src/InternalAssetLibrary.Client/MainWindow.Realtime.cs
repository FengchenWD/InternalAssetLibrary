using InternalAssetLibrary.Client.Core.Http;
﻿using Avalonia.Threading;
using InternalAssetLibrary.Client.Core.Realtime;
using InternalAssetLibrary.Client.Services;
using InternalAssetLibrary.Contracts;

namespace InternalAssetLibrary.Client;

public sealed partial class MainWindow
{
    private readonly HashSet<string> _pendingRealtimeScopes = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _realtimeRefreshTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(350)
    };
    private LibraryRealtimeClient? _realtimeClient;
    private readonly HashSet<Guid> _changedAssets = [];
    private bool _refreshingRealtime;
    private readonly HashSet<Guid> _changedPreviews = [];
    private bool _pendingRealtimeCurrentUserRefresh;

    private void InitializeRealtimeUi()
    {
        _realtimeRefreshTimer.Tick += RealtimeRefreshTimer_OnTick;
        UiLocalization.Register(this, static window => window.RefreshRealtimeLocalization());
    }

    private async Task StartRealtimeAsync()
    {
        await StopRealtimeAsync();
        if (_serverOrigin is null || _currentUser is null ||
            string.IsNullOrWhiteSpace(_tokenProvider.AccessToken))
        {
            return;
        }

        var client = new LibraryRealtimeClient(_httpClient, _serverOrigin, _tokenProvider);
        client.ChangeReceived += RealtimeClient_OnChangeReceived;
        client.Connected += RealtimeClient_OnConnected;
        _realtimeClient = client;
        await client.StartAsync();
    }

    private async Task StopRealtimeAsync()
    {
        _realtimeRefreshTimer.Stop();
        _pendingRealtimeScopes.Clear();
        _changedAssets.Clear();
        _changedPreviews.Clear();
        _pendingRealtimeCurrentUserRefresh = false;
        var client = _realtimeClient;
        _realtimeClient = null;
        if (client is null)
        {
            return;
        }

        client.ChangeReceived -= RealtimeClient_OnChangeReceived;
        client.Connected -= RealtimeClient_OnConnected;
        await client.DisposeAsync();
    }

    private void RealtimeClient_OnConnected(object? sender, LibraryRealtimeConnectedEventArgs eventArgs)
    {
        if (!eventArgs.IsReconnect || !ReferenceEquals(sender, _realtimeClient))
        {
            return;
        }

        Dispatcher.UIThread.Post(() => _ = RefreshAfterRealtimeReconnectAsync(sender));
    }

    private void RealtimeClient_OnChangeReceived(object? sender, LibraryChangeReceivedEventArgs eventArgs)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(sender, _realtimeClient) || _currentUser is null)
            {
                return;
            }

            if (eventArgs.Notification.Scope == LibraryChangeScopes.Assets)
                _changedAssets.Add(eventArgs.Notification.EntityId ?? Guid.Empty);
            if (eventArgs.Notification.Scope == LibraryChangeScopes.Derivatives)
            {
                _changedPreviews.Add(eventArgs.Notification.EntityId ?? Guid.Empty);
                _cloudDirectoryCache.Clear();
            }
            else if (eventArgs.Notification.Scope is LibraryChangeScopes.Assets or LibraryChangeScopes.Tags
                or LibraryChangeScopes.Users or LibraryChangeScopes.Profiles)
                InvalidateCloudNavigationCache();
            _pendingRealtimeScopes.Add(eventArgs.Notification.Scope);
            if (eventArgs.Notification.Scope is LibraryChangeScopes.Users or LibraryChangeScopes.Profiles &&
                (eventArgs.Notification.EntityId is null ||
                 eventArgs.Notification.EntityId == _currentUser.Id))
            {
                _pendingRealtimeCurrentUserRefresh = true;
            }

            _realtimeRefreshTimer.Stop();
            _realtimeRefreshTimer.Start();
        });
    }

    private async void RealtimeRefreshTimer_OnTick(object? sender, EventArgs eventArgs)
    {
        _realtimeRefreshTimer.Stop();
        if (_currentUser is null ||
            _pendingRealtimeScopes.Count == 0 && !_pendingRealtimeCurrentUserRefresh)
        {
            _pendingRealtimeScopes.Clear();
            _changedAssets.Clear();
            _changedPreviews.Clear();
            _pendingRealtimeCurrentUserRefresh = false;
            return;
        }

        // Keep changes queued while a previous batch is awaiting the server.
        if (_refreshingRealtime) return;
        _refreshingRealtime = true;
        var changedAssets = _changedAssets.ToArray();
        var changedPreviews = _changedPreviews.ToArray();
        _changedAssets.Clear();
        _changedPreviews.Clear();
        var scopes = _pendingRealtimeScopes.ToHashSet(StringComparer.OrdinalIgnoreCase);
        _pendingRealtimeScopes.Clear();
        var refreshCurrentUser = _pendingRealtimeCurrentUserRefresh;
        _pendingRealtimeCurrentUserRefresh = false;
        var expectedClient = _realtimeClient;
        var expectedUserId = _currentUser.Id;
        try
        {
            var refreshAssets = scopes.Overlaps(
            [
                LibraryChangeScopes.Assets,
                LibraryChangeScopes.Tags,
                LibraryChangeScopes.Derivatives
            ]);
            var refreshUsers = scopes.Overlaps(
            [
                LibraryChangeScopes.Users,
                LibraryChangeScopes.Profiles
            ]);

            if (refreshCurrentUser && _api is not null)
            {
                var currentUser = await _api.GetCurrentUserAsync();
                if (!IsCurrentRealtimeSession(expectedClient, expectedUserId) ||
                    currentUser.Id != expectedUserId)
                {
                    return;
                }

                ApplyCurrentUser(currentUser, refreshOwnProfile: false);
            }

            if (!IsCurrentRealtimeSession(expectedClient, expectedUserId))
            {
                return;
            }

            var tasks = new List<Task>();
            if (refreshAssets && SharedPage.IsVisible)
            {
                var tagsChanged = scopes.Contains(LibraryChangeScopes.Tags);
                if (changedAssets.Length > 0 && (refreshUsers || tagsChanged || _cloudCategoryFilterIndex == 5))
                    tasks.Add(RefreshCloudLibraryAsync());
                else if (tagsChanged || refreshUsers || changedPreviews.Contains(Guid.Empty))
                    tasks.Add(RefreshCloudAssetsAsync());
                else if (_cloudCategoryFilterIndex != 5)
                    tasks.Add(RefreshChangedAssetsAsync(changedAssets, changedPreviews));
            }
            else if (refreshUsers && SharedPage.IsVisible)
            {
                tasks.Add(RefreshCloudAssetsAsync());
            }

            if (refreshAssets && RecycleBinPage.IsVisible)
            {
                tasks.Add(RefreshMyRecycleBinAsync());
            }

            if ((refreshAssets || refreshUsers) && ProfilePage.IsVisible &&
                _displayedProfileUserId is not null)
            {
                tasks.Add(RefreshDisplayedProfileAsync());
            }

            if (refreshUsers && UsersPage.IsVisible)
            {
                tasks.Add(RefreshUsersAsync());
            }

            if (scopes.Contains(LibraryChangeScopes.Luts))
            {
                tasks.Add(ReloadLutsAsync());
                if (!refreshAssets && !refreshUsers && SharedPage.IsVisible &&
                    _cloudCategoryFilterIndex == 5)
                {
                    tasks.Add(RefreshCloudAssetsAsync());
                }

                if (!refreshAssets && !refreshUsers && ProfilePage.IsVisible &&
                    _displayedProfileUserId is not null)
                {
                    tasks.Add(RefreshDisplayedProfileAssetsAsync());
                }
            }

            if (SharedPage.IsVisible && scopes.Contains(LibraryChangeScopes.Markers) &&
                _selectedCloudAsset is { } selectedCloudAsset)
            {
                tasks.Add(RefreshCloudMarkerSummaryAsync(selectedCloudAsset.Asset));
            }

            await Task.WhenAll(tasks);
        }
        catch (Exception exception)
        {
            if (!IsCurrentRealtimeSession(expectedClient, expectedUserId))
            {
                return;
            }

            if (await HandleSessionFailureAsync(exception))
            {
                return;
            }

            UiLocalization.SetText(
                CloudSummaryText,
                "实时刷新失败：{0}",
                UserMessage(exception));
        }
        finally
        {
            _refreshingRealtime = false;
            if (_pendingRealtimeScopes.Count > 0 && !_shutdownStarted)
                _realtimeRefreshTimer.Start();
        }
    }

    private async Task RefreshChangedAssetsAsync(Guid[] changes, Guid[] previews)
    {
        var api = _api;
        var user = _currentUser?.Id;
        var directory = _directory;
        var version = _cloudRequestVersion;
        if (api == null || user == null) return;
        // Older servers use the same scope for folders and files.
        if (changes.Contains(Guid.Empty) || changes.Length > 6 || _cloudFolders.Any(f => changes.Contains(f.Id)))
        {
            await RefreshCloudLibraryAsync();
            return;
        }
        if (directory == null || _cloudRefreshCancellation != null)
        {
            if (changes.Length > 0) await RefreshCloudLibraryAsync();
            else await RefreshCloudAssetsAsync();
            return;
        }
        var query = directory.Query;
        var items = directory.Result.Items.ToDictionary(item => item.Id);
        var ids = changes.Union(previews.Where(items.ContainsKey)).ToArray();
        if (ids.Length == 0) return;
        if (ids.Length > 6 || changes.Length > 0 && (directory.HasMore || query.IncludeDescendantFolders ||
            !string.IsNullOrWhiteSpace(query.Search) || query.Tag != null || query.AnyTags != null ||
            query.UploadedFrom != null || query.UploadedTo != null || query.UploaderId != null))
        {
            if (changes.Length > 0) await RefreshCloudLibraryAsync();
            else await RefreshCloudAssetsAsync();
            return;
        }

        bool StillCurrent() => api == _api && user == _currentUser?.Id && !_shutdownStarted &&
            SharedPage.IsVisible && _cloudCategoryFilterIndex != 5 && ReferenceEquals(directory, _directory) &&
            version == _cloudRequestVersion && _cloudRefreshCancellation == null;

        foreach (var id in ids)
        {
            ApiAsset asset;
            try { asset = await api.GetAssetAsync(id); }
            catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                // A new folder, lost access or a purged item cannot be inferred from this notification.
                if (StillCurrent()) await RefreshCloudLibraryAsync();
                return;
            }
            if (!StillCurrent()) return;
            if (!changes.Contains(id) && (asset.State != ApiAssetState.Active ||
                asset.CurrentVersionId != items[id].CurrentVersionId || asset.FolderId != items[id].FolderId ||
                asset.Category != items[id].Category))
            {
                await RefreshCloudAssetsAsync();
                return;
            }
            if (!changes.Contains(id))
            {
                items[id] = asset;
                continue;
            }
            if (asset.State != ApiAssetState.Active || query.RootOnly && asset.FolderId != null ||
                query.FolderId != null && asset.FolderId != query.FolderId ||
                (query.AudioOnly ? asset.Category is not (ApiAssetCategory.Bgm or ApiAssetCategory.SoundEffect)
                                 : query.Category != null && asset.Category != query.Category))
                items.Remove(id);
            else
                items[id] = asset;
        }
        var result = directory.Result;
        if (changes.Length == 0)
        {
            ShowDirectory(directory with { Result = result with { Items = result.Items.Select(i => items[i.Id]).ToArray() } });
            return;
        }
        var sorted = items.Values.ToArray();
        Array.Sort(sorted, (left, right) =>
        {
            var order = query.Sort switch
            {
                ApiAssetSort.Name => StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name),
                ApiAssetSort.Size => left.SizeBytes.CompareTo(right.SizeBytes),
                _ => left.UploadedAt.CompareTo(right.UploadedAt)
            };
            if (order == 0) return left.Id.CompareTo(right.Id);
            return query.Order == ApiSortOrder.Descending ? -order : order;
        });
        ShowDirectory(directory with { Result = result with { Items = sorted, Total = sorted.Length } });
    }

    private async Task RefreshAfterRealtimeReconnectAsync(object? expectedClient)
    {
        if (!ReferenceEquals(expectedClient, _realtimeClient) ||
            _api is null || _currentUser is null)
        {
            return;
        }

        var expectedUserId = _currentUser.Id;
        try
        {
            var currentUser = await _api.GetCurrentUserAsync();
            if (!IsCurrentRealtimeSession(expectedClient, expectedUserId) ||
                currentUser.Id != expectedUserId)
            {
                return;
            }

            ApplyCurrentUser(currentUser, refreshOwnProfile: false);

            var tasks = new List<Task> { ReloadLutsAsync() };
            if (SharedPage.IsVisible)
            {
                tasks.Add(RefreshCloudLibraryAsync());
            }

            if (UsersPage.IsVisible)
            {
                tasks.Add(RefreshUsersAsync());
            }

            if (RecycleBinPage.IsVisible)
            {
                tasks.Add(RefreshMyRecycleBinAsync());
            }

            if (ProfilePage.IsVisible && _displayedProfileUserId is not null)
            {
                tasks.Add(RefreshDisplayedProfileAsync());
            }

            if (SharedPage.IsVisible && _selectedCloudAsset is { } selectedCloudAsset)
            {
                tasks.Add(RefreshCloudMarkerSummaryAsync(selectedCloudAsset.Asset));
            }

            await Task.WhenAll(tasks);
        }
        catch (Exception exception)
        {
            if (!IsCurrentRealtimeSession(expectedClient, expectedUserId))
            {
                return;
            }

            if (await HandleSessionFailureAsync(exception))
            {
                return;
            }

            UiLocalization.SetText(
                CloudSummaryText,
                "重连后的补偿刷新失败：{0}",
                UserMessage(exception));
        }
    }

    private async Task RefreshDisplayedProfileAsync()
    {
        if (!ProfilePage.IsVisible || _api is null || _displayedProfileUserId is null)
        {
            return;
        }

        var requestedUserId = _displayedProfileUserId.Value;
        var requestVersion = Volatile.Read(ref _profilePageRequestVersion);
        if (requestedUserId == _currentUser?.Id)
        {
            var current = await _api.GetCurrentUserAsync();
            if (!ProfilePage.IsVisible ||
                requestVersion != Volatile.Read(ref _profilePageRequestVersion) ||
                _displayedProfileUserId != requestedUserId ||
                current.Id != requestedUserId)
            {
                return;
            }

            ApplyCurrentUser(current);
            ShowCurrentProfile();
            return;
        }

        var profile = await _api.GetUserAsync(requestedUserId);
        if (!ProfilePage.IsVisible ||
            requestVersion != Volatile.Read(ref _profilePageRequestVersion) ||
            _displayedProfileUserId != requestedUserId || profile.Id != requestedUserId)
        {
            return;
        }

        _publicProfileSnapshot = profile;
        ProfileTitleText.Text = string.IsNullOrWhiteSpace(profile.DisplayName)
            ? profile.Username
            : profile.DisplayName;
        ProfileSubtitleText.Text = $"@{profile.Username}";
        if (string.IsNullOrWhiteSpace(profile.Bio))
        {
            UiLocalization.SetText(ProfileHeaderBioText, "这个人还没有写个人简介。");
        }
        else
        {
            ProfileHeaderBioText.Text = profile.Bio;
        }

        UiLocalization.SetText(
            ProfileHeaderRoleText,
            profile.IsEnabled ? "团队成员" : "已停用账号");
        PopulateProfileFields(
            profile.Username,
            profile.DisplayName,
            profile.Bio,
            profile.Birthday,
            profile.Gender,
            profile.CustomGender,
            profile.Contact);
        await LoadProfileAvatarAsync(profile.Id, profile.HasAvatar);
        if (!ProfilePage.IsVisible ||
            requestVersion != Volatile.Read(ref _profilePageRequestVersion) ||
            _displayedProfileUserId != requestedUserId)
        {
            return;
        }

        SetProfileEditable(false);
        UpdateProfileAssetCounts(profile.AssetCounts);
        await LoadProfileAssetsAsync(profile.Id);
    }

    private bool IsCurrentRealtimeSession(object? expectedClient, Guid expectedUserId) =>
        ReferenceEquals(expectedClient, _realtimeClient) && _currentUser?.Id == expectedUserId;

    private void RefreshRealtimeLocalization()
    {
        if (_publicProfileSnapshot is not { } profile ||
            _displayedProfileUserId == _currentUser?.Id)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(profile.Bio))
        {
            UiLocalization.SetText(ProfileHeaderBioText, "这个人还没有写个人简介。");
        }

        UiLocalization.SetText(
            ProfileHeaderRoleText,
            profile.IsEnabled ? "团队成员" : "已停用账号");
    }
}
