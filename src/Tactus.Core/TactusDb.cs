using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Tactus.Core;

public sealed partial class TactusDb : IDisposable
{
    public const int CurrentSchemaVersion = 9;
    public const string GlobalTrackingPausedSettingKey = "GlobalTrackingPaused";
    public const string ShowTrackingOverlaySettingKey = "ShowTrackingOverlay";
    public const string ShowSessionEndOverlaySettingKey = "ShowSessionEndOverlay";
    public const string OverlayCornerSettingKey = "OverlayCorner";
    public const string OverlayDurationSecondsSettingKey = "OverlayDurationSeconds";
    public const string HallOfFameIncludeHiddenSettingKey = "HallOfFameIncludeHidden";
    public const string WatchedFoldersSettingKey = "watched_folders";
    public const string ScreenshotFoldersSettingKey = "screenshot_folders";
    public const string AutoBackupConfigSettingKey = "auto_backup_config";
    public const string DriveLetterFallbackSettingKey = "drive_letter_fallback";
    public const long MaxManualSessionDurationSeconds = 86400;
    public const int MaxSessionNoteLength = 240;
    public static readonly TimeSpan ManualSessionFutureTolerance = TimeSpan.FromMinutes(5);

    private readonly string _connectionString;

    static TactusDb()
    {
        Batteries_V2.Init();
    }

    public string DatabasePath { get; }

    public TactusDb(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        DatabasePath = Path.GetFullPath(databasePath);

        var parentDir = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(parentDir))
            Directory.CreateDirectory(parentDir);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = true,
            DefaultTimeout = 5
        }.ToString();
    }

    public SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();

        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            PRAGMA busy_timeout=5000;
            PRAGMA synchronous=NORMAL;
            PRAGMA foreign_keys=ON;
            """;
        cmd.ExecuteNonQuery();
        return connection;
    }

    public void Initialize()
    {
        using var conn = OpenConnection();
        using (var walCmd = conn.CreateCommand())
        {
            walCmd.CommandText = "PRAGMA journal_mode=WAL;";
            walCmd.ExecuteNonQuery();
        }

        var preCheckVersion = GetSchemaVersion(conn, null);
        if (preCheckVersion > CurrentSchemaVersion)
            throw new InvalidOperationException($"Unsupported schema version {preCheckVersion}.");

        if (preCheckVersion > 0 && preCheckVersion < 9)
            CreatePreMigrationBackup(conn, "pre-v9");

        using var tx = conn.BeginTransaction(deferred: false);

        var version = GetSchemaVersion(conn, tx);
        if (version > CurrentSchemaVersion)
            throw new InvalidOperationException($"Unsupported schema version {version}.");

        if (version < 1)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS Games (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    DisplayName TEXT NOT NULL,
                    ExePath TEXT NULL,
                    ExeName TEXT NOT NULL,
                    TitleRegex TEXT NULL,
                    Developer TEXT NULL,
                    ManualOffsetSeconds INTEGER NOT NULL DEFAULT 0,
                    Status TEXT NOT NULL DEFAULT 'None',
                    TagsCsv TEXT NOT NULL DEFAULT '',
                    Notes TEXT NOT NULL DEFAULT '',
                    IconCachePath TEXT NULL,
                    IsHidden INTEGER NOT NULL DEFAULT 0,
                    CreatedAtUtc TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS Sessions (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    GameId INTEGER NOT NULL REFERENCES Games(Id) ON DELETE CASCADE,
                    StartedAtUtc TEXT NOT NULL,
                    EndedAtUtc TEXT NOT NULL,
                    DurationSeconds INTEGER NOT NULL DEFAULT 0,
                    IsOpen INTEGER NOT NULL DEFAULT 1,
                    EndReason TEXT NULL
                );

                CREATE UNIQUE INDEX IF NOT EXISTS IX_Games_ExePath_Direct
                ON Games(ExePath)
                WHERE TitleRegex IS NULL AND ExePath IS NOT NULL;

                CREATE INDEX IF NOT EXISTS IX_Games_ExeName ON Games(ExeName);
                CREATE INDEX IF NOT EXISTS IX_Sessions_GameId ON Sessions(GameId);
                CREATE INDEX IF NOT EXISTS IX_Sessions_Open ON Sessions(IsOpen) WHERE IsOpen = 1;

                PRAGMA user_version = 1;
                """;
            cmd.ExecuteNonQuery();
        }

        if (version < 2)
        {
            var existingColumns = GetTableColumnNames(conn, tx, "Games");

            if (!existingColumns.Contains("InstallSizeBytes"))
            {
                using var alterSize = conn.CreateCommand();
                alterSize.Transaction = tx;
                alterSize.CommandText = "ALTER TABLE Games ADD COLUMN InstallSizeBytes INTEGER NULL;";
                alterSize.ExecuteNonQuery();
            }

            if (!existingColumns.Contains("InstallSizeUpdatedAtUtc"))
            {
                using var alterUpdated = conn.CreateCommand();
                alterUpdated.Transaction = tx;
                alterUpdated.CommandText = "ALTER TABLE Games ADD COLUMN InstallSizeUpdatedAtUtc TEXT NULL;";
                alterUpdated.ExecuteNonQuery();
            }

            using var bumpCmd = conn.CreateCommand();
            bumpCmd.Transaction = tx;
            bumpCmd.CommandText = "PRAGMA user_version = 2;";
            bumpCmd.ExecuteNonQuery();
        }

        if (version < 3)
        {
            var existingColumns = GetTableColumnNames(conn, tx, "Games");

            if (!existingColumns.Contains("IsTrackingPaused"))
            {
                using var alterPaused = conn.CreateCommand();
                alterPaused.Transaction = tx;
                alterPaused.CommandText = "ALTER TABLE Games ADD COLUMN IsTrackingPaused INTEGER NOT NULL DEFAULT 0;";
                alterPaused.ExecuteNonQuery();
            }

            using var bumpCmd = conn.CreateCommand();
            bumpCmd.Transaction = tx;
            bumpCmd.CommandText = "PRAGMA user_version = 3;";
            bumpCmd.ExecuteNonQuery();
        }

        if (version < 4)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS GameRules (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    GameId INTEGER NOT NULL REFERENCES Games(Id) ON DELETE CASCADE,
                    ExePath TEXT NULL,
                    ExeName TEXT NOT NULL,
                    TitleRegex TEXT NULL
                );

                CREATE UNIQUE INDEX IF NOT EXISTS IX_GameRules_ExePath_Direct
                ON GameRules(ExePath)
                WHERE TitleRegex IS NULL AND ExePath IS NOT NULL;

                CREATE INDEX IF NOT EXISTS IX_GameRules_GameId ON GameRules(GameId);
                CREATE INDEX IF NOT EXISTS IX_GameRules_ExeName ON GameRules(ExeName);

                INSERT INTO GameRules (GameId, ExePath, ExeName, TitleRegex)
                SELECT g.Id, g.ExePath, g.ExeName, g.TitleRegex
                FROM Games g
                WHERE NOT EXISTS (SELECT 1 FROM GameRules r WHERE r.GameId = g.Id);

                PRAGMA user_version = 4;
                """;
            cmd.ExecuteNonQuery();
        }

        if (version < 5)
        {
            var gameCols = GetTableColumnNames(conn, tx, "Games");
            if (!gameCols.Contains("MatchMode"))
            {
                using var alterGames = conn.CreateCommand();
                alterGames.Transaction = tx;
                alterGames.CommandText = "ALTER TABLE Games ADD COLUMN MatchMode TEXT NOT NULL DEFAULT 'Executable';";
                alterGames.ExecuteNonQuery();
            }

            var ruleCols = GetTableColumnNames(conn, tx, "GameRules");
            if (!ruleCols.Contains("MatchMode"))
            {
                using var alterRules = conn.CreateCommand();
                alterRules.Transaction = tx;
                alterRules.CommandText = "ALTER TABLE GameRules ADD COLUMN MatchMode TEXT NOT NULL DEFAULT 'Executable';";
                alterRules.ExecuteNonQuery();
            }

            using var backfillCmd = conn.CreateCommand();
            backfillCmd.Transaction = tx;
            backfillCmd.CommandText = """
                UPDATE Games SET MatchMode = 'TitleRegex' WHERE TitleRegex IS NOT NULL AND MatchMode = 'Executable';
                UPDATE GameRules SET MatchMode = 'TitleRegex' WHERE TitleRegex IS NOT NULL AND MatchMode = 'Executable';
                PRAGMA user_version = 5;
                """;
            backfillCmd.ExecuteNonQuery();
        }

        if (version < 6)
        {
            var sessionCols = GetTableColumnNames(conn, tx, "Sessions");
            if (!sessionCols.Contains("Note"))
            {
                using var alterSessions = conn.CreateCommand();
                alterSessions.Transaction = tx;
                alterSessions.CommandText = "ALTER TABLE Sessions ADD COLUMN Note TEXT NULL;";
                alterSessions.ExecuteNonQuery();
            }

            var gameCols = GetTableColumnNames(conn, tx, "Games");
            if (!gameCols.Contains("CompletedAtUtc"))
            {
                using var alterGames = conn.CreateCommand();
                alterGames.Transaction = tx;
                alterGames.CommandText = "ALTER TABLE Games ADD COLUMN CompletedAtUtc TEXT NULL;";
                alterGames.ExecuteNonQuery();
            }

            using var bumpCmd = conn.CreateCommand();
            bumpCmd.Transaction = tx;
            bumpCmd.CommandText = "PRAGMA user_version = 6;";
            bumpCmd.ExecuteNonQuery();
        }

        if (version < 7)
        {
            using var settingsCmd = conn.CreateCommand();
            settingsCmd.Transaction = tx;
            settingsCmd.CommandText = """
                CREATE TABLE IF NOT EXISTS AppSettings (
                    Key TEXT PRIMARY KEY NOT NULL,
                    Value TEXT NOT NULL,
                    UpdatedAtUtc TEXT NOT NULL
                );
                PRAGMA user_version = 7;
                """;
            settingsCmd.ExecuteNonQuery();
        }

        if (version < 8)
        {
            var gameCols = GetTableColumnNames(conn, tx, "Games");
            if (!gameCols.Contains("CompletedAtUtc"))
            {
                using var alterCompleted = conn.CreateCommand();
                alterCompleted.Transaction = tx;
                alterCompleted.CommandText = "ALTER TABLE Games ADD COLUMN CompletedAtUtc TEXT NULL;";
                alterCompleted.ExecuteNonQuery();
            }

            if (!gameCols.Contains("PersonalRating"))
            {
                using var alterRating = conn.CreateCommand();
                alterRating.Transaction = tx;
                alterRating.CommandText = "ALTER TABLE Games ADD COLUMN PersonalRating INTEGER NULL;";
                alterRating.ExecuteNonQuery();
            }

            using var bumpCmd = conn.CreateCommand();
            bumpCmd.Transaction = tx;
            bumpCmd.CommandText = "PRAGMA user_version = 8;";
            bumpCmd.ExecuteNonQuery();
        }

        if (version < 9)
        {
            var gameCols = GetTableColumnNames(conn, tx, "Games");
            if (!gameCols.Contains("FirstPlayedOverrideUtc"))
            {
                using var alterFirstPlayed = conn.CreateCommand();
                alterFirstPlayed.Transaction = tx;
                alterFirstPlayed.CommandText = "ALTER TABLE Games ADD COLUMN FirstPlayedOverrideUtc TEXT NULL;";
                alterFirstPlayed.ExecuteNonQuery();
            }

            using var v9Cmd = conn.CreateCommand();
            v9Cmd.Transaction = tx;
            v9Cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS ScreenshotCache (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    FilePath TEXT UNIQUE NOT NULL,
                    RootFolder TEXT NOT NULL,
                    FileSizeBytes INTEGER NOT NULL,
                    LastWriteUtc TEXT NOT NULL,
                    CapturedUtc TEXT NOT NULL,
                    MatchedGameId INTEGER NULL REFERENCES Games(Id) ON DELETE SET NULL,
                    MatchedSessionId INTEGER NULL REFERENCES Sessions(Id) ON DELETE SET NULL
                );

                CREATE INDEX IF NOT EXISTS IX_ScreenshotCache_CapturedUtc
                ON ScreenshotCache(CapturedUtc);

                CREATE INDEX IF NOT EXISTS IX_ScreenshotCache_MatchedSessionId
                ON ScreenshotCache(MatchedSessionId);

                CREATE TABLE IF NOT EXISTS TierLists (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL,
                    CreatedAtUtc TEXT NOT NULL,
                    UpdatedAtUtc TEXT NOT NULL,
                    TiersMetadataJson TEXT NULL
                );

                CREATE TABLE IF NOT EXISTS TierListEntries (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    TierListId INTEGER NOT NULL REFERENCES TierLists(Id) ON DELETE CASCADE,
                    GameId INTEGER NOT NULL REFERENCES Games(Id) ON DELETE CASCADE,
                    TierKey TEXT NOT NULL,
                    SortOrder INTEGER NOT NULL DEFAULT 0
                );

                CREATE INDEX IF NOT EXISTS IX_TierListEntries_TierListId
                ON TierListEntries(TierListId);

                PRAGMA user_version = 9;
                """;
            v9Cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    private void CreatePreMigrationBackup(SqliteConnection sourceConn, string label)
    {
        var dbDir = Path.GetDirectoryName(DatabasePath);
        if (string.IsNullOrEmpty(dbDir))
            throw new InvalidOperationException("Cannot determine database directory for pre-migration backup.");

        var backupsDir = Path.Combine(dbDir, DataPaths.BackupsFolderName);
        Directory.CreateDirectory(backupsDir);

        var stamp = DateTimeOffset.UtcNow.UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var backupPath = Path.Combine(backupsDir, $"tactus-{label}-{stamp}.db");
        if (File.Exists(backupPath))
            backupPath = Path.Combine(backupsDir, $"tactus-{label}-{stamp}-{Guid.NewGuid().ToString("N")[..6]}.db");

        var tempBackupPath = $"{backupPath}.{Guid.NewGuid():N}.tmp";

        try
        {
            using (var checkpointCmd = sourceConn.CreateCommand())
            {
                checkpointCmd.CommandText = "PRAGMA wal_checkpoint(PASSIVE);";
                checkpointCmd.ExecuteNonQuery();
            }

            var destConnStr = new SqliteConnectionStringBuilder
            {
                DataSource = tempBackupPath,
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

            try
            {
                if (File.Exists($"{tempBackupPath}-wal"))
                    File.Delete($"{tempBackupPath}-wal");
                if (File.Exists($"{tempBackupPath}-shm"))
                    File.Delete($"{tempBackupPath}-shm");
            }
            catch
            {
            }

            File.Move(tempBackupPath, backupPath);
        }
        catch
        {
            try
            {
                if (File.Exists(tempBackupPath))
                    File.Delete(tempBackupPath);
            }
            catch
            {
            }

            throw;
        }
    }

    public string? GetSetting(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        using var conn = OpenConnection();
        return GetSetting(conn, null, key);
    }

    public void SetSetting(string key, string value, DateTimeOffset? updatedAtUtc = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        using var conn = OpenConnection();
        SetSetting(conn, null, key, value, updatedAtUtc);
    }

    public bool IsGlobalTrackingPaused()
    {
        using var conn = OpenConnection();
        return IsGlobalTrackingPaused(conn, null);
    }

    public void SetGlobalTrackingPaused(bool paused, DateTimeOffset? updatedAtUtc = null)
    {
        using var conn = OpenConnection();
        SetGlobalTrackingPaused(conn, null, paused, updatedAtUtc);
    }

    public bool IsTrackingOverlayEnabled()
    {
        using var conn = OpenConnection();
        return IsTrackingOverlayEnabled(conn, null);
    }

    public void SetTrackingOverlayEnabled(bool enabled, DateTimeOffset? updatedAtUtc = null)
    {
        using var conn = OpenConnection();
        SetTrackingOverlayEnabled(conn, null, enabled, updatedAtUtc);
    }

    public bool IsSessionEndOverlayEnabled()
    {
        using var conn = OpenConnection();
        return IsSessionEndOverlayEnabled(conn, null);
    }

    public void SetSessionEndOverlayEnabled(bool enabled, DateTimeOffset? updatedAtUtc = null)
    {
        using var conn = OpenConnection();
        SetSessionEndOverlayEnabled(conn, null, enabled, updatedAtUtc);
    }

    public OverlayCorner GetOverlayCorner()
    {
        using var conn = OpenConnection();
        return GetOverlayCorner(conn, null);
    }

    public void SetOverlayCorner(OverlayCorner corner, DateTimeOffset? updatedAtUtc = null)
    {
        using var conn = OpenConnection();
        SetOverlayCorner(conn, null, corner, updatedAtUtc);
    }

    public int GetOverlayDurationSeconds()
    {
        using var conn = OpenConnection();
        return GetOverlayDurationSeconds(conn, null);
    }

    public void SetOverlayDurationSeconds(int seconds, DateTimeOffset? updatedAtUtc = null)
    {
        using var conn = OpenConnection();
        SetOverlayDurationSeconds(conn, null, seconds, updatedAtUtc);
    }

    public bool GetHallOfFameIncludeHidden()
    {
        using var conn = OpenConnection();
        return GetHallOfFameIncludeHidden(conn, null);
    }

    public void SetHallOfFameIncludeHidden(bool includeHidden, DateTimeOffset? updatedAtUtc = null)
    {
        using var conn = OpenConnection();
        SetHallOfFameIncludeHidden(conn, null, includeHidden, updatedAtUtc);
    }

    public bool IsDriveLetterFallbackEnabled()
    {
        using var conn = OpenConnection();
        return IsDriveLetterFallbackEnabled(conn, null);
    }

    public void SetDriveLetterFallbackEnabled(bool enabled, DateTimeOffset? updatedAtUtc = null)
    {
        using var conn = OpenConnection();
        SetDriveLetterFallbackEnabled(conn, null, enabled, updatedAtUtc);
    }

    public IReadOnlyList<string> GetScreenshotFolders()
    {
        using var conn = OpenConnection();
        return GetFolderListSetting(conn, null, ScreenshotFoldersSettingKey);
    }

    public void SetScreenshotFolders(IEnumerable<string> folders, DateTimeOffset? updatedAtUtc = null)
    {
        ArgumentNullException.ThrowIfNull(folders);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalized = new List<string>();
        foreach (var entry in folders)
        {
            var norm = NormalizeWatchedFolderPath(entry);
            if (norm is not null && seen.Add(norm))
                normalized.Add(norm);
        }

        var json = JsonSerializer.Serialize(normalized, TactusJsonContext.Default.ListString);
        using var conn = OpenConnection();
        SetSetting(conn, null, ScreenshotFoldersSettingKey, json, updatedAtUtc);
    }

    public bool AddScreenshotFolder(string folderPath, DateTimeOffset? updatedAtUtc = null)
    {
        var normalized = NormalizeWatchedFolderPath(folderPath);
        if (normalized is null)
            throw new ArgumentException("Folder path cannot be empty.", nameof(folderPath));

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);

        var folders = GetFolderListSetting(conn, tx, ScreenshotFoldersSettingKey);
        foreach (var existing in folders)
        {
            if (string.Equals(existing, normalized, StringComparison.OrdinalIgnoreCase))
            {
                tx.Commit();
                return false;
            }
        }

        folders.Add(normalized);
        var json = JsonSerializer.Serialize(folders, TactusJsonContext.Default.ListString);
        SetSetting(conn, tx, ScreenshotFoldersSettingKey, json, updatedAtUtc);
        tx.Commit();
        return true;
    }

    public bool RemoveScreenshotFolder(string folderPath, DateTimeOffset? updatedAtUtc = null)
    {
        var normalized = NormalizeWatchedFolderPath(folderPath);
        if (normalized is null)
            return false;

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);

        var folders = GetFolderListSetting(conn, tx, ScreenshotFoldersSettingKey);
        var removed = folders.RemoveAll(f => string.Equals(f, normalized, StringComparison.OrdinalIgnoreCase));
        if (removed == 0)
        {
            tx.Commit();
            return false;
        }

        var json = JsonSerializer.Serialize(folders, TactusJsonContext.Default.ListString);
        SetSetting(conn, tx, ScreenshotFoldersSettingKey, json, updatedAtUtc);
        tx.Commit();
        return true;
    }

    public IReadOnlyList<string> GetWatchedFolders()
    {
        using var conn = OpenConnection();
        return GetWatchedFolders(conn, null);
    }

    public AutoBackupConfig GetAutoBackupConfig()
    {
        using var conn = OpenConnection();
        return GetAutoBackupConfig(conn, null);
    }

    public void SetAutoBackupConfig(AutoBackupConfig config, DateTimeOffset? updatedAtUtc = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        var normalized = NormalizeAutoBackupConfig(config);
        var json = JsonSerializer.Serialize(normalized, TactusJsonContext.Default.AutoBackupConfig);
        using var conn = OpenConnection();
        SetSetting(conn, null, AutoBackupConfigSettingKey, json, updatedAtUtc);
    }

    internal static AutoBackupConfig GetAutoBackupConfig(SqliteConnection conn, SqliteTransaction? tx)
    {
        var raw = GetSetting(conn, tx, AutoBackupConfigSettingKey);
        if (string.IsNullOrWhiteSpace(raw))
            return new AutoBackupConfig();

        try
        {
            var parsed = JsonSerializer.Deserialize(raw, TactusJsonContext.Default.AutoBackupConfig);
            return parsed is null ? new AutoBackupConfig() : NormalizeAutoBackupConfig(parsed);
        }
        catch (JsonException)
        {
            return new AutoBackupConfig();
        }
    }

    public static AutoBackupConfig NormalizeAutoBackupConfig(AutoBackupConfig config)
    {
        var schedule = Enum.IsDefined(config.Schedule) ? config.Schedule : AutoBackupSchedule.Weekly;
        var dest = string.IsNullOrWhiteSpace(config.DestinationFolder) ? null : config.DestinationFolder.Trim();
        var err = string.IsNullOrWhiteSpace(config.LastError) ? null : config.LastError.Trim();
        return config with
        {
            Schedule = schedule,
            CustomIntervalDays = Math.Clamp(config.CustomIntervalDays, 1, 365),
            RetentionCount = Math.Clamp(config.RetentionCount, 1, 30),
            DestinationFolder = dest,
            LastBackupUtc = config.LastBackupUtc?.ToUniversalTime(),
            LastError = err
        };
    }

    public bool AddWatchedFolder(string folderPath, DateTimeOffset? updatedAtUtc = null)
    {
        var normalized = NormalizeWatchedFolderPath(folderPath);
        if (normalized is null)
            throw new ArgumentException("Folder path cannot be empty.", nameof(folderPath));

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);

        var folders = GetWatchedFolders(conn, tx);
        foreach (var existing in folders)
        {
            if (string.Equals(existing, normalized, StringComparison.OrdinalIgnoreCase))
            {
                tx.Commit();
                return false;
            }
        }

        folders.Add(normalized);
        var json = JsonSerializer.Serialize(folders, TactusJsonContext.Default.ListString);
        SetSetting(conn, tx, WatchedFoldersSettingKey, json, updatedAtUtc);
        tx.Commit();
        return true;
    }

    public bool RemoveWatchedFolder(string folderPath, DateTimeOffset? updatedAtUtc = null)
    {
        var normalized = NormalizeWatchedFolderPath(folderPath);
        if (normalized is null)
            return false;

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);

        var folders = GetWatchedFolders(conn, tx);
        var removed = folders.RemoveAll(f => string.Equals(f, normalized, StringComparison.OrdinalIgnoreCase));
        if (removed == 0)
        {
            tx.Commit();
            return false;
        }

        var json = JsonSerializer.Serialize(folders, TactusJsonContext.Default.ListString);
        SetSetting(conn, tx, WatchedFoldersSettingKey, json, updatedAtUtc);
        tx.Commit();
        return true;
    }

    internal static List<string> GetWatchedFolders(SqliteConnection conn, SqliteTransaction? tx) =>
        GetFolderListSetting(conn, tx, WatchedFoldersSettingKey);

    internal static List<string> GetFolderListSetting(SqliteConnection conn, SqliteTransaction? tx, string settingKey)
    {
        var raw = GetSetting(conn, tx, settingKey);
        if (string.IsNullOrWhiteSpace(raw))
            return [];

        List<string>? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize(raw, TactusJsonContext.Default.ListString);
        }
        catch (JsonException)
        {
            return [];
        }

        if (parsed is null || parsed.Count == 0)
            return [];

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>(parsed.Count);
        foreach (var entry in parsed)
        {
            var norm = NormalizeWatchedFolderPath(entry);
            if (norm is not null && seen.Add(norm))
                result.Add(norm);
        }

        return result;
    }

    public static string? NormalizeWatchedFolderPath(string? folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
            return null;

        try
        {
            var full = Path.GetFullPath(folderPath.Trim());
            var root = Path.GetPathRoot(full);
            if (!string.IsNullOrEmpty(root) && string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
                return full;

            return Path.TrimEndingDirectorySeparator(full);
        }
        catch
        {
            return null;
        }
    }

    internal static string? GetSetting(SqliteConnection conn, SqliteTransaction? tx, string key)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT Value FROM AppSettings WHERE Key = @key;";
        cmd.Parameters.AddWithValue("@key", key.Trim());
        var result = cmd.ExecuteScalar();
        return result is null || result == DBNull.Value ? null : Convert.ToString(result, CultureInfo.InvariantCulture);
    }

    internal static void SetSetting(SqliteConnection conn, SqliteTransaction? tx, string key, string value, DateTimeOffset? updatedAtUtc = null)
    {
        var nowUtc = (updatedAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO AppSettings (Key, Value, UpdatedAtUtc)
            VALUES (@key, @value, @updatedAtUtc)
            ON CONFLICT(Key) DO UPDATE SET
                Value = excluded.Value,
                UpdatedAtUtc = excluded.UpdatedAtUtc;
            """;
        cmd.Parameters.AddWithValue("@key", key.Trim());
        cmd.Parameters.AddWithValue("@value", value);
        cmd.Parameters.AddWithValue("@updatedAtUtc", FormatUtc(nowUtc));
        cmd.ExecuteNonQuery();
    }

    internal static bool IsGlobalTrackingPaused(SqliteConnection conn, SqliteTransaction? tx) =>
        string.Equals(GetSetting(conn, tx, GlobalTrackingPausedSettingKey), "1", StringComparison.Ordinal);

    internal static void SetGlobalTrackingPaused(SqliteConnection conn, SqliteTransaction? tx, bool paused, DateTimeOffset? updatedAtUtc = null) =>
        SetSetting(conn, tx, GlobalTrackingPausedSettingKey, paused ? "1" : "0", updatedAtUtc);

    internal static bool IsTrackingOverlayEnabled(SqliteConnection conn, SqliteTransaction? tx) =>
        !string.Equals(GetSetting(conn, tx, ShowTrackingOverlaySettingKey), "0", StringComparison.Ordinal);

    internal static void SetTrackingOverlayEnabled(SqliteConnection conn, SqliteTransaction? tx, bool enabled, DateTimeOffset? updatedAtUtc = null) =>
        SetSetting(conn, tx, ShowTrackingOverlaySettingKey, enabled ? "1" : "0", updatedAtUtc);

    internal static bool IsSessionEndOverlayEnabled(SqliteConnection conn, SqliteTransaction? tx) =>
        !string.Equals(GetSetting(conn, tx, ShowSessionEndOverlaySettingKey), "0", StringComparison.Ordinal);

    internal static void SetSessionEndOverlayEnabled(SqliteConnection conn, SqliteTransaction? tx, bool enabled, DateTimeOffset? updatedAtUtc = null) =>
        SetSetting(conn, tx, ShowSessionEndOverlaySettingKey, enabled ? "1" : "0", updatedAtUtc);

    internal static OverlayCorner GetOverlayCorner(SqliteConnection conn, SqliteTransaction? tx) =>
        OverlayCornerHelper.ParseOverlayCorner(GetSetting(conn, tx, OverlayCornerSettingKey));

    internal static void SetOverlayCorner(SqliteConnection conn, SqliteTransaction? tx, OverlayCorner corner, DateTimeOffset? updatedAtUtc = null) =>
        SetSetting(conn, tx, OverlayCornerSettingKey, OverlayCornerHelper.ToStorageString(corner), updatedAtUtc);

    internal static int GetOverlayDurationSeconds(SqliteConnection conn, SqliteTransaction? tx) =>
        OverlayCornerHelper.ParseDurationSeconds(GetSetting(conn, tx, OverlayDurationSecondsSettingKey));

    internal static void SetOverlayDurationSeconds(SqliteConnection conn, SqliteTransaction? tx, int seconds, DateTimeOffset? updatedAtUtc = null) =>
        SetSetting(conn, tx, OverlayDurationSecondsSettingKey, OverlayCornerHelper.NormalizeDurationSeconds(seconds).ToString(CultureInfo.InvariantCulture), updatedAtUtc);

    internal static bool GetHallOfFameIncludeHidden(SqliteConnection conn, SqliteTransaction? tx) =>
        string.Equals(GetSetting(conn, tx, HallOfFameIncludeHiddenSettingKey), "1", StringComparison.Ordinal);

    internal static void SetHallOfFameIncludeHidden(SqliteConnection conn, SqliteTransaction? tx, bool includeHidden, DateTimeOffset? updatedAtUtc = null) =>
        SetSetting(conn, tx, HallOfFameIncludeHiddenSettingKey, includeHidden ? "1" : "0", updatedAtUtc);

    internal static bool IsDriveLetterFallbackEnabled(SqliteConnection conn, SqliteTransaction? tx)
    {
        var raw = GetSetting(conn, tx, DriveLetterFallbackSettingKey);
        return string.Equals(raw, "1", StringComparison.Ordinal) ||
               string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase);
    }

    internal static void SetDriveLetterFallbackEnabled(SqliteConnection conn, SqliteTransaction? tx, bool enabled, DateTimeOffset? updatedAtUtc = null) =>
        SetSetting(conn, tx, DriveLetterFallbackSettingKey, enabled ? "1" : "0", updatedAtUtc);

    private static HashSet<string> GetTableColumnNames(SqliteConnection conn, SqliteTransaction tx, string tableName)
    {
        var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"PRAGMA table_info({tableName});";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            cols.Add(reader.GetString(1));
        return cols;
    }

    public int GetSchemaVersion()
    {
        using var conn = OpenConnection();
        return GetSchemaVersion(conn, null);
    }

    private static int GetSchemaVersion(SqliteConnection conn, SqliteTransaction? tx)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }


    internal static string FormatUtc(DateTimeOffset value) =>
        value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseUtc(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime();


    public void Dispose()
    {
        using var conn = new SqliteConnection(_connectionString);
        SqliteConnection.ClearPool(conn);
    }
}
