using System.Text.Json;
using System.Text.Json.Serialization;
namespace InternalAssetLibrary.Client.Core.Settings;
public sealed record ShortcutBinding(string Gesture,bool Enabled=true);
[JsonConverter(typeof(ApplicationShortcutSettingsConverter))]
public sealed record ApplicationShortcutSettings
{
    public Dictionary<string,ShortcutBinding> Bindings {get;init;}=new(StringComparer.Ordinal);
    public bool UpdatedGlobalDefaults { get; init; } = true;
    public bool GlobalSearchCloudByDefault {get;init;}
    [JsonIgnore] public bool WasRecovered {get;init;}
}
public sealed class ApplicationShortcutSettingsConverter : JsonConverter<ApplicationShortcutSettings>
{
    public override ApplicationShortcutSettings Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)
    {
        using var document=JsonDocument.ParseValue(ref reader);
        try
        {
            var element=document.RootElement.GetProperty("bindings");
            var bindings=element.Deserialize<Dictionary<string,ShortcutBinding>>(options);
            var hasSource=document.RootElement.TryGetProperty("globalSearchCloudByDefault",out var source);
            var validSource=!hasSource || source.ValueKind is JsonValueKind.True or JsonValueKind.False;
            var updated = document.RootElement.TryGetProperty("updatedGlobalDefaults", out var marker)
                && marker.ValueKind == JsonValueKind.True;
            return bindings is null?new(){WasRecovered=true}:new(){Bindings=bindings,UpdatedGlobalDefaults=updated,GlobalSearchCloudByDefault=validSource&&hasSource&&source.GetBoolean(),WasRecovered=!validSource};
        }
        catch(Exception error) when(error is JsonException or InvalidOperationException or KeyNotFoundException)
        { return new(){WasRecovered=true}; }
    }
    public override void Write(Utf8JsonWriter writer,ApplicationShortcutSettings value,JsonSerializerOptions options)
    {
        writer.WriteStartObject();writer.WritePropertyName("bindings");JsonSerializer.Serialize(writer,value.Bindings,options);writer.WriteBoolean("globalSearchCloudByDefault",value.GlobalSearchCloudByDefault);
        writer.WriteBoolean("updatedGlobalDefaults", value.UpdatedGlobalDefaults);
        writer.WriteEndObject();
    }
}
