using System.Text.Json;

namespace InternalAssetLibrary.Updater;

internal sealed record UpdateJournal(Guid TransactionId, string Phase, int? ClientPid = null,
    DateTimeOffset? ClientStartedUtc = null, int? InstallerPid = null, DateTimeOffset? InstallerStartedUtc = null)
{
    internal static async Task<UpdateJournal?> ReadAsync(string path, CancellationToken token)
    {
        if (!File.Exists(path)) return null;
        return JsonSerializer.Deserialize<UpdateJournal>(await File.ReadAllTextAsync(path, token))
            ?? throw new InvalidDataException("Update journal is empty; preserve it for recovery.");
    }

    internal async Task SaveAsync(string path, CancellationToken token)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                         4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
        {
            await JsonSerializer.SerializeAsync(stream, this, cancellationToken: token);
            await stream.FlushAsync(token);
            stream.Flush(true);
        }
        File.Move(temporary, path, true);
    }
}
