using System.Reflection;
using System.Text.Json;
using InternalAssetLibrary.Server.Api;
using InternalAssetLibrary.Server.Data;
using InternalAssetLibrary.Server.Realtime;
using InternalAssetLibrary.Server.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

internal static class RecycleActorSelfTests
{
    public static async Task<int> RunAsync(string output)
    {
        var state = new AppState();
        UserRecord User(string name, bool admin) => new() { Id = Guid.NewGuid(), Username = name,
            NormalizedUsername = name, PasswordHash = "unused", IsAdmin = admin, IsEnabled = true,
            Permissions = [PermissionNames.BrowseAssets, PermissionNames.DeleteOwnAssets, PermissionNames.AccessBgm] };
        var a = User("A", true); var b = User("B", false); state.Users.AddRange([a, b]);
        var asset = new AssetRecord { Id = Guid.NewGuid(), CurrentVersionId = Guid.NewGuid(), Name = "fixture",
            Category = "bgm", OriginalFileName = "fixture.mp3", Extension = ".mp3", ContentHash = "hash",
            ObjectKey = "fixture/key", UploadedByUserId = b.Id, Tags = ["tag"], FolderId = Guid.NewGuid() };
        state.Assets.Add(asset);
        var identity = (asset.UploadedByUserId, asset.CurrentVersionId, asset.ObjectKey, asset.FolderId, asset.Version);
        var store = new Store(state);
        HttpContext Context(UserRecord user)
        {
            var context = new DefaultHttpContext();
            context.Items[BearerSessionMiddleware.IdentityKey] = new RequestIdentity(user.Id, Guid.NewGuid(), user.Username, user.IsAdmin, user.Permissions);
            return context;
        }
        async Task<IResult> Call(string name, params object[] args) => await (Task<IResult>)typeof(AdminAssetEndpoints)
            .GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, args)!;
        async Task<int> Count(UserRecord user, bool personal)
        {
            var context = Context(user); context.Request.QueryString = new QueryString("?state=recycled");
            var result = await Call(personal ? "ListMyRecycleBinAsync" : "ListAssetsAsync", context, store);
            return ((PageResult<object>)((IValueHttpResult)result).Value!).Total;
        }
        var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Require(!JsonSerializer.Serialize(asset, jsonOptions).Contains("recycledByUserId"), "Old null actor must remain absent.");
        await Call("RecycleAssetAsync", asset.Id, Context(a), store, new ConfigurationBuilder().Build(), new Changes());
        Require(asset.RecycledByUserId == a.Id && await Count(a, true) == 1 && await Count(b, true) == 0 && await Count(a, false) == 1,
            "Personal bin must belong to the deleting user; global admin bin remains complete.");
        asset.RecycledByUserId = null;
        Require(ApiCommon.RecycleOwner(state, asset) == a.Id && await Count(a, true) == 1, "Current-cycle audit must resolve old records.");
        var auditTime = state.AuditLog[^1].OccurredAt;
        asset.RecycledAt = auditTime.AddSeconds(1);
        Require(ApiCommon.RecycleOwner(state, asset) is null && await Count(b, true) == 0 && await Count(a, false) == 1,
            "Old-cycle or missing audit must not be guessed as uploader ownership.");
        asset.RecycledAt = auditTime; asset.RecycledByUserId = a.Id;
        try { await Call("RestoreMyRecycleBinAssetAsync", asset.Id, Context(b), store, new Changes()); throw new Exception("Uploader incorrectly restored another user's bin entry."); }
        catch (ApiException exception) when (exception.StatusCode == 404) { }
        await Call("RestoreMyRecycleBinAssetAsync", asset.Id, Context(a), store, new Changes());
        Require(asset.State == AssetState.Active && asset.RecycledByUserId is null && asset.RecycledAt is null, "Actor restore failed.");
        Require(identity == (asset.UploadedByUserId, asset.CurrentVersionId, asset.ObjectKey, asset.FolderId, asset.Version) && asset.Tags.SetEquals(["tag"]),
            "Original identity, version, folder, tags or COS references changed.");
        a.IsAdmin = false; a.Permissions.Clear();
        try { await Count(a, true); throw new Exception("Missing permissions were accepted."); }
        catch (ApiException exception) when (exception.StatusCode == 403) { }
        var report = new { status = "PASS_RECYCLE_ACTOR", deleteOtherUpload = true, personalRestore = true,
            historicalAuditRecovery = true, unknownActorNotGuessed = true, uploaderAndObjectReferencesUnchanged = true,
            permissionChecksRetained = true, nullFieldNotMaterialized = true, productionChanges = false };
        Directory.CreateDirectory(output);
        await using var file = new FileStream(Path.Combine(output, "RECYCLE_ACTOR_RESULT.json"), FileMode.CreateNew);
        await JsonSerializer.SerializeAsync(file, report, new JsonSerializerOptions { WriteIndented = true });
        Console.WriteLine(JsonSerializer.Serialize(report)); return 0;
    }
    private static void Require(bool ok, string reason) { if (!ok) throw new InvalidOperationException(reason); }
    private sealed class Store(AppState state) : IAppDataStore
    {
        public string StorageKind => "in-memory-test-only";
        public Task InitializeAsync(CancellationToken token = default) => Task.CompletedTask;
        public Task<T> ReadAsync<T>(Func<AppState, T> read, CancellationToken token = default) => Task.FromResult(read(state));
        public Task<T> UpdateAsync<T>(Func<AppState, T> update, CancellationToken token = default) => Task.FromResult(update(state));
    }
    private sealed class Changes : ILibraryChangeNotifier
    { public Task NotifyAsync(CancellationToken token, params LibraryChangeTarget[] changes) => Task.CompletedTask; }
}

