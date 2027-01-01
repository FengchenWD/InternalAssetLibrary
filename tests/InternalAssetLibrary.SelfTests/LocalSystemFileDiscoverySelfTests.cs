using System.Text.Json;
using InternalAssetLibrary.Client.Core.LocalAssets;
using InternalAssetLibrary.Client.Core.Playback;

internal static class LocalSystemFileDiscoverySelfTests
{
    public static async Task<int> RunAsync(string outputDirectory, string? ownerFolder = null)
    {
        var output = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(output);
        var fixture = Path.Combine(output, "fixture");
        if (Directory.Exists(fixture)) throw new IOException("Test fixture already exists; do not overwrite.");
        Directory.CreateDirectory(fixture);
        var song = Path.Combine(fixture, "song.mp3");
        var hidden = Path.Combine(fixture, "hidden-user.wav");
        var ordinaryCover = Path.Combine(fixture, "AlbumArt_{11111111-1111-1111-1111-111111111111}_Large.jpg");
        var systemCover = Path.Combine(fixture, "AlbumArt_{22222222-2222-2222-2222-222222222222}_Small.jpg");
        var systemFolderCover = Path.Combine(fixture, "Folder.jpg");
        var systemAudio = Path.Combine(fixture, "system-cache.mp3");
        var systemDirectory = Path.Combine(fixture, "SystemCache");
        var hiddenDirectory = Path.Combine(fixture, "HiddenMusic");
        Directory.CreateDirectory(systemDirectory);
        Directory.CreateDirectory(hiddenDirectory);
        foreach (var path in new[] { song, hidden, ordinaryCover, systemCover, systemFolderCover, systemAudio,
                     Path.Combine(systemDirectory, "cached.mp3"), Path.Combine(hiddenDirectory, "voice.wav") })
            await File.WriteAllTextAsync(path, "fixture");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        File.SetAttributes(hiddenDirectory, FileAttributes.Hidden);
        File.SetAttributes(systemDirectory, FileAttributes.Hidden | FileAttributes.System);

        var store = new InMemoryLocalAssetCatalogStore();
        using var index = new LocalAssetIndexService(store);
        var first = await index.IndexFolderAsync(fixture, false);
        var original = first.Catalog.Assets.Single(a => a.FullPath == song);
        await index.SetTagsAsync(original.Id, ["keep"]);
        // Simulate entries made by the old scanner before these attributes were honored.
        Require(first.Catalog.Assets.Any(a => a.FullPath == systemCover), "Missing stale-entry fixture.");
        foreach (var path in new[] { systemCover, systemFolderCover, systemAudio })
            File.SetAttributes(path, FileAttributes.Hidden | FileAttributes.System);
        var refreshed = await index.IndexFolderAsync(fixture, false);
        var expected = new[] { song, hidden, ordinaryCover, Path.Combine(hiddenDirectory, "voice.wav") };
        Require(refreshed.Catalog.Assets.Select(a => a.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase)
            .SetEquals(expected), "System sidecars were kept or ordinary hidden media were lost.");
        var retained = refreshed.Catalog.Assets.Single(a => a.FullPath == song);
        Require(retained.Id == original.Id && retained.Tags.SequenceEqual(["keep"]), "Identity or tags changed.");
        Require(refreshed.Catalog.Directories.All(d => d.Name != "SystemCache"), "System directory was indexed.");
        Require(File.Exists(systemCover) && File.Exists(systemFolderCover) && File.Exists(systemAudio),
            "A source file was deleted.");

        using (var unreadable = new LocalAssetIndexService(store, null, null, null,
                   _ => throw new UnauthorizedAccessException("fixture-read-denied")))
        {
            var failure = await unreadable.IndexFolderAsync(fixture, false);
            var preserved = failure.Catalog.Assets.Single(a => a.Id == original.Id);
            Require(preserved.Tags.SequenceEqual(["keep"]) &&
                preserved.Availability == LocalAssetAvailability.TemporarilyUnavailable, "Read failure lost identity.");
            Require(failure.Catalog.Assets.Length == expected.Length, "Read fallback resurrected filtered sidecars.");
        }
        var playlist = PlaybackFolderScanner.Discover(fixture);
        Require(playlist.Contains(hidden) && playlist.Contains(song) && !playlist.Contains(systemAudio) &&
            !playlist.Any(p => p.StartsWith(systemDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)),
            "Playback directory filtering differs from indexing.");

        int? actualAudio = null;
        int? actualOther = null;
        if (ownerFolder is not null)
        {
            // Only file names, attributes and lengths. No media bodies or user's persisted index.
            using var ownerIndex = new LocalAssetIndexService(new InMemoryLocalAssetCatalogStore());
            var actual = await ownerIndex.IndexFolderAsync(ownerFolder, false);
            Require(actual.Issues.Count == 0, "Owner-folder metadata scan was incomplete.");
            Require(actual.Catalog.Assets.All(a => (File.GetAttributes(a.FullPath) & MediaFileDiscovery.ExcludedAttributes) == 0),
                "Owner-folder scan retained a system file.");
            actualAudio = actual.Catalog.Assets.Count(a => a.MediaType == LocalMediaType.Audio);
            actualOther = actual.Catalog.Assets.Length - actualAudio;
        }
        var report = new
        {
            status = "PASS_LOCAL_SYSTEM_MEDIA_FILTER", staleSystemIndexEntriesRemoved = true,
            ordinaryHiddenMediaAndExplicitCoverNamesRetained = true, idsAndTagsPreserved = true,
            unreadableIdentityPreserved = true, playlistFilter = "PASS", systemDirectoriesExcluded = true,
            sourceFilesDeleted = false, ownerAudioCount = actualAudio, ownerOtherMediaCount = actualOther,
            ownerCatalogWritten = false, networkRequests = 0
        };
        using var stream = new FileStream(Path.Combine(output, "LOCAL_RESULT.json"), FileMode.CreateNew, FileAccess.Write);
        await JsonSerializer.SerializeAsync(stream, report, new JsonSerializerOptions { WriteIndented = true });
        Console.WriteLine(JsonSerializer.Serialize(report));
        return 0;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
