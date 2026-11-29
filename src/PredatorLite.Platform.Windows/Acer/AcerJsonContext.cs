using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace PredatorLite.Platform.Windows.Acer;

internal sealed record AcerMonitorRequest(string Function);

internal sealed record AcerFunctionRequest(string Function);

internal sealed record AcerParameterRequest(string Function, JsonNode Parameter);

internal sealed record AcerLightingDeviceParameter(
    [property: JsonPropertyName("device")] int Device);

internal sealed record AcerLightingDeviceRequest(
    string Function,
    AcerLightingDeviceParameter Parameter);

internal sealed record AcerChallengeRequest(string Function, string Nonce, string Token);

internal sealed record AcerJwtHeader(
    [property: JsonPropertyName("alg")] string Algorithm,
    [property: JsonPropertyName("typ")] string Type);

internal sealed record AcerJwtPayload(
    [property: JsonPropertyName("iat")] long IssuedAt,
    [property: JsonPropertyName("exp")] long ExpiresAt,
    [property: JsonPropertyName("nonce")] string Nonce);

[JsonSourceGenerationOptions]
[JsonSerializable(typeof(AcerMonitorRequest))]
[JsonSerializable(typeof(AcerFunctionRequest))]
[JsonSerializable(typeof(AcerParameterRequest))]
[JsonSerializable(typeof(AcerLightingDeviceRequest))]
[JsonSerializable(typeof(AcerChallengeRequest))]
[JsonSerializable(typeof(AcerJwtHeader))]
[JsonSerializable(typeof(AcerJwtPayload))]
internal sealed partial class AcerJsonContext : JsonSerializerContext
{
    public static AcerJsonContext Relaxed { get; } = new(
        new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
}
