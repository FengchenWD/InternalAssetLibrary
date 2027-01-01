using InternalAssetLibrary.Server.Data;
using InternalAssetLibrary.Server.Security;
using InternalAssetLibrary.Server.Services;

namespace InternalAssetLibrary.Server.Api;

internal static class SourceReplacementConcurrency
{
    internal static Guid ExpectedVersion(HttpContext context)
    {
        var values = context.Request.Query["expectedVersionId"];
        if (values.Count != 1 || !Guid.TryParse(values[0], out var version) || version == Guid.Empty)
            throw new ApiException(StatusCodes.Status428PreconditionRequired,
                "replacement_precondition_required", "换源必须携带开始操作时的版本；请升级客户端并重新发起，不能直接重试旧任务。");
        return version;
    }

    internal static void RequireVersion(Guid actual, Guid expected)
    {
        if (actual != expected)
            throw new ApiException(StatusCodes.Status409Conflict, "source_version_conflict",
                "素材已被其他请求更新；本次换源未提交，请刷新并重新核对后操作。");
    }

    internal static async Task DiscardUncommittedAsync(IAppDataStore store, IObjectStore objects, string key)
    {
        try
        {
            await ObjectDeletionOutbox.DeleteUnreferencedAsync(store, objects, key, null, CancellationToken.None);
        }
        catch { /* Retain an uncommitted object rather than mask the original error. */ }
    }
}
