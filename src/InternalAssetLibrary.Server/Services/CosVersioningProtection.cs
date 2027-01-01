namespace InternalAssetLibrary.Server.Services;

// A fail-closed deletion check, not an application-level backup engine or CAM substitute.
internal sealed class CosVersioningProtection
{
    public bool Required { get; }
    public CosVersioningProtection(IConfiguration configuration)
    {
        var raw = configuration["Cos:RequireVersioningForDelete"];
        if (raw is null) return;
        if (!bool.TryParse(raw, out var value)) throw new InvalidOperationException("Cos:RequireVersioningForDelete must be true or false.");
        Required = value;
    }

    public async Task ConfirmAsync(Func<CancellationToken, Task<string?>> getStatus, CancellationToken cancellationToken)
    {
        if (!Required) return;
        var status = await getStatus(cancellationToken);
        if (!string.Equals(status, "Enabled", StringComparison.Ordinal))
            throw new IOException("COS versioning is not Enabled; deletion was blocked before DeleteObject. Queued work must remain pending.");
    }
}
