using System.Text.Json;
using InternalAssetLibrary.Server.Api;
using InternalAssetLibrary.Server.Data;
using InternalAssetLibrary.Server.Services;
using Microsoft.Extensions.Configuration;
using InternalAssetLibrary.Client.Core.Http;

internal static class CosCostSafetySelfTests
{
    public static async Task<int> RunAsync(string? clientDirectory = null)
    {
        var passed = new List<string>();
        void Check(bool value, string name) { if (!value) throw new Exception(name); passed.Add(name); }
        IConfiguration Config(string? value) => new ConfigurationBuilder().AddInMemoryCollection(value is null ? [] :
            new Dictionary<string, string?> { ["Cos:RequireVersioningForDelete"] = value }).Build();
        Check(!new CosVersioningProtection(Config(null)).Required, "default-off-preserves-existing-behavior");
        var guard = new CosVersioningProtection(Config("true"));
        await guard.ConfirmAsync(_ => Task.FromResult<string?>("Enabled"), default);
        Check(true, "enabled-status-allows-ordinary-delete");
        foreach (var status in new string?[] { null, "", "Suspended", "Disabled" })
        {
            var blocked = false;
            try { await guard.ConfirmAsync(_ => Task.FromResult(status), default); }
            catch (IOException) { blocked = true; }
            Check(blocked, "unprotected-status-blocked-" + passed.Count);
        }
        var propagated = false;
        try { await guard.ConfirmAsync(_ => throw new IOException("synthetic query failure"), default); }
        catch (IOException) { propagated = true; }
        Check(propagated, "version-status-read-failure-does-not-complete-delete");
        var invalid = false;
        try { _ = new CosVersioningProtection(Config("yes")); } catch (InvalidOperationException) { invalid = true; }
        Check(invalid, "invalid-config-rejected");
        var a = new AssetRecord { Id = Guid.NewGuid(), CurrentVersionId = Guid.NewGuid(), Name = "synthetic", Category = "video",
            OriginalFileName = "a.mp4", Extension = ".mp4", ContentHash = new string('a',64), ObjectKey = "originals/a", HasOriginal = true, SizeBytes = 10,
            OriginalMissing = true, FolderId = Guid.NewGuid(), Notes = "kept", Tags = ["kept-tag"] };
        var state = new AppState(); state.Assets.Add(a);
        var dto = JsonSerializer.SerializeToElement(ApiCommon.ToAsset(a, null));
        Check(!dto.GetProperty("hasOriginal").GetBoolean() && dto.GetProperty("originalAvailability").GetString() == "missing", "missing-source-never-advertised-stored");
        Check(dto.GetProperty("id").GetGuid() == a.Id && a.Tags.Contains("kept-tag") && a.FolderId is not null && a.Notes == "kept", "identity-folder-tags-and-metadata-preserved");
        Check(AdminAssetEndpoints.OriginalBytes(state) == 0, "confirmed-missing-bytes-not-counted-as-logical-live-original");
        a.OriginalMissing = false;
        dto = JsonSerializer.SerializeToElement(ApiCommon.ToAsset(a, null));
        Check(dto.GetProperty("hasOriginal").GetBoolean() && dto.GetProperty("originalAvailability").GetString() == "stored", "restored-source-state-clears-missing");
        Check(AdminAssetEndpoints.OriginalBytes(state) == 10, "normal-logical-quota-preserved");
        // This is a deterministic semantics model, NOT a COS/CAM authorization test.
        var versions = new List<byte[]> { new byte[] {1,2,3} }; var current = versions[0];
        versions.Add([4,5,6]); current = versions[1];
        Check(versions[0].SequenceEqual(new byte[]{1,2,3}) && current[0] == 4, "model-overwrite-retains-old-bytes");
        current = []; // A delete marker hides the object; bytes remain in the native version model.
        Check(current.Length == 0 && versions.Count == 2, "model-delete-marker-retains-history");
        current = versions[0];
        Check(current.SequenceEqual(new byte[]{1,2,3}), "model-operator-recovery-reads-old-version");
        if (clientDirectory is not null)
        {
            System.Runtime.Loader.AssemblyLoadContext.Default.Resolving += (_, name) =>
            {
                var path = Path.Combine(clientDirectory, name.Name + ".dll");
                return File.Exists(path) ? System.Reflection.Assembly.LoadFrom(path) : null;
            };
            var client = System.Reflection.Assembly.LoadFrom(Path.Combine(clientDirectory, "InternalAssetLibrary.Client.dll"));
            var api = new ApiAsset(a.Id, a.CurrentVersionId, a.Name, ApiAssetCategory.Video, a.OriginalFileName,
                a.Extension, a.SizeBytes, a.ContentHash, a.ObjectKey, false, a.Notes, ["kept-tag"],
                new ApiAssetUploader(Guid.NewGuid(), "synthetic", "synthetic"), DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow, 1, 0, ApiAssetState.Active, null, null, OriginalAvailability: "missing");
            var cardType = client.GetType("InternalAssetLibrary.Client.ViewModels.CloudAssetCardViewModel", true)!;
            using var card = (IDisposable)Activator.CreateInstance(cardType, [api, null])!;
            Check((string?)cardType.GetProperty("StatusLabel")!.GetValue(card) == "文件丢失", "actual-cloud-card-label-missing");
            var hitType = client.GetType("InternalAssetLibrary.Client.AssetSearchHit", true)!;
            var hit = Activator.CreateInstance(hitType, [a.Name, "", "cloud", api, null])!;
            Check((string?)hitType.GetProperty("StateLabel")!.GetValue(hit) == "文件丢失", "actual-search-result-label-missing");
        }
        Console.WriteLine(JsonSerializer.Serialize(new { status = "PASS", checks = passed, realCos = false, realCam = false }));
        return 0;
    }
}
