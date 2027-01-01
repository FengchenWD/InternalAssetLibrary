using InternalAssetLibrary.Client.Core.Auth;

namespace InternalAssetLibrary.Client.Services;

// Uses the existing CurrentUser DPAPI implementation, scoped to this extracted test directory.
// Production continues to use its unchanged Windows Credential Manager store.
internal sealed class IsolatedSessionTokenStore(string root) : ISessionTokenStore
{
    private static readonly Guid SessionSlot = new("43cbab9e-6f48-4d83-a0f1-c903e7293a28");
    // Windows resolves differently-cased launch paths to the same directory. The DPAPI
    // context/file key must do the same; shell launchers may normalize the executable path.
    private readonly IsolatedPasswordStore _store = new(OperatingSystem.IsWindows()
        ? Path.GetFullPath(Path.Combine(root, "session-tokens")).ToUpperInvariant()
        : Path.GetFullPath(Path.Combine(root, "session-tokens")));
    public SessionTokenStorageScope StorageScope => SessionTokenStorageScope.OperatingSystemUserVault;

    public async ValueTask<string?> GetAsync(Uri origin, CancellationToken cancellationToken = default)
    {
        var token = await _store.GetAsync(origin, SessionSlot, cancellationToken);
        if (token is not null) return token;
        // One-time migration of the old diagnostic seed, only after encryption commits.
        var legacy = Path.Combine(root, "test-session.txt");
        if (!File.Exists(legacy)) return null;
        token = (await File.ReadAllTextAsync(legacy, cancellationToken)).Trim();
        if (token.Length == 0) return null;
        await SaveAsync(origin, token, cancellationToken);
        File.Delete(legacy);
        return token;
    }

    public ValueTask SaveAsync(Uri origin, string token, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        return _store.SaveAsync(origin, SessionSlot, token, cancellationToken);
    }

    public async ValueTask DeleteAsync(Uri origin, CancellationToken cancellationToken = default)
    {
        await _store.DeleteAsync(origin, SessionSlot, cancellationToken);
        var legacy = Path.Combine(root, "test-session.txt");
        if (File.Exists(legacy)) File.Delete(legacy);
    }
}
