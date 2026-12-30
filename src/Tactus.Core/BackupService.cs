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
            var sessions = TactusDb.GetAllSessions(conn, tx);
            payload = new TactusBackupPayload
            {
                SchemaVersion = TactusDb.CurrentSchemaVersion,
                ExportedAtUtc = _systemClock.UtcNow.ToUniversalTime(),
                Games = games,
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
                    DELETE FROM Games;
                    DELETE FROM sqlite_sequence WHERE name IN ('Games', 'Sessions');
                    """;
                clearCmd.ExecuteNonQuery();
            }

            foreach (var game in payload.Games)
            {
                var normalizedPath = PathNormalizer.NormalizeExePath(game.ExePath);
                var titleRegex = string.IsNullOrWhiteSpace(game.TitleRegex) ? null : game.TitleRegex;
                var normalizedExeName = titleRegex is null && normalizedPath is not null
                    ? PathNormalizer.NormalizeExeName(normalizedPath)
                    : PathNormalizer.NormalizeExeName(game.ExeName);
                var iconCachePath = PathNormalizer.ValidateIconCachePath(game.IconCachePath);
                var createdAt = game.CreatedAtUtc.ToUniversalTime();

                using var insertGame = conn.CreateCommand();
                insertGame.Transaction = tx;
                insertGame.CommandText = """
                    INSERT INTO Games (
                        Id, DisplayName, ExePath, ExeName, TitleRegex, Developer,
                        ManualOffsetSeconds, Status, TagsCsv, Notes, IconCachePath, IsHidden, CreatedAtUtc,
                        InstallSizeBytes, InstallSizeUpdatedAtUtc, IsTrackingPaused
                    )
                    VALUES (
                        @id, @displayName, @exePath, @exeName, @titleRegex, @developer,
                        @manualOffset, @status, @tagsCsv, @notes, @iconCachePath, @isHidden, @createdAt,
                        @installSizeBytes, @installSizeUpdatedAt, @isTrackingPaused
                    );
                    """;
                insertGame.Parameters.AddWithValue("@id", game.Id);
                TactusDb.BindGameParameters(insertGame, game, normalizedPath, normalizedExeName, titleRegex, iconCachePath, createdAt);
                insertGame.ExecuteNonQuery();
            }

            foreach (var session in payload.Sessions)
            {
                var normalizedEndReason = session.IsOpen
                    ? session.EndReason ?? SessionEndReason.CrashRecovery
                    : session.EndReason;

                using var insertSession = conn.CreateCommand();
                insertSession.Transaction = tx;
                insertSession.CommandText = """
                    INSERT INTO Sessions (
                        Id, GameId, StartedAtUtc, EndedAtUtc, DurationSeconds, IsOpen, EndReason
                    )
                    VALUES (
                        @id, @gameId, @startedAt, @endedAt, @duration, @isOpen, @endReason
                    );
                    """;
                insertSession.Parameters.AddWithValue("@id", session.Id);
                insertSession.Parameters.AddWithValue("@gameId", session.GameId);
                insertSession.Parameters.AddWithValue("@startedAt", TactusDb.FormatUtc(session.StartedAtUtc));
                insertSession.Parameters.AddWithValue("@endedAt", TactusDb.FormatUtc(session.EndedAtUtc));
                insertSession.Parameters.AddWithValue("@duration", session.DurationSeconds);
                insertSession.Parameters.AddWithValue("@isOpen", 0L);
                insertSession.Parameters.AddWithValue("@endReason", (object?)normalizedEndReason?.ToDbString() ?? DBNull.Value);
                insertSession.ExecuteNonQuery();
            }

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
            if (string.IsNullOrWhiteSpace(game.ExeName))
                throw new InvalidDataException($"Game {game.Id} has empty ExeName.");
            if (string.IsNullOrWhiteSpace(game.ExePath) && string.IsNullOrWhiteSpace(game.TitleRegex))
                throw new InvalidDataException($"Game {game.Id} must specify either ExePath or TitleRegex.");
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
        }

        foreach (var session in payload.Sessions)
        {
            if (session.Id <= 0)
                throw new InvalidDataException($"Invalid session ID {session.Id}.");
            if (session.DurationSeconds < 0)
                throw new InvalidDataException($"Session {session.Id} has negative duration.");
            if (session.EndReason.HasValue)
                _ = session.EndReason.Value.ToDbString();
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
