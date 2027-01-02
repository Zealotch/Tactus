using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Tactus.Core;

public sealed record BackupValidationResult(
    bool IsValid,
    int SchemaVersion,
    int GameCount,
    int SessionCount,
    string? ErrorMessage);

public sealed class BackupService
{
    private readonly TactusDb _db;
    private readonly ISystemClock _systemClock;

    internal Action? AfterSwapBeforeInitializeForTesting { get; set; }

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
                        InstallSizeBytes, InstallSizeUpdatedAtUtc, IsTrackingPaused, MatchMode, CompletedAtUtc, PersonalRating, FirstPlayedOverrideUtc
                    )
                    VALUES (
                        @id, @displayName, @exePath, @exeName, @titleRegex, @developer,
                        @manualOffset, @status, @tagsCsv, @notes, @iconCachePath, @isHidden, @createdAt,
                        @installSizeBytes, @installSizeUpdatedAt, @isTrackingPaused, @matchMode, @completedAt, @personalRating, @firstPlayedOverride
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
            if (game.PersonalRating.HasValue &&
                (double.IsNaN(game.PersonalRating.Value) ||
                 double.IsInfinity(game.PersonalRating.Value) ||
                 game.PersonalRating.Value < DossierDisplayHelpers.MinRating ||
                 game.PersonalRating.Value > DossierDisplayHelpers.MaxRating))
                throw new InvalidDataException($"Game {game.Id} has invalid PersonalRating {game.PersonalRating}.");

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

    public void ExportCompleteBackupZip(string destinationZipPath, string dataDirectory, string appVersion = TactusAppVersion.Fallback)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationZipPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);

        var fullDestPath = Path.GetFullPath(destinationZipPath);
        var fullDataDir = Path.GetFullPath(dataDirectory);
        var parentDir = Path.GetDirectoryName(fullDestPath);
        if (!string.IsNullOrEmpty(parentDir))
            Directory.CreateDirectory(parentDir);

        var stagingDir = Path.Combine(Path.GetTempPath(), $"tactus-zip-export-{Guid.NewGuid():N}");
        var tempZipPath = $"{fullDestPath}.{Guid.NewGuid():N}.tmp";

        try
        {
            Directory.CreateDirectory(stagingDir);
            var snapshotDbPath = Path.Combine(stagingDir, DataPaths.DatabaseFileName);
            CreateConsistentSqliteSnapshot(snapshotDbPath);

            int iconCount = 0;
            using (var zip = ZipFile.Open(tempZipPath, ZipArchiveMode.Create))
            {
                zip.CreateEntryFromFile(snapshotDbPath, DataPaths.DatabaseFileName, CompressionLevel.Optimal);

                var iconsDir = Path.Combine(fullDataDir, DataPaths.IconsFolderName);
                if (Directory.Exists(iconsDir))
                {
                    foreach (var iconFile in Directory.EnumerateFiles(iconsDir, "*", SearchOption.AllDirectories))
                    {
                        var rel = Path.GetRelativePath(iconsDir, iconFile).Replace('\\', '/');
                        if (string.IsNullOrWhiteSpace(rel) || rel.StartsWith("..", StringComparison.Ordinal))
                            continue;

                        zip.CreateEntryFromFile(iconFile, $"{DataPaths.IconsFolderName}/{rel}", CompressionLevel.Optimal);
                        iconCount++;
                    }
                }

                var uiStatePath = Path.Combine(fullDataDir, "ui-state.json");
                if (File.Exists(uiStatePath))
                    zip.CreateEntryFromFile(uiStatePath, "ui-state.json", CompressionLevel.Optimal);

                var manifest = new CompleteBackupManifest
                {
                    FormatVersion = 1,
                    AppVersion = string.IsNullOrWhiteSpace(appVersion) ? TactusAppVersion.Current : appVersion.Trim(),
                    SchemaVersion = TactusDb.CurrentSchemaVersion,
                    CreatedAtUtc = _systemClock.UtcNow.ToUniversalTime(),
                    IconCount = iconCount
                };

                var manifestEntry = zip.CreateEntry("bundle-manifest.json", CompressionLevel.Optimal);
                using var manifestStream = manifestEntry.Open();
                var manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, TactusJsonContext.Default.CompleteBackupManifest);
                manifestStream.Write(manifestBytes, 0, manifestBytes.Length);
            }

            if (File.Exists(fullDestPath))
                File.Replace(tempZipPath, fullDestPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
            else
                File.Move(tempZipPath, fullDestPath);
        }
        catch
        {
            TryDeleteTempFile(tempZipPath);
            throw;
        }
        finally
        {
            TryDeleteDirectory(stagingDir);
        }
    }

    public CompleteBackupRestoreResult RestoreCompleteBackupZip(string sourceZipPath, string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceZipPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);

        var fullSourcePath = Path.GetFullPath(sourceZipPath);
        if (!File.Exists(fullSourcePath))
            throw new FileNotFoundException("Backup archive not found.", fullSourcePath);

        var fullDataDir = Path.GetFullPath(dataDirectory);
        var stagingDir = Path.Combine(Path.GetTempPath(), $"tactus-zip-restore-{Guid.NewGuid():N}");

        try
        {
            Directory.CreateDirectory(stagingDir);
            var normalizedStagingRoot = Path.GetFullPath(stagingDir);
            if (!normalizedStagingRoot.EndsWith(Path.DirectorySeparatorChar))
                normalizedStagingRoot += Path.DirectorySeparatorChar;

            using (var zip = ZipFile.OpenRead(fullSourcePath))
            {
                foreach (var entry in zip.Entries)
                    ValidateZipEntryPath(entry.FullName, normalizedStagingRoot);

                foreach (var entry in zip.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name) &&
                        (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\')))
                    {
                        continue;
                    }

                    var destPath = ValidateZipEntryPath(entry.FullName, normalizedStagingRoot);
                    var destParent = Path.GetDirectoryName(destPath);
                    if (!string.IsNullOrEmpty(destParent))
                        Directory.CreateDirectory(destParent);

                    entry.ExtractToFile(destPath, overwrite: true);
                }
            }

            var stagedDbPath = Path.Combine(stagingDir, DataPaths.DatabaseFileName);
            if (!File.Exists(stagedDbPath))
                throw new InvalidDataException("Backup archive does not contain tactus.db.");

            ValidateSqliteDatabaseFile(stagedDbPath);

            var safetyBackupPath = CreatePreRestoreSafetyBackup(fullDataDir);
            ReplaceLiveDatabaseFromFileWithRollback(stagedDbPath, safetyBackupPath);

            int restoredIcons = 0;
            var stagedIconsDir = Path.Combine(stagingDir, DataPaths.IconsFolderName);
            if (Directory.Exists(stagedIconsDir))
            {
                var liveIconsDir = Path.Combine(fullDataDir, DataPaths.IconsFolderName);
                Directory.CreateDirectory(liveIconsDir);
                var normalizedIconsRoot = Path.GetFullPath(liveIconsDir);
                if (!normalizedIconsRoot.EndsWith(Path.DirectorySeparatorChar))
                    normalizedIconsRoot += Path.DirectorySeparatorChar;

                foreach (var existing in Directory.EnumerateFiles(liveIconsDir, "*", SearchOption.AllDirectories))
                    TryDeleteTempFile(existing);

                foreach (var stagedIcon in Directory.EnumerateFiles(stagedIconsDir, "*", SearchOption.AllDirectories))
                {
                    var rel = Path.GetRelativePath(stagedIconsDir, stagedIcon);
                    var targetIconPath = ValidateZipEntryPath(rel, normalizedIconsRoot);
                    var targetParent = Path.GetDirectoryName(targetIconPath);
                    if (!string.IsNullOrEmpty(targetParent))
                        Directory.CreateDirectory(targetParent);

                    File.Copy(stagedIcon, targetIconPath, overwrite: true);
                    restoredIcons++;
                }
            }

            bool restoredUiState = false;
            var stagedUiState = Path.Combine(stagingDir, "ui-state.json");
            if (File.Exists(stagedUiState))
            {
                File.Copy(stagedUiState, Path.Combine(fullDataDir, "ui-state.json"), overwrite: true);
                restoredUiState = true;
            }

            var diag = _db.GetDatabaseDiagnostics();
            return new CompleteBackupRestoreResult
            {
                GamesCount = diag.TotalGames,
                SessionsCount = diag.TotalSessions,
                RestoredIconCount = restoredIcons,
                RestoredUiState = restoredUiState,
                SafetyBackupPath = safetyBackupPath
            };
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not FileNotFoundException)
        {
            throw new InvalidDataException($"Failed to restore backup archive: {ex.Message}", ex);
        }
        finally
        {
            TryDeleteDirectory(stagingDir);
        }
    }

    public static BackupValidationResult ValidateBackupFile(string backupPath)
    {
        if (string.IsNullOrWhiteSpace(backupPath))
            return new BackupValidationResult(false, 0, 0, 0, "Backup path cannot be empty.");

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(backupPath);
        }
        catch (Exception ex)
        {
            return new BackupValidationResult(false, 0, 0, 0, $"Invalid backup path: {ex.Message}");
        }

        if (!File.Exists(fullPath))
            return new BackupValidationResult(false, 0, 0, 0, "Backup file does not exist.");

        SqliteConnection? conn = null;
        try
        {
            conn = OpenReadOnlyValidationConnection(fullPath);

            using (var checkCmd = conn.CreateCommand())
            {
                checkCmd.CommandText = "PRAGMA integrity_check;";
                var result = Convert.ToString(checkCmd.ExecuteScalar(), CultureInfo.InvariantCulture);
                if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
                    return new BackupValidationResult(false, 0, 0, 0, $"SQLite integrity check failed: {result ?? "unknown"}");
            }

            int version;
            using (var verCmd = conn.CreateCommand())
            {
                verCmd.CommandText = "PRAGMA user_version;";
                version = Convert.ToInt32(verCmd.ExecuteScalar(), CultureInfo.InvariantCulture);
                if (version < 1 || version > TactusDb.CurrentSchemaVersion)
                    return new BackupValidationResult(false, version, 0, 0, $"Unsupported backup schema version {version} (expected 1..{TactusDb.CurrentSchemaVersion}).");
            }

            var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var tableCmd = conn.CreateCommand())
            {
                tableCmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table';";
                using var reader = tableCmd.ExecuteReader();
                while (reader.Read())
                    tables.Add(reader.GetString(0));
            }

            if (!tables.Contains("Games") || !tables.Contains("Sessions"))
                return new BackupValidationResult(false, version, 0, 0, "Backup database is missing required Tactus tables (Games, Sessions).");

            if (version >= 4 && !tables.Contains("GameRules"))
                return new BackupValidationResult(false, version, 0, 0, "Backup database is missing required GameRules table.");

            if (version >= 7 && !tables.Contains("AppSettings"))
                return new BackupValidationResult(false, version, 0, 0, "Backup database is missing required AppSettings table.");

            if (version >= 9 &&
                (!tables.Contains("ScreenshotCache") || !tables.Contains("TierLists") || !tables.Contains("TierListEntries")))
            {
                return new BackupValidationResult(
                    false,
                    version,
                    0,
                    0,
                    "Backup database is missing required v9 tables (ScreenshotCache, TierLists, TierListEntries).");
            }

            int gameCount;
            using (var gCmd = conn.CreateCommand())
            {
                gCmd.CommandText = "SELECT COUNT(*) FROM Games;";
                gameCount = Convert.ToInt32(gCmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            int sessionCount;
            using (var sCmd = conn.CreateCommand())
            {
                sCmd.CommandText = "SELECT COUNT(*) FROM Sessions;";
                sessionCount = Convert.ToInt32(sCmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            return new BackupValidationResult(true, version, gameCount, sessionCount, null);
        }
        catch (Exception ex)
        {
            return new BackupValidationResult(false, 0, 0, 0, $"Invalid SQLite backup file: {ex.Message}");
        }
        finally
        {
            if (conn is not null)
            {
                try
                {
                    conn.Close();
                    SqliteConnection.ClearPool(conn);
                    conn.Dispose();
                }
                catch
                {
                }
            }
        }
    }

    public CompleteBackupRestoreResult RestoreRawDatabaseFile(string sourceDbPath, string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDbPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);

        var fullSourcePath = Path.GetFullPath(sourceDbPath);
        if (!File.Exists(fullSourcePath))
            throw new FileNotFoundException("Database backup file not found.", fullSourcePath);

        var validation = ValidateBackupFile(fullSourcePath);
        if (!validation.IsValid)
            throw new InvalidDataException(validation.ErrorMessage ?? "Invalid SQLite database backup.");

        var fullDataDir = Path.GetFullPath(dataDirectory);
        var safetyBackupPath = CreatePreRestoreSafetyBackup(fullDataDir);
        ReplaceLiveDatabaseFromFileWithRollback(fullSourcePath, safetyBackupPath);

        var diag = _db.GetDatabaseDiagnostics();
        return new CompleteBackupRestoreResult
        {
            GamesCount = diag.TotalGames,
            SessionsCount = diag.TotalSessions,
            RestoredIconCount = 0,
            RestoredUiState = false,
            SafetyBackupPath = safetyBackupPath
        };
    }

    private static SqliteConnection OpenReadOnlyValidationConnection(string fullPath)
    {
        var standardConnStr = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        var conn = new SqliteConnection(standardConnStr);
        try
        {
            conn.Open();
            using var probe = conn.CreateCommand();
            probe.CommandText = "PRAGMA schema_version;";
            probe.ExecuteScalar();
            return conn;
        }
        catch (SqliteException)
        {
            try
            {
                conn.Close();
                SqliteConnection.ClearPool(conn);
                conn.Dispose();
            }
            catch
            {
            }

            // Fallback for read-only media / FileAttributes.ReadOnly files that still carry a WAL header flag.
            var uriSource = $"{new Uri(fullPath).AbsoluteUri}?immutable=1";
            var immutableConnStr = new SqliteConnectionStringBuilder
            {
                DataSource = uriSource,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString();

            var immutableConn = new SqliteConnection(immutableConnStr);
            try
            {
                immutableConn.Open();
                return immutableConn;
            }
            catch
            {
                immutableConn.Dispose();
                throw;
            }
        }
    }

    private void CreateConsistentSqliteSnapshot(string destinationDbPath)
    {
        using var sourceConn = _db.OpenConnection();
        var destConnStr = new SqliteConnectionStringBuilder
        {
            DataSource = destinationDbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        using (var destConn = new SqliteConnection(destConnStr))
        {
            destConn.Open();
            sourceConn.BackupDatabase(destConn);

            using var journalCmd = destConn.CreateCommand();
            journalCmd.CommandText = "PRAGMA journal_mode=DELETE;";
            journalCmd.ExecuteNonQuery();
        }

        TryDeleteTempFile($"{destinationDbPath}-wal");
        TryDeleteTempFile($"{destinationDbPath}-shm");
    }

    private string? CreatePreRestoreSafetyBackup(string fullDataDir)
    {
        if (!File.Exists(_db.DatabasePath))
            return null;

        string? tempSafety = null;
        try
        {
            var backupsDir = Path.Combine(fullDataDir, DataPaths.BackupsFolderName);
            Directory.CreateDirectory(backupsDir);
            var stamp = _systemClock.UtcNow.UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var safetyPath = Path.Combine(backupsDir, $"tactus-pre-restore-{stamp}.db");
            if (File.Exists(safetyPath))
                safetyPath = Path.Combine(backupsDir, $"tactus-pre-restore-{stamp}-{Guid.NewGuid().ToString("N")[..6]}.db");

            tempSafety = $"{safetyPath}.{Guid.NewGuid():N}.tmp";
            CreateConsistentSqliteSnapshot(tempSafety);
            File.Move(tempSafety, safetyPath);
            tempSafety = null;
            return safetyPath;
        }
        catch (Exception ex)
        {
            if (tempSafety is not null)
                TryDeleteTempFile(tempSafety);

            throw new InvalidOperationException(
                $"Failed to create mandatory pre-restore safety backup before modifying the live database: {ex.Message}",
                ex);
        }
    }

    internal void ReplaceLiveDatabaseFromFileWithRollback(string sourceDbPath, string? safetyBackupPath)
    {
        SqliteConnection.ClearAllPools();
        DeleteSidecarStrictOrThrow($"{_db.DatabasePath}-wal");
        DeleteSidecarStrictOrThrow($"{_db.DatabasePath}-shm");

        var targetDir = Path.GetDirectoryName(_db.DatabasePath);
        if (!string.IsNullOrEmpty(targetDir))
            Directory.CreateDirectory(targetDir);

        var stagedSwapPath = $"{_db.DatabasePath}.{Guid.NewGuid():N}.restore.tmp";

        try
        {
            File.Copy(sourceDbPath, stagedSwapPath, overwrite: true);
            if (File.Exists(_db.DatabasePath))
                File.Replace(stagedSwapPath, _db.DatabasePath, destinationBackupFileName: null, ignoreMetadataErrors: true);
            else
                File.Move(stagedSwapPath, _db.DatabasePath);

            stagedSwapPath = string.Empty;

            AfterSwapBeforeInitializeForTesting?.Invoke();
            _db.Initialize();
        }
        catch
        {
            if (!string.IsNullOrEmpty(stagedSwapPath))
                TryDeleteTempFile(stagedSwapPath);

            if (!string.IsNullOrWhiteSpace(safetyBackupPath) && File.Exists(safetyBackupPath))
            {
                var rollbackStage = $"{_db.DatabasePath}.{Guid.NewGuid():N}.rollback.tmp";
                try
                {
                    SqliteConnection.ClearAllPools();
                    TryDeleteTempFile($"{_db.DatabasePath}-wal");
                    TryDeleteTempFile($"{_db.DatabasePath}-shm");
                    File.Copy(safetyBackupPath, rollbackStage, overwrite: true);
                    if (File.Exists(_db.DatabasePath))
                        File.Replace(rollbackStage, _db.DatabasePath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                    else
                        File.Move(rollbackStage, _db.DatabasePath);
                    _db.Initialize();
                }
                catch
                {
                    TryDeleteTempFile(rollbackStage);
                }
            }

            throw;
        }
    }

    private static void DeleteSidecarStrictOrThrow(string sidecarPath)
    {
        if (!File.Exists(sidecarPath))
            return;

        try
        {
            File.Delete(sidecarPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException(
                $"Cannot remove active SQLite sidecar '{Path.GetFileName(sidecarPath)}' before restore. Close any process holding the database and retry.",
                ex);
        }

        if (File.Exists(sidecarPath))
        {
            throw new IOException(
                $"SQLite sidecar '{Path.GetFileName(sidecarPath)}' still exists after deletion; aborting restore to prevent WAL corruption.");
        }
    }

    private static string ValidateZipEntryPath(string entryFullName, string normalizedRootWithSep)
    {
        if (string.IsNullOrWhiteSpace(entryFullName))
            throw new InvalidDataException("Backup archive contains an empty entry path.");

        var normalizedRelative = entryFullName.Replace('/', Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(normalizedRelative) || normalizedRelative.Contains(':'))
            throw new InvalidDataException($"Backup archive contains an unsafe rooted path: '{entryFullName}'.");

        var segments = normalizedRelative.Split(
            [Path.DirectorySeparatorChar, '/'],
            StringSplitOptions.RemoveEmptyEntries);
        foreach (var seg in segments)
        {
            if (seg == "..")
                throw new InvalidDataException($"Backup archive contains a path traversal entry: '{entryFullName}'.");
        }

        var fullDestPath = Path.GetFullPath(Path.Combine(normalizedRootWithSep, normalizedRelative));
        if (!fullDestPath.StartsWith(normalizedRootWithSep, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Backup archive entry escapes target directory: '{entryFullName}'.");

        return fullDestPath;
    }

    private static void ValidateSqliteDatabaseFile(string dbFilePath)
    {
        var validation = ValidateBackupFile(dbFilePath);
        if (!validation.IsValid)
            throw new InvalidDataException(validation.ErrorMessage ?? "Invalid SQLite database file.");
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

    private static void TryDeleteDirectory(string dirPath)
    {
        try
        {
            if (Directory.Exists(dirPath))
                Directory.Delete(dirPath, recursive: true);
        }
        catch
        {
        }
    }
}
