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

public sealed record CompleteBackupManifest
{
    public int FormatVersion { get; init; } = 1;
    public required string AppVersion { get; init; }
    public int SchemaVersion { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public int IconCount { get; init; }
}

public sealed record CompleteBackupRestoreResult
{
    public int GamesCount { get; init; }
    public int SessionsCount { get; init; }
    public int RestoredIconCount { get; init; }
    public bool RestoredUiState { get; init; }
    public string? SafetyBackupPath { get; init; }
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(TactusBackupPayload))]
[JsonSerializable(typeof(CompleteBackupManifest))]
[JsonSerializable(typeof(GogGameManifest))]
[JsonSerializable(typeof(List<string>))]
internal partial class TactusJsonContext : JsonSerializerContext
{
}
