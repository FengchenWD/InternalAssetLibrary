using System.Diagnostics;
using System.Reflection;
using InternalAssetLibrary.Client.Core.LocalAssets;
using InternalAssetLibrary.Contracts;
using InternalAssetLibrary.Server.Data;
using InternalAssetLibrary.Server.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

internal static class Release121SelfTests
{
    public static async Task<int> RunAsync()
    {
        await FileReadFailuresPreserveIdentityAsync();
        Console.WriteLine("PASS  local read failures preserve identity and tags; deleted files disappear");
        await IdleBackfillDoesNotWriteAsync();
        Console.WriteLine("PASS  idle backfill performs no writes; queued work is acquired once");
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "JOINT_SOURCE.json")) &&
            !File.Exists(Path.Combine(root.FullName, "InternalAssetLibrary.slnx")))
            root = root.Parent;
        if (root is null || !File.Exists(Path.Combine(root.FullName, "tests", "admin-pagination.test.cjs")))
            throw new DirectoryNotFoundException("Candidate test root or its pagination test is missing; do not use an outer checkout.");
        Console.WriteLine($"SOURCE  {root.FullName}");
        var start = new ProcessStartInfo("node") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root.FullName };
        start.ArgumentList.Add("--test");
        start.ArgumentList.Add(Path.Combine(root.FullName, "tests", "admin-pagination.test.cjs"));
        using var process = Process.Start(start)!;
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new InvalidOperationException("Admin pagination tests failed.");
        return 0;
    }

    public static async Task FileReadFailuresPreserveIdentityAsync()
    {
        var directory = Directory.CreateTempSubdirectory("ial-index121-").FullName;
        try
        {
            var path = Path.Combine(directory, "clip.wav");
            await File.WriteAllTextAsync(path, "sample");
            var store = new InMemoryLocalAssetCatalogStore();
            using var normal = new LocalAssetIndexService(store);
            var original = (await normal.IndexFolderAsync(directory)).Catalog.Assets.Single();
            await normal.SetTagsAsync(original.Id, ["keep"]);
            foreach (var failure in new Exception[] { new UnauthorizedAccessException("denied"), new IOException("temporarily unavailable") })
            {
                using var failing = new LocalAssetIndexService(store, null, null, null, _ => throw failure);
                var unreadable = (await failing.IndexFolderAsync(directory)).Catalog.Assets.Single();
                Require(unreadable.Id == original.Id && unreadable.Tags.SequenceEqual(["keep"]), "Read failure discarded identity or tags.");
                Require(unreadable.Availability == LocalAssetAvailability.TemporarilyUnavailable, "Read failure was not marked unavailable.");
                var restored = (await normal.IndexFolderAsync(directory)).Catalog.Assets.Single();
                Require(restored.Id == original.Id && restored.IsAvailable, "Recovery changed identity.");
            }
            File.Delete(path);
            Require((await normal.IndexFolderAsync(directory)).Catalog.Assets.Length == 0, "Deleted file was retained.");
        }
        finally { Directory.Delete(directory, true); }
    }

    public static async Task IdleBackfillDoesNotWriteAsync()
    {
        var store = new CountingStore();
        var service = new DerivativeBackfillService(store, null!, null!,
            new ConfigurationBuilder().Build(), null!, null!, NullLogger<DerivativeBackfillService>.Instance);
        var method = typeof(DerivativeBackfillService).GetMethod("TryAcquireAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        async Task Acquire() => await (Task)method.Invoke(service, [CancellationToken.None])!;
        await Acquire();
        Require(store.Writes == 0, "Idle polling wrote the database.");
        var asset = new AssetRecord
        {
            Id = Guid.NewGuid(), CurrentVersionId = Guid.NewGuid(), Name = "clip",
            Category = "video", OriginalFileName = "clip.mp4", Extension = ".mp4",
            ContentHash = new string('A', 64), ObjectKey = "originals/clip.mp4", HasOriginal = true
        };
        asset.Derivatives.Thumbnail.State = DerivativeState.Queued;
        asset.Derivatives.Thumbnail.ServerBackfillEligible = true;
        store.State.Assets.Add(asset);
        await Acquire();
        Require(store.Writes == 1 && asset.Derivatives.Thumbnail.State == DerivativeState.Processing, "Queued work was not acquired.");
        await Acquire();
        Require(store.Writes == 1, "Already acquired work caused another write.");
    }

    private sealed class CountingStore : IAppDataStore
    {
        public AppState State { get; } = new();
        public int Writes { get; private set; }
        public string StorageKind => "test";
        public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<T> ReadAsync<T>(Func<AppState, T> read, CancellationToken cancellationToken = default) =>
            Task.FromResult(read(State));
        public Task<T> UpdateAsync<T>(Func<AppState, T> update, CancellationToken cancellationToken = default)
        { Writes++; return Task.FromResult(update(State)); }
    }

    private static void Require(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
}
