using System.Reflection;
using System.Text.Json;
using InternalAssetLibrary.Server.Api;
using InternalAssetLibrary.Server.Data;
using InternalAssetLibrary.Server.Security;
using Microsoft.AspNetCore.Http;

internal static class AudioCategoryQuerySelfTests
{
    public static async Task<int> RunAsync(string output)
    {
        var state = new AppState();
        var user = new UserRecord { Id = Guid.NewGuid(), Username = "fixture", NormalizedUsername = "FIXTURE",
            PasswordHash = "not-used", IsEnabled = true, IsAdmin = true };
        state.Users.Add(user);
        foreach (var category in new[] { "bgm", "sound-effect", "image" })
            state.Assets.Add(new AssetRecord { Id = Guid.NewGuid(), CurrentVersionId = Guid.NewGuid(),
                Name = category, Category = category, OriginalFileName = category + ".fixture",
                Extension = ".fixture", ContentHash = "fixture", ObjectKey = "fixture/" + category,
                UploadedByUserId = user.Id, UploadedByUsername = user.Username });
        var before = JsonSerializer.Serialize(state);
        var store = new ReadOnlyStore(state);
        async Task<PageResult<object>> Query(string category, bool administrator = true)
        {
            var context = new DefaultHttpContext();
            context.Items[BearerSessionMiddleware.IdentityKey] = new RequestIdentity(user.Id,
                Guid.NewGuid(), user.Username, administrator, user.Permissions);
            context.Request.QueryString = QueryString.Create(new Dictionary<string, string?>
                { ["category"] = category, ["pageSize"] = "100" });
            var method = typeof(AdminAssetEndpoints).GetMethod("ListAssetsAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
            var result = await (Task<IResult>)method.Invoke(null, [context, store])!;
            return (PageResult<object>)((IValueHttpResult)result).Value!;
        }
        var audio = await Query("audio");
        Require(audio.Total == 2 && audio.Items.Count == 2, "Audio alias must include both legacy categories.");
        Require((await Query("bgm")).Total == 1 && (await Query("sound-effect")).Total == 1,
            "Legacy category queries changed.");
        Require(JsonSerializer.Serialize(state) == before, "A read query mutated stored state.");
        user.IsAdmin = false;
        user.Permissions = ["assets.browse", "assets.category.bgm"];
        Require((await Query("audio", false)).Total == 1, "Audio grouping broadened category permission.");
        var report = new { status = "PASS_AUDIO_CATEGORY_READ_ALIAS", bothLegacyCategories = true,
            legacyQueriesUnchanged = true, existingPermissionsRetained = true, storedCategoriesNotRewritten = true,
            networkRequests = 0, productionChanges = false };
        Directory.CreateDirectory(output);
        await using var file = new FileStream(Path.Combine(output, "AUDIO_CATEGORY_RESULT.json"), FileMode.CreateNew);
        await JsonSerializer.SerializeAsync(file, report, new JsonSerializerOptions { WriteIndented = true });
        Console.WriteLine(JsonSerializer.Serialize(report));
        return 0;
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private sealed class ReadOnlyStore(AppState state) : IAppDataStore
    {
        public string StorageKind => "in-memory-test-only";
        public Task InitializeAsync(CancellationToken token = default) => Task.CompletedTask;
        public Task<T> ReadAsync<T>(Func<AppState, T> read, CancellationToken token = default) => Task.FromResult(read(state));
        public Task<T> UpdateAsync<T>(Func<AppState, T> update, CancellationToken token = default) =>
            throw new InvalidOperationException("A category filter must not write business state.");
    }
}
