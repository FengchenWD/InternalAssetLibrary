using InternalAssetLibrary.Server.Data;

namespace InternalAssetLibrary.Server.Services;

internal sealed class ObjectDeletionOutbox(
    IAppDataStore store,
    IObjectStore objects,
    ILogger<ObjectDeletionOutbox> logger,
    MigrationProtection? protection = null) : IDisposable
{
    private readonly SemaphoreSlim _processGate = new(1, 1);

    public string[] Enqueue(
        AppState state,
        IEnumerable<string> objectKeys,
        DateTimeOffset createdAt)
    {
        var keys = objectKeys
            .Where(key => !string.IsNullOrWhiteSpace(key))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var queued = state.PendingObjectDeletions
            .Where(item => item.ProviderUploadId is null)
            .Select(item => item.ObjectKey)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            if (queued.Add(key))
            {
                state.PendingObjectDeletions.Add(new PendingObjectDeletionRecord
                {
                    ObjectKey = key,
                    CreatedAt = createdAt
                });
            }
        }

        return keys;
    }

    public void EnqueueAbort(AppState state, DirectUploadSessionRecord session)
    {
        if (!state.PendingObjectDeletions.Any(item => item.ObjectKey == session.ObjectKey &&
            item.ProviderUploadId == session.ProviderUploadId))
            state.PendingObjectDeletions.Add(new PendingObjectDeletionRecord
            {
                ObjectKey = session.ObjectKey, ProviderUploadId = session.ProviderUploadId,
                CreatedAt = DateTimeOffset.UtcNow
            });
    }

    public async Task RetryPendingAsync(CancellationToken cancellationToken)
    {
        // Do not consume or mark queued work complete while automatic maintenance is paused.
        if (protection is { BusinessTasksEnabled: false }) return;
        var keys = await store.ProjectAsync(
            state => state.PendingObjectDeletions
                .Where(item => protection is null || protection.AllowsAutomaticCleanup(item.CreatedAt))
                .Select(item => item.ObjectKey).ToArray(),
            cancellationToken);
        await TryProcessAsync(keys, cancellationToken);
    }

    public async Task TryProcessAsync(
        IEnumerable<string> objectKeys,
        CancellationToken cancellationToken)
    {
        var keys = objectKeys.Distinct(StringComparer.Ordinal).ToArray();
        if (keys.Length == 0)
        {
            return;
        }

        await _processGate.WaitAsync(cancellationToken);
        try
        {
            foreach (var key in keys)
            {
                var pendingTasks = await store.ProjectAsync(state => state.PendingObjectDeletions
                    .Where(item => item.ObjectKey == key).Select(item => new { item.ProviderUploadId, item.CreatedAt }).ToArray(), cancellationToken);
                foreach (var pendingTask in pendingTasks)
                {
                try
                {
                    if (key.StartsWith("site/", StringComparison.OrdinalIgnoreCase) ||
                        key.StartsWith("backups/", StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Website media and backup archives are outside library cleanup ownership.");
                    if (pendingTask.ProviderUploadId is { } uploadId)
                        await objects.AbortMultipartUploadAsync(key, uploadId, cancellationToken);
                    else
                        await DeleteUnreferencedAsync(store, objects, key, pendingTask.CreatedAt, cancellationToken);
                    await store.UpdateAsync(state =>
                    {
                        if (pendingTask.ProviderUploadId is null && IsReferenced(state, key))
                            throw new IOException("Object reference changed during cleanup.");
                        state.PendingObjectDeletions.RemoveAll(item =>
                            item.CreatedAt == pendingTask.CreatedAt &&
                            item.ObjectKey.Equals(key, StringComparison.Ordinal) &&
                            item.ProviderUploadId == pendingTask.ProviderUploadId);
                        return true;
                    }, CancellationToken.None);
                }
                catch (OperationCanceledException exception) when (cancellationToken.IsCancellationRequested)
                {
                    await RecordFailureAsync(key, pendingTask.ProviderUploadId,exception.Message);
                    logger.LogInformation(
                        exception,
                        "Object deletion for {ObjectKey} was interrupted and remains scheduled for retry.",
                        key);
                    break;
                }
                catch (Exception exception)
                {
                    await RecordFailureAsync(key, pendingTask.ProviderUploadId,exception.Message);
                    logger.LogError(
                        exception,
                        "Could not delete object {ObjectKey}; the durable deletion task remains scheduled for retry.",
                        key);
                }
                }
            }
        }
        catch(Exception error) when(error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogError(error,"Deletion retry could not finish; committed source and durable pending tasks are preserved.");
        }
        finally
        {
            _processGate.Release();
        }
    }

    internal static async Task DeleteUnreferencedAsync(IAppDataStore store, IObjectStore objects,
        string key, DateTimeOffset? pendingSince, CancellationToken token)
    {
        if (key.StartsWith("site/", StringComparison.OrdinalIgnoreCase) ||
            key.StartsWith("backups/", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Object outside library cleanup ownership.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        if (store is SqliteAppDataStore sqlite)
        {
            await sqlite.DeleteUnreferencedAsync(key, pendingSince, ct => objects.DeleteAsync(key, ct), timeout.Token);
            return;
        }
        await store.ReadLockedAsync(async state =>
        {
            if (IsReferenced(state, key)) throw new IOException("Object is still referenced; deletion deferred.");
            await objects.DeleteAsync(key, timeout.Token);
            return true;
        }, timeout.Token);
    }

    internal static bool IsReferenced(AppState state,string key) =>
        state.Assets.Any(asset => asset.ObjectKey==key ||
            asset.PreviousVersions.Any(version=>version.HasOriginal&&version.ObjectKey==key) ||
            asset.Derivatives.Thumbnail.ObjectKey==key || asset.Derivatives.Proxy.ObjectKey==key) ||
        state.TeamLuts.Any(lut=>lut.ObjectKey==key) ||
        state.Users.Any(user=>user.AvatarFileName==key) || state.DirectUploadSessions.Any(session=>session.ObjectKey==key);

    private async Task RecordFailureAsync(string objectKey, string? providerUploadId,string error)
    {
        try
        {
            await store.UpdateAsync(state =>
            {
                var pending = state.PendingObjectDeletions.FirstOrDefault(item =>
                    item.ObjectKey.Equals(objectKey, StringComparison.Ordinal) && item.ProviderUploadId == providerUploadId);
                if (pending is not null)
                {
                    pending.LastAttemptAt = DateTimeOffset.UtcNow;
                    pending.LastError = error.Length>500 ? error[..500] : error;
                    if (pending.FailureCount < int.MaxValue)
                    {
                        pending.FailureCount++;
                    }
                }

                return true;
            }, CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogError(
                exception,
                "Could not update the durable deletion attempt for {ObjectKey}; the original task remains persisted.",
                objectKey);
        }
    }

    public void Dispose() => _processGate.Dispose();
}
