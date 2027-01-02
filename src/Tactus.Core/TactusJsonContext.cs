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

public sealed record OpenDataArchiveRule
{
    public long Id { get; init; }
    public RuleMatchMode MatchMode { get; init; }
    public required string ExeName { get; init; }
    public string? ExePath { get; init; }
    public string? TitleRegex { get; init; }
}

public sealed record OpenDataArchiveGame
{
    public long Id { get; init; }
    public required string DisplayName { get; init; }
    public string? Developer { get; init; }
    public GameStatus Status { get; init; }
    public double? PersonalRating { get; init; }
    public DateTimeOffset? CompletedAtUtc { get; init; }
    public long ManualOffsetSeconds { get; init; }
    public List<string> Tags { get; init; } = [];
    public string Notes { get; init; } = string.Empty;
    public bool IsHidden { get; init; }
    public bool IsTrackingPaused { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public List<OpenDataArchiveRule> Rules { get; init; } = [];
}

public sealed record OpenDataArchiveSession
{
    public long Id { get; init; }
    public long GameId { get; init; }
    public required string GameName { get; init; }
    public DateTimeOffset StartedAtUtc { get; init; }
    public DateTimeOffset EndedAtUtc { get; init; }
    public long DurationSeconds { get; init; }
    public bool IsOpen { get; init; }
    public SessionEndReason? EndReason { get; init; }
    public string? Note { get; init; }
}

public sealed record OpenDataArchiveTierEntry
{
    public long GameId { get; init; }
    public required string GameName { get; init; }
    public required string TierKey { get; init; }
    public int SortOrder { get; init; }
}

public sealed record OpenDataArchiveTierList
{
    public long Id { get; init; }
    public required string Name { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; init; }
    public List<TierDefinition> Tiers { get; init; } = [];
    public List<OpenDataArchiveTierEntry> Entries { get; init; } = [];
}

public sealed record OpenDataArchivePayload
{
    public DateTimeOffset ExportedAtUtc { get; init; }
    public required string AppVersion { get; init; }
    public int SchemaVersion { get; init; }
    public List<OpenDataArchiveGame> Games { get; init; } = [];
    public List<OpenDataArchiveSession> Sessions { get; init; } = [];
    public List<OpenDataArchiveTierList> TierLists { get; init; } = [];
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(TactusBackupPayload))]
[JsonSerializable(typeof(CompleteBackupManifest))]
[JsonSerializable(typeof(GogGameManifest))]
[JsonSerializable(typeof(OpenDataArchivePayload))]
[JsonSerializable(typeof(AutoBackupConfig))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(List<TierDefinition>))]
internal partial class TactusJsonContext : JsonSerializerContext
{
}
