using System.Text.Json.Serialization;

namespace Tactus.Core;

public sealed record TactusBackupPayload
{
    public int SchemaVersion { get; init; }
    public DateTimeOffset ExportedAtUtc { get; init; }
    public bool? GlobalTrackingPaused { get; init; }
    public List<Game> Games { get; init; } = [];
    public List<GameRule>? GameRules { get; init; }
    public List<Session> Sessions { get; init; } = [];
}

internal sealed class GogGameManifest
{
    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("developer")]
    public string? Developer { get; init; }
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(TactusBackupPayload))]
[JsonSerializable(typeof(GogGameManifest))]
internal partial class TactusJsonContext : JsonSerializerContext
{
}
