using System.Text.Json;
using System.Text.Json.Serialization;

namespace InternalAssetLibrary.Client.Core.Http;

// Preserve the existing four wire categories; reject unknown numeric enum values
// before any UI can mistake an unsupported server category for playable audio.
public sealed class ApiAssetCategoryJsonConverter : JsonConverter<ApiAssetCategory>
{
    private static readonly JsonConverter<ApiAssetCategory> Wire =
        (JsonConverter<ApiAssetCategory>)new JsonStringEnumConverter<ApiAssetCategory>()
            .CreateConverter(typeof(ApiAssetCategory), new JsonSerializerOptions());

    public override ApiAssetCategory Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
            return reader.GetString()?.ToLowerInvariant() switch
            {
                "bgm" => ApiAssetCategory.Bgm,
                "sound-effect" or "soundeffect" => ApiAssetCategory.SoundEffect,
                "image" => ApiAssetCategory.Image,
                "video" => ApiAssetCategory.Video,
                _ => throw new JsonException("Unsupported asset category; refresh or check server compatibility.")
            };
        var value = Wire.Read(ref reader, typeToConvert, options);
        return Enum.IsDefined(value) ? value : throw new JsonException("Unsupported asset category; refresh or check server compatibility.");
    }

    public override void Write(Utf8JsonWriter writer, ApiAssetCategory value, JsonSerializerOptions options)
    {
        if (!Enum.IsDefined(value)) throw new JsonException("Unsupported asset category.");
        Wire.Write(writer, value, options);
    }
}
