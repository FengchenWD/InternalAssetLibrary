using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace InternalAssetLibrary.Client.Core.Settings;

public interface IClientSettingsStore
{
    Task<ClientSettings> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(ClientSettings settings, CancellationToken cancellationToken = default);
}

public sealed class JsonClientSettingsStore : IClientSettingsStore, IDisposable
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _filePath;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public JsonClientSettingsStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = Path.GetFullPath(filePath);
    }

    public async Task<ClientSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_filePath))
            {
                return new ClientSettings();
            }

            var json = await File.ReadAllTextAsync(_filePath, cancellationToken).ConfigureAwait(false);
            var document = JsonNode.Parse(json, new JsonNodeOptions { PropertyNameCaseInsensitive = true }) as JsonObject
                ?? throw new JsonException("Invalid client settings.");
            var explicitlyStoresAccentPreference = document.ContainsKey("followSystemAccent");
            // Remove legacy values (including Compact) before the strict enum converter sees them.
            var migrate = document["v3LayoutInitialized"]?.GetValueKind() != JsonValueKind.True;
            if (migrate)
            {
                document["localAssetDisplayMode"] = nameof(AssetDisplayMode.List);
                document["cloudAssetDisplayMode"] = nameof(AssetDisplayMode.List);
                document["v3LayoutInitialized"] = true;
            }
            var settings = document.Deserialize<ClientSettings>(SerializerOptions)
                           ?? throw new InvalidDataException("The client settings file is empty.");
            if (!explicitlyStoresAccentPreference)
            {
                settings = settings with
                {
                    FollowSystemAccent = settings.DarkColors == DefaultColorPalettes.Dark &&
                                         settings.LightColors == DefaultColorPalettes.Light
                };
            }

            var normalized = settings.ValidateAndNormalize();
            if (migrate && normalized.Shortcuts?.WasRecovered != true)
            {
                // Keep unrelated fields intact. On read-only profiles retry at the next successful save.
                try { await WriteLockedAsync(document, cancellationToken).ConfigureAwait(false); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return normalized;
        }
        catch (JsonException)
        {
            // Preserve corrupt bytes until an explicit settings save; startup uses safe local defaults.
            return new ClientSettings { Shortcuts = new ApplicationShortcutSettings { WasRecovered = true } };
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(ClientSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var normalized = settings.ValidateAndNormalize();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await WriteLockedAsync(normalized, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task WriteLockedAsync<T>(T normalized, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporaryPath = _filePath + ".tmp";
        await using (var stream = new FileStream(
            temporaryPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            16 * 1024,
            FileOptions.Asynchronous))
        {
            await JsonSerializer.SerializeAsync(
                stream,
                normalized,
                SerializerOptions,
                cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        File.Move(temporaryPath, _filePath, true);
    }

    public void Dispose() => _gate.Dispose();
}
