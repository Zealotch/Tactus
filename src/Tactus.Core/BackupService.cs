using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Tactus.Core;

public sealed class BackupService
{
    private readonly TactusDb _db;
    private readonly ISystemClock _systemClock;

    public BackupService(TactusDb db, ISystemClock? systemClock = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _systemClock = systemClock ?? new SystemClock();
    }

    public void Export(string targetFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetFilePath);

        var fullTargetPath = Path.GetFullPath(targetFilePath);
        var parentDir = Path.GetDirectoryName(fullTargetPath);
        if (!string.IsNullOrEmpty(parentDir))
            Directory.CreateDirectory(parentDir);

        TactusBackupPayload payload;
        using (var conn = _db.OpenConnection())
        using (var tx = conn.BeginTransaction(deferred: true))
        {
            var games = TactusDb.GetAllGames(conn, tx, includeHidden: true);
            var gameRules = TactusDb.GetAllRules(conn, tx);
            var sessions = TactusDb.GetAllSessions(conn, tx);
            var globalPaused = TactusDb.IsGlobalTrackingPaused(conn, tx);
            payload = new TactusBackupPayload
            {
                SchemaVersion = TactusDb.CurrentSchemaVersion,
                ExportedAtUtc = _systemClock.UtcNow.ToUniversalTime(),
                GlobalTrackingPaused = globalPaused,
                Games = games,
                GameRules = gameRules,
                Sessions = sessions
            };
            tx.Commit();
        }

        var tempFilePath = $"{fullTargetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var fs = new FileStream(tempFilePath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                using (var writer = new Utf8JsonWriter(fs, new JsonWriterOptions { Indented = true }))
                {
                    JsonSerializer.Serialize(writer, payload, TactusJsonContext.Default.TactusBackupPayload);
                    writer.Flush();
                }

                fs.Flush(flushToDisk: true);
            }

            if (File.Exists(fullTargetPath))
            {
                File.Replace(tempFilePath, fullTargetPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(tempFilePath, fullTargetPath);
            }
        }
        catch
        {
            TryDeleteTempFile(tempFilePath);
            throw;
        }
    }

    public void Import(string sourceFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFilePath);
        var fullSourcePath = Path.GetFullPath(sourceFilePath);
        if (!File.Exists(fullSourcePath))
            throw new FileNotFoundException("Backup file not found.", fullSourcePath);

        var bytes = File.ReadAllBytes(fullSourcePath);
        var payload = JsonSerializer.Deserialize(bytes, TactusJsonContext.Default.TactusBackupPayload)
            ?? throw new InvalidDataException("Backup payload is null.");

        ValidatePayload(payload);

        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);

        try
        {
            using (var clearCmd = conn.CreateCommand())
            {
                clearCmd.Transaction = tx;
                clearCmd.CommandText = """
                    DELETE FROM Sessions;
                    DELETE FROM GameRules;
                    DELETE FROM Games;
                    DELETE FROM sqlite_sequence WHERE name IN ('Games', 'GameRules', 'Sessions');
                    """;
                clearCmd.ExecuteNonQuery();
            }

            var gameIdsWithImportedRules = new HashSet<long>();
            var gameDefaults = new Dictionary<long, (string? ExePath, string ExeName, string? TitleRegex, RuleMatchMode MatchMode)>();

            foreach (var game in payload.Games)
            {
                var (normalizedPath, normalizedExeName, titleRegex, matchMode) = TactusDb.ValidateAndNormalizeRule(
                    game.ExePath,
                    game.ExeName,
                    game.TitleRegex,
                    game.MatchMode);
                var iconCachePath = PathNormalizer.ValidateIconCachePath(game.IconCachePath);
                var createdAt = game.CreatedAtUtc.ToUniversalTime();
                var completedAt = game.CompletedAtUtc?.ToUniversalTime();

                using var insertGame = conn.CreateCommand();
                insertGame.Transaction = tx;
                insertGame.CommandText = """
                    INSERT INTO Games (
                        Id, DisplayName, ExePath, ExeName, TitleRegex, Developer,
                        ManualOffsetSeconds, Status, TagsCsv, Notes, IconCachePath, IsHidden, CreatedAtUtc,
                        InstallSizeBytes, InstallSizeUpdatedAtUtc, IsTrackingPaused, MatchMode, CompletedAtUtc
                    )
                    VALUES (
                        @id, @displayName, @exePath, @exeName, @titleRegex, @developer,
                        @manualOffset, @status, @tagsCsv, @notes, @iconCachePath, @isHidden, @createdAt,
                        @installSizeBytes, @installSizeUpdatedAt, @isTrackingPaused, @matchMode, @completedAt
                    );
                    """;
                insertGame.Parameters.AddWithValue("@id", game.Id);
                TactusDb.BindGameParameters(insertGame, game, normalizedPath, normalizedExeName, titleRegex, matchMode, iconCachePath, createdAt, completedAt);
                insertGame.ExecuteNonQuery();

                gameDefaults[game.Id] = (normalizedPath, normalizedExeName, titleRegex, matchMode);
            }

            if (payload.GameRules is { Count: > 0 })
            {
                foreach (var rule in payload.GameRules)
                {
                    var (normalizedPath, normalizedExeName, normalizedRegex, matchMode) = TactusDb.ValidateAndNormalizeRule(
                        rule.ExePath,
                        rule.ExeName,
                        rule.TitleRegex,
                        rule.MatchMode);

                    using var insertRule = conn.CreateCommand();
                    insertRule.Transaction = tx;
                    insertRule.CommandText = """
                        INSERT INTO GameRules (Id, GameId, ExePath, ExeName, TitleRegex, MatchMode)
                        VALUES (@id, @gameId, @exePath, @exeName, @titleRegex, @matchMode);
                        """;
                    insertRule.Parameters.AddWithValue("@id", rule.Id);
                    insertRule.Parameters.AddWithValue("@gameId", rule.GameId);
                    insertRule.Parameters.AddWithValue("@exePath", (object?)normalizedPath ?? DBNull.Value);
                    insertRule.Parameters.AddWithValue("@exeName", normalizedExeName);
                    insertRule.Parameters.AddWithValue("@titleRegex", (object?)normalizedRegex ?? DBNull.Value);
                    insertRule.Parameters.AddWithValue("@matchMode", matchMode.ToDbString());
                    insertRule.ExecuteNonQuery();

                    gameIdsWithImportedRules.Add(rule.GameId);
                }
            }

            foreach (var (gameId, def) in gameDefaults)
            {
                if (gameIdsWithImportedRules.Contains(gameId))
                {
                    TactusDb.SyncPrimaryRuleToGame(conn, tx, gameId);
                    continue;
                }

                using var insertFallbackRule = conn.CreateCommand();
                insertFallbackRule.Transaction = tx;
                insertFallbackRule.CommandText = """
                    INSERT INTO GameRules (GameId, ExePath, ExeName, TitleRegex, MatchMode)
                    VALUES (@gameId, @exePath, @exeName, @titleRegex, @matchMode);
                    """;
                insertFallbackRule.Parameters.AddWithValue("@gameId", gameId);
                insertFallbackRule.Parameters.AddWithValue("@exePath", (object?)def.ExePath ?? DBNull.Value);
                insertFallbackRule.Parameters.AddWithValue("@exeName", def.ExeName);
                insertFallbackRule.Parameters.AddWithValue("@titleRegex", (object?)def.TitleRegex ?? DBNull.Value);
                insertFallbackRule.Parameters.AddWithValue("@matchMode", def.MatchMode.ToDbString());
                insertFallbackRule.ExecuteNonQuery();
            }

            foreach (var session in payload.Sessions)
            {
                var normalizedEndReason = session.IsOpen
                    ? session.EndReason ?? SessionEndReason.CrashRecovery
                    : session.EndReason;
                var normalizedNote = TactusDb.NormalizeSessionNote(session.Note);

                using var insertSession = conn.CreateCommand();
                insertSession.Transaction = tx;
                insertSession.CommandText = """
                    INSERT INTO Sessions (
                        Id, GameId, StartedAtUtc, EndedAtUtc, DurationSeconds, IsOpen, EndReason, Note
                    )
                    VALUES (
                        @id, @gameId, @startedAt, @endedAt, @duration, @isOpen, @endReason, @note
                    );
                    """;
                insertSession.Parameters.AddWithValue("@id", session.Id);
                insertSession.Parameters.AddWithValue("@gameId", session.GameId);
                insertSession.Parameters.AddWithValue("@startedAt", TactusDb.FormatUtc(session.StartedAtUtc));
                insertSession.Parameters.AddWithValue("@endedAt", TactusDb.FormatUtc(session.EndedAtUtc));
                insertSession.Parameters.AddWithValue("@duration", session.DurationSeconds);
                insertSession.Parameters.AddWithValue("@isOpen", 0L);
                insertSession.Parameters.AddWithValue("@endReason", (object?)normalizedEndReason?.ToDbString() ?? DBNull.Value);
                insertSession.Parameters.AddWithValue("@note", (object?)normalizedNote ?? DBNull.Value);
                insertSession.ExecuteNonQuery();
            }

            TactusDb.SetGlobalTrackingPaused(conn, tx, payload.GlobalTrackingPaused ?? false, _systemClock.UtcNow);

            using (var fkCheck = conn.CreateCommand())
            {
                fkCheck.Transaction = tx;
                fkCheck.CommandText = "PRAGMA foreign_key_check;";
                using var reader = fkCheck.ExecuteReader();
                if (reader.Read())
                    throw new InvalidDataException("Foreign key integrity check failed during backup import.");
            }

            tx.Commit();
        }
        catch (SqliteException ex)
        {
            tx.Rollback();
            throw new InvalidDataException("Database constraint violation during backup import.", ex);
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }

    private static void ValidatePayload(TactusBackupPayload payload)
    {
        if (payload.SchemaVersion < 1 || payload.SchemaVersion > TactusDb.CurrentSchemaVersion)
            throw new InvalidDataException($"Unsupported backup schema version {payload.SchemaVersion}.");

        if (payload.Games is null || payload.Sessions is null)
            throw new InvalidDataException("Backup collections cannot be null.");

        foreach (var game in payload.Games)
        {
            if (game.Id <= 0)
                throw new InvalidDataException($"Invalid game ID {game.Id}.");
            if (string.IsNullOrWhiteSpace(game.DisplayName))
                throw new InvalidDataException($"Game {game.Id} has empty DisplayName.");
            if (game.MatchMode == RuleMatchMode.Folder)
            {
                if (string.IsNullOrWhiteSpace(game.ExePath))
                    throw new InvalidDataException($"Game {game.Id} folder rule requires ExePath.");
            }
            else
            {
                if (string.IsNullOrWhiteSpace(game.ExeName))
                    throw new InvalidDataException($"Game {game.Id} has empty ExeName.");
                if (string.IsNullOrWhiteSpace(game.ExePath) && string.IsNullOrWhiteSpace(game.TitleRegex))
                    throw new InvalidDataException($"Game {game.Id} must specify either ExePath or TitleRegex.");
            }
            if (game.ManualOffsetSeconds < 0)
                throw new InvalidDataException($"Game {game.Id} has negative ManualOffsetSeconds.");
            if (game.InstallSizeBytes is < 0)
                throw new InvalidDataException($"Game {game.Id} has negative InstallSizeBytes.");

            if (!string.IsNullOrWhiteSpace(game.TitleRegex))
            {
                try
                {
                    RegexValidator.Validate(game.TitleRegex);
                }
                catch (ArgumentException ex)
                {
                    throw new InvalidDataException($"Game {game.Id} has invalid TitleRegex.", ex);
                }
            }

            if (game.IconCachePath is not null)
            {
                try
                {
                    _ = PathNormalizer.ValidateIconCachePath(game.IconCachePath);
                }
                catch (ArgumentException ex)
                {
                    throw new InvalidDataException($"Game {game.Id} has invalid IconCachePath.", ex);
                }
            }

            _ = game.Status.ToDbString();
            _ = game.MatchMode.ToDbString();
        }

        if (payload.GameRules is not null)
        {
            foreach (var rule in payload.GameRules)
            {
                if (rule.Id <= 0)
                    throw new InvalidDataException($"Invalid rule ID {rule.Id}.");
                if (rule.GameId <= 0)
                    throw new InvalidDataException($"Rule {rule.Id} has invalid GameId {rule.GameId}.");
                _ = rule.MatchMode.ToDbString();
                if (rule.MatchMode == RuleMatchMode.Folder)
                {
                    if (string.IsNullOrWhiteSpace(rule.ExePath))
                        throw new InvalidDataException($"Rule {rule.Id} folder rule requires ExePath.");
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(rule.ExeName))
                        throw new InvalidDataException($"Rule {rule.Id} has empty ExeName.");
                    if (string.IsNullOrWhiteSpace(rule.ExePath) && string.IsNullOrWhiteSpace(rule.TitleRegex))
                        throw new InvalidDataException($"Rule {rule.Id} must specify either ExePath or TitleRegex.");
                    if (!string.IsNullOrWhiteSpace(rule.TitleRegex))
                    {
                        try
                        {
                            RegexValidator.Validate(rule.TitleRegex);
                        }
                        catch (ArgumentException ex)
                        {
                            throw new InvalidDataException($"Rule {rule.Id} has invalid TitleRegex.", ex);
                        }
                    }
                }
            }
        }

        foreach (var session in payload.Sessions)
        {
            if (session.Id <= 0)
                throw new InvalidDataException($"Invalid session ID {session.Id}.");
            if (session.DurationSeconds < 0)
                throw new InvalidDataException($"Session {session.Id} has negative duration.");
            if (session.EndReason.HasValue)
                _ = session.EndReason.Value.ToDbString();

            try
            {
                _ = TactusDb.NormalizeSessionNote(session.Note);
            }
            catch (ArgumentException ex)
            {
                throw new InvalidDataException($"Session {session.Id} has invalid Note.", ex);
            }
        }
    }

    private static void TryDeleteTempFile(string tempFilePath)
    {
        try
        {
            if (File.Exists(tempFilePath))
                File.Delete(tempFilePath);
        }
        catch
        {
        }
    }
}
