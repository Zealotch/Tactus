using System.Globalization;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Tactus.Core;

public sealed class TactusDb : IDisposable
{
    public const int CurrentSchemaVersion = 7;
    public const string GlobalTrackingPausedSettingKey = "GlobalTrackingPaused";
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

        tx.Commit();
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

    public long InsertGame(Game game)
    {
        var (normalizedPath, normalizedExeName, titleRegex, matchMode, iconCachePath) = ValidateAndNormalizeGame(game);
        var createdAt = game.CreatedAtUtc == default ? DateTimeOffset.UtcNow : game.CreatedAtUtc.ToUniversalTime();
        var completedAt = game.Status == GameStatus.Completed
            ? (game.CompletedAtUtc?.ToUniversalTime() ?? DateTimeOffset.UtcNow)
            : (DateTimeOffset?)null;

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);

        long gameId;
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO Games (
                    DisplayName, ExePath, ExeName, TitleRegex, Developer,
                    ManualOffsetSeconds, Status, TagsCsv, Notes, IconCachePath, IsHidden, CreatedAtUtc,
                    InstallSizeBytes, InstallSizeUpdatedAtUtc, IsTrackingPaused, MatchMode, CompletedAtUtc
                )
                VALUES (
                    @displayName, @exePath, @exeName, @titleRegex, @developer,
                    @manualOffset, @status, @tagsCsv, @notes, @iconCachePath, @isHidden, @createdAt,
                    @installSizeBytes, @installSizeUpdatedAt, @isTrackingPaused, @matchMode, @completedAt
                );
                SELECT last_insert_rowid();
                """;
            BindGameParameters(cmd, game, normalizedPath, normalizedExeName, titleRegex, matchMode, iconCachePath, createdAt, completedAt);
            gameId = (long)cmd.ExecuteScalar()!;
        }

        using (var ruleCmd = conn.CreateCommand())
        {
            ruleCmd.Transaction = tx;
            ruleCmd.CommandText = """
                INSERT INTO GameRules (GameId, ExePath, ExeName, TitleRegex, MatchMode)
                VALUES (@gameId, @exePath, @exeName, @titleRegex, @matchMode);
                """;
            ruleCmd.Parameters.AddWithValue("@gameId", gameId);
            ruleCmd.Parameters.AddWithValue("@exePath", (object?)normalizedPath ?? DBNull.Value);
            ruleCmd.Parameters.AddWithValue("@exeName", normalizedExeName);
            ruleCmd.Parameters.AddWithValue("@titleRegex", (object?)titleRegex ?? DBNull.Value);
            ruleCmd.Parameters.AddWithValue("@matchMode", matchMode.ToDbString());
            ruleCmd.ExecuteNonQuery();
        }

        tx.Commit();
        return gameId;
    }

    public bool UpdateGame(Game game)
    {
        var (normalizedPath, normalizedExeName, titleRegex, matchMode, iconCachePath) = ValidateAndNormalizeGame(game);

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);

        DateTimeOffset? existingCompletedAt = null;
        using (var prevCmd = conn.CreateCommand())
        {
            prevCmd.Transaction = tx;
            prevCmd.CommandText = "SELECT CompletedAtUtc FROM Games WHERE Id = @id;";
            prevCmd.Parameters.AddWithValue("@id", game.Id);
            var scalar = prevCmd.ExecuteScalar();
            if (scalar is string prevStr && !string.IsNullOrWhiteSpace(prevStr))
                existingCompletedAt = ParseUtc(prevStr);
        }

        var effectiveCompletedAt = game.Status == GameStatus.Completed
            ? (game.CompletedAtUtc?.ToUniversalTime() ?? existingCompletedAt ?? DateTimeOffset.UtcNow)
            : (DateTimeOffset?)null;

        int updated;
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE Games
                SET DisplayName = @displayName,
                    ExePath = @exePath,
                    ExeName = @exeName,
                    TitleRegex = @titleRegex,
                    Developer = @developer,
                    ManualOffsetSeconds = @manualOffset,
                    Status = @status,
                    TagsCsv = @tagsCsv,
                    Notes = @notes,
                    IconCachePath = @iconCachePath,
                    IsHidden = @isHidden,
                    InstallSizeBytes = @installSizeBytes,
                    InstallSizeUpdatedAtUtc = @installSizeUpdatedAt,
                    IsTrackingPaused = @isTrackingPaused,
                    MatchMode = @matchMode,
                    CompletedAtUtc = @completedAt
                WHERE Id = @id;
                """;
            cmd.Parameters.AddWithValue("@id", game.Id);
            BindGameParameters(cmd, game, normalizedPath, normalizedExeName, titleRegex, matchMode, iconCachePath, createdAtUtc: null, completedAtUtc: effectiveCompletedAt);
            updated = cmd.ExecuteNonQuery();
        }

        if (updated > 0)
        {
            long? primaryRuleId = null;
            using (var findPrimary = conn.CreateCommand())
            {
                findPrimary.Transaction = tx;
                findPrimary.CommandText = "SELECT Id FROM GameRules WHERE GameId = @gameId ORDER BY Id ASC LIMIT 1;";
                findPrimary.Parameters.AddWithValue("@gameId", game.Id);
                var scalar = findPrimary.ExecuteScalar();
                if (scalar is long id)
                    primaryRuleId = id;
            }

            if (primaryRuleId.HasValue)
            {
                using var updateRule = conn.CreateCommand();
                updateRule.Transaction = tx;
                updateRule.CommandText = """
                    UPDATE GameRules
                    SET ExePath = @exePath,
                        ExeName = @exeName,
                        TitleRegex = @titleRegex,
                        MatchMode = @matchMode
                    WHERE Id = @id;
                    """;
                updateRule.Parameters.AddWithValue("@id", primaryRuleId.Value);
                updateRule.Parameters.AddWithValue("@exePath", (object?)normalizedPath ?? DBNull.Value);
                updateRule.Parameters.AddWithValue("@exeName", normalizedExeName);
                updateRule.Parameters.AddWithValue("@titleRegex", (object?)titleRegex ?? DBNull.Value);
                updateRule.Parameters.AddWithValue("@matchMode", matchMode.ToDbString());
                updateRule.ExecuteNonQuery();
            }
            else
            {
                using var insertRule = conn.CreateCommand();
                insertRule.Transaction = tx;
                insertRule.CommandText = """
                    INSERT INTO GameRules (GameId, ExePath, ExeName, TitleRegex, MatchMode)
                    VALUES (@gameId, @exePath, @exeName, @titleRegex, @matchMode);
                    """;
                insertRule.Parameters.AddWithValue("@gameId", game.Id);
                insertRule.Parameters.AddWithValue("@exePath", (object?)normalizedPath ?? DBNull.Value);
                insertRule.Parameters.AddWithValue("@exeName", normalizedExeName);
                insertRule.Parameters.AddWithValue("@titleRegex", (object?)titleRegex ?? DBNull.Value);
                insertRule.Parameters.AddWithValue("@matchMode", matchMode.ToDbString());
                insertRule.ExecuteNonQuery();
            }
        }

        tx.Commit();
        return updated > 0;
    }

    public bool UpdateGameInstallSize(long gameId, long sizeBytes, DateTimeOffset updatedAtUtc)
    {
        if (sizeBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(sizeBytes), "Install size cannot be negative.");

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE Games
            SET InstallSizeBytes = @sizeBytes,
                InstallSizeUpdatedAtUtc = @updatedAt
            WHERE Id = @id;
            """;
        cmd.Parameters.AddWithValue("@id", gameId);
        cmd.Parameters.AddWithValue("@sizeBytes", sizeBytes);
        cmd.Parameters.AddWithValue("@updatedAt", FormatUtc(updatedAtUtc));
        return cmd.ExecuteNonQuery() > 0;
    }

    public bool SetGameTrackingPaused(long gameId, bool isPaused)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE Games
            SET IsTrackingPaused = @isPaused
            WHERE Id = @id;
            """;
        cmd.Parameters.AddWithValue("@id", gameId);
        cmd.Parameters.AddWithValue("@isPaused", isPaused ? 1L : 0L);
        return cmd.ExecuteNonQuery() > 0;
    }

    private static (string? ExePath, string ExeName, string? TitleRegex, RuleMatchMode MatchMode, string? IconCachePath) ValidateAndNormalizeGame(Game game)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentException.ThrowIfNullOrWhiteSpace(game.DisplayName);

        if (game.ManualOffsetSeconds < 0)
            throw new ArgumentOutOfRangeException(nameof(game), "ManualOffsetSeconds cannot be negative.");
        if (game.InstallSizeBytes is < 0)
            throw new ArgumentOutOfRangeException(nameof(game), "InstallSizeBytes cannot be negative.");

        var (normalizedPath, normalizedExeName, titleRegex, effectiveMode) = ValidateAndNormalizeRule(
            game.ExePath,
            game.ExeName,
            game.TitleRegex,
            game.MatchMode,
            nameof(game));

        var iconCachePath = PathNormalizer.ValidateIconCachePath(game.IconCachePath);

        return (normalizedPath, normalizedExeName, titleRegex, effectiveMode, iconCachePath);
    }

    internal static (string? ExePath, string ExeName, string? TitleRegex, RuleMatchMode MatchMode) ValidateAndNormalizeRule(
        string? exePath,
        string? exeName,
        string? titleRegex,
        RuleMatchMode matchMode = RuleMatchMode.Executable,
        string paramName = "rule")
    {
        if (matchMode == RuleMatchMode.Folder)
        {
            var normalizedFolder = PathNormalizer.NormalizeFolderPath(exePath);
            if (normalizedFolder is null)
                throw new ArgumentException("A folder rule must specify a folder path.", paramName);

            var displayFolderName = PathNormalizer.NormalizeFolderDisplayName(normalizedFolder);
            return (normalizedFolder, displayFolderName, null, RuleMatchMode.Folder);
        }

        var normalizedPath = PathNormalizer.NormalizeExePath(exePath);
        var normalizedRegex = string.IsNullOrWhiteSpace(titleRegex) ? null : titleRegex;

        if (matchMode == RuleMatchMode.TitleRegex && normalizedRegex is null)
            throw new ArgumentException("A title regex rule must specify a TitleRegex pattern.", paramName);

        if (normalizedPath is null && normalizedRegex is null)
            throw new ArgumentException("A rule must specify either ExePath or TitleRegex.", paramName);

        if (normalizedRegex is not null)
            RegexValidator.Validate(normalizedRegex);

        var effectiveMode = normalizedRegex is not null ? RuleMatchMode.TitleRegex : RuleMatchMode.Executable;

        string normalizedExeName;
        if (effectiveMode == RuleMatchMode.Executable && normalizedPath is not null)
        {
            normalizedExeName = PathNormalizer.NormalizeExeName(normalizedPath);
        }
        else
        {
            var exeNameSource = !string.IsNullOrWhiteSpace(exeName) ? exeName : normalizedPath;
            if (string.IsNullOrWhiteSpace(exeNameSource))
                throw new ArgumentException("ExeName is required.", paramName);

            normalizedExeName = PathNormalizer.NormalizeExeName(exeNameSource);
        }

        return (normalizedPath, normalizedExeName, normalizedRegex, effectiveMode);
    }

    public IReadOnlyList<GameRule> GetRulesForGame(long gameId)
    {
        using var conn = OpenConnection();
        return GetRulesForGame(conn, null, gameId);
    }

    internal static List<GameRule> GetRulesForGame(SqliteConnection conn, SqliteTransaction? tx, long gameId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT Id, GameId, ExePath, ExeName, TitleRegex, MatchMode
            FROM GameRules
            WHERE GameId = @gameId
            ORDER BY Id ASC;
            """;
        cmd.Parameters.AddWithValue("@gameId", gameId);
        using var reader = cmd.ExecuteReader();
        var list = new List<GameRule>();
        while (reader.Read())
            list.Add(ReadGameRule(reader));
        return list;
    }

    public IReadOnlyList<GameRule> GetAllRules()
    {
        using var conn = OpenConnection();
        return GetAllRules(conn, null);
    }

    internal static List<GameRule> GetAllRules(SqliteConnection conn, SqliteTransaction? tx)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT Id, GameId, ExePath, ExeName, TitleRegex, MatchMode
            FROM GameRules
            ORDER BY GameId ASC, Id ASC;
            """;
        using var reader = cmd.ExecuteReader();
        var list = new List<GameRule>();
        while (reader.Read())
            list.Add(ReadGameRule(reader));
        return list;
    }

    public long AddRuleForGame(long gameId, string? exePath, string exeName, string? titleRegex, RuleMatchMode matchMode = RuleMatchMode.Executable)
    {
        var (normalizedPath, normalizedExeName, normalizedRegex, effectiveMode) = ValidateAndNormalizeRule(exePath, exeName, titleRegex, matchMode);

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);

        using (var checkGame = conn.CreateCommand())
        {
            checkGame.Transaction = tx;
            checkGame.CommandText = "SELECT 1 FROM Games WHERE Id = @gameId;";
            checkGame.Parameters.AddWithValue("@gameId", gameId);
            if (checkGame.ExecuteScalar() is null or DBNull)
                throw new KeyNotFoundException($"Game {gameId} does not exist.");
        }

        EnsureNoDuplicateRule(conn, tx, gameId, excludeRuleId: null, normalizedPath, normalizedExeName, normalizedRegex);

        long ruleId;
        using (var insertCmd = conn.CreateCommand())
        {
            insertCmd.Transaction = tx;
            insertCmd.CommandText = """
                INSERT INTO GameRules (GameId, ExePath, ExeName, TitleRegex, MatchMode)
                VALUES (@gameId, @exePath, @exeName, @titleRegex, @matchMode);
                SELECT last_insert_rowid();
                """;
            insertCmd.Parameters.AddWithValue("@gameId", gameId);
            insertCmd.Parameters.AddWithValue("@exePath", (object?)normalizedPath ?? DBNull.Value);
            insertCmd.Parameters.AddWithValue("@exeName", normalizedExeName);
            insertCmd.Parameters.AddWithValue("@titleRegex", (object?)normalizedRegex ?? DBNull.Value);
            insertCmd.Parameters.AddWithValue("@matchMode", effectiveMode.ToDbString());
            ruleId = (long)insertCmd.ExecuteScalar()!;
        }

        SyncPrimaryRuleToGame(conn, tx, gameId);
        tx.Commit();
        return ruleId;
    }

    public bool UpdateRule(GameRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var (normalizedPath, normalizedExeName, normalizedRegex, effectiveMode) = ValidateAndNormalizeRule(rule.ExePath, rule.ExeName, rule.TitleRegex, rule.MatchMode);

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);

        long gameId;
        using (var lookupCmd = conn.CreateCommand())
        {
            lookupCmd.Transaction = tx;
            lookupCmd.CommandText = "SELECT GameId FROM GameRules WHERE Id = @id;";
            lookupCmd.Parameters.AddWithValue("@id", rule.Id);
            var scalar = lookupCmd.ExecuteScalar();
            if (scalar is null or DBNull)
                return false;
            gameId = (long)scalar;
        }

        EnsureNoDuplicateRule(conn, tx, gameId, excludeRuleId: rule.Id, normalizedPath, normalizedExeName, normalizedRegex);

        using (var updateCmd = conn.CreateCommand())
        {
            updateCmd.Transaction = tx;
            updateCmd.CommandText = """
                UPDATE GameRules
                SET ExePath = @exePath,
                    ExeName = @exeName,
                    TitleRegex = @titleRegex,
                    MatchMode = @matchMode
                WHERE Id = @id;
                """;
            updateCmd.Parameters.AddWithValue("@id", rule.Id);
            updateCmd.Parameters.AddWithValue("@exePath", (object?)normalizedPath ?? DBNull.Value);
            updateCmd.Parameters.AddWithValue("@exeName", normalizedExeName);
            updateCmd.Parameters.AddWithValue("@titleRegex", (object?)normalizedRegex ?? DBNull.Value);
            updateCmd.Parameters.AddWithValue("@matchMode", effectiveMode.ToDbString());
            updateCmd.ExecuteNonQuery();
        }

        SyncPrimaryRuleToGame(conn, tx, gameId);
        tx.Commit();
        return true;
    }

    public bool DeleteRule(long ruleId)
    {
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);

        long gameId;
        using (var lookupCmd = conn.CreateCommand())
        {
            lookupCmd.Transaction = tx;
            lookupCmd.CommandText = "SELECT GameId FROM GameRules WHERE Id = @id;";
            lookupCmd.Parameters.AddWithValue("@id", ruleId);
            var scalar = lookupCmd.ExecuteScalar();
            if (scalar is null or DBNull)
                return false;
            gameId = (long)scalar;
        }

        using (var countCmd = conn.CreateCommand())
        {
            countCmd.Transaction = tx;
            countCmd.CommandText = "SELECT COUNT(*) FROM GameRules WHERE GameId = @gameId;";
            countCmd.Parameters.AddWithValue("@gameId", gameId);
            var count = (long)countCmd.ExecuteScalar()!;
            if (count <= 1)
                return false;
        }

        using (var deleteCmd = conn.CreateCommand())
        {
            deleteCmd.Transaction = tx;
            deleteCmd.CommandText = "DELETE FROM GameRules WHERE Id = @id;";
            deleteCmd.Parameters.AddWithValue("@id", ruleId);
            deleteCmd.ExecuteNonQuery();
        }

        SyncPrimaryRuleToGame(conn, tx, gameId);
        tx.Commit();
        return true;
    }

    public RelocateFolderResult RelocateGameFolder(long gameId, string newFolderPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(newFolderPath);
        var fullNewFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(newFolderPath.Trim()));
        if (!Directory.Exists(fullNewFolder))
            throw new DirectoryNotFoundException($"Destination folder does not exist: '{fullNewFolder}'.");

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);

        using (var checkGame = conn.CreateCommand())
        {
            checkGame.Transaction = tx;
            checkGame.CommandText = "SELECT 1 FROM Games WHERE Id = @gameId;";
            checkGame.Parameters.AddWithValue("@gameId", gameId);
            if (checkGame.ExecuteScalar() is null or DBNull)
                throw new KeyNotFoundException($"Game {gameId} does not exist.");
        }

        var rules = GetRulesForGame(conn, tx, gameId);
        var exeRules = rules.Where(static r => !string.IsNullOrWhiteSpace(r.ExePath)).ToList();
        if (exeRules.Count == 0)
        {
            tx.Commit();
            return new RelocateFolderResult
            {
                UpdatedRuleCount = 0,
                MissingExecutablePaths = [],
                NewPrimaryPath = null
            };
        }

        var oldRoot = DetectOldRootDirectory(exeRules, fullNewFolder);
        var missingPaths = new List<string>();
        var plannedUpdates = new List<(GameRule Rule, string NewNormalizedPath, string NewExeName)>();
        var seenDirectPaths = new HashSet<string>(StringComparer.Ordinal);

        foreach (var rule in exeRules)
        {
            var currentPath = rule.ExePath!;
            string normalizedNewPath;
            string normalizedNewExeName;

            if (rule.MatchMode == RuleMatchMode.Folder)
            {
                var normalizedOldRoot = PathNormalizer.NormalizeFolderPath(oldRoot);
                var normalizedCurrent = PathNormalizer.NormalizeFolderPath(currentPath);
                string rebasedFolder;
                if (string.Equals(normalizedOldRoot, normalizedCurrent, StringComparison.Ordinal))
                {
                    rebasedFolder = fullNewFolder;
                }
                else
                {
                    var relativeFolder = TryGetRelativeSubpath(oldRoot, currentPath);
                    rebasedFolder = relativeFolder is not null
                        ? Path.Combine(fullNewFolder, relativeFolder)
                        : fullNewFolder;
                }

                normalizedNewPath = PathNormalizer.NormalizeFolderPath(rebasedFolder)!;
                normalizedNewExeName = PathNormalizer.NormalizeFolderDisplayName(normalizedNewPath);
            }
            else
            {
                string? relativeSubpath = TryGetRelativeSubpath(oldRoot, currentPath);
                if (relativeSubpath is null)
                    continue;

                var rebasedPath = Path.Combine(fullNewFolder, relativeSubpath);
                string resolvedPath;
                if (File.Exists(rebasedPath))
                {
                    resolvedPath = rebasedPath;
                }
                else
                {
                    var foundFallback = TryFindExecutableByName(fullNewFolder, rule.ExeName, maxDepth: 4);
                    if (foundFallback is not null)
                    {
                        resolvedPath = foundFallback;
                    }
                    else
                    {
                        resolvedPath = rebasedPath;
                        missingPaths.Add(PathNormalizer.NormalizeExePath(rebasedPath)!);
                    }
                }

                normalizedNewPath = PathNormalizer.NormalizeExePath(resolvedPath)!;
                normalizedNewExeName = rule.TitleRegex is null
                    ? PathNormalizer.NormalizeExeName(normalizedNewPath)
                    : rule.ExeName;
            }

            if (rule.TitleRegex is null)
            {
                if (!seenDirectPaths.Add(normalizedNewPath))
                    throw new InvalidOperationException($"Relocation resulted in duplicate path '{normalizedNewPath}'.");

                using var conflictCmd = conn.CreateCommand();
                conflictCmd.Transaction = tx;
                conflictCmd.CommandText = """
                    SELECT GameId FROM GameRules
                    WHERE GameId != @gameId AND TitleRegex IS NULL AND ExePath = @exePath
                    LIMIT 1;
                    """;
                conflictCmd.Parameters.AddWithValue("@gameId", gameId);
                conflictCmd.Parameters.AddWithValue("@exePath", normalizedNewPath);
                if (conflictCmd.ExecuteScalar() is not null and not DBNull)
                    throw new InvalidOperationException($"Path '{normalizedNewPath}' is already tracked by another game.");
            }

            plannedUpdates.Add((rule, normalizedNewPath, normalizedNewExeName));
        }

        var updatedCount = 0;
        if (plannedUpdates.Count > 0)
        {
            // Clear direct paths on rules being updated first to avoid transient same-game unique collisions.
            foreach (var (rule, newPath, _) in plannedUpdates)
            {
                if (string.Equals(rule.ExePath, newPath, StringComparison.Ordinal))
                    continue;

                if (rule.TitleRegex is null)
                {
                    using var tempCmd = conn.CreateCommand();
                    tempCmd.Transaction = tx;
                    tempCmd.CommandText = "UPDATE GameRules SET ExePath = NULL WHERE Id = @id;";
                    tempCmd.Parameters.AddWithValue("@id", rule.Id);
                    tempCmd.ExecuteNonQuery();
                }
            }

            foreach (var (rule, newPath, newExeName) in plannedUpdates)
            {
                using var updateCmd = conn.CreateCommand();
                updateCmd.Transaction = tx;
                updateCmd.CommandText = """
                    UPDATE GameRules
                    SET ExePath = @exePath,
                        ExeName = @exeName
                    WHERE Id = @id;
                    """;
                updateCmd.Parameters.AddWithValue("@id", rule.Id);
                updateCmd.Parameters.AddWithValue("@exePath", newPath);
                updateCmd.Parameters.AddWithValue("@exeName", newExeName);
                updateCmd.ExecuteNonQuery();
                updatedCount++;
            }

            SyncPrimaryRuleToGame(conn, tx, gameId);

            using var resetSizeCmd = conn.CreateCommand();
            resetSizeCmd.Transaction = tx;
            resetSizeCmd.CommandText = """
                UPDATE Games
                SET InstallSizeBytes = NULL,
                    InstallSizeUpdatedAtUtc = NULL
                WHERE Id = @gameId;
                """;
            resetSizeCmd.Parameters.AddWithValue("@gameId", gameId);
            resetSizeCmd.ExecuteNonQuery();
        }

        string? newPrimaryPath = null;
        using (var primaryCmd = conn.CreateCommand())
        {
            primaryCmd.Transaction = tx;
            primaryCmd.CommandText = "SELECT ExePath FROM GameRules WHERE GameId = @gameId ORDER BY Id ASC LIMIT 1;";
            primaryCmd.Parameters.AddWithValue("@gameId", gameId);
            var scalar = primaryCmd.ExecuteScalar();
            if (scalar is string pathStr)
                newPrimaryPath = pathStr;
        }

        tx.Commit();
        return new RelocateFolderResult
        {
            UpdatedRuleCount = updatedCount,
            MissingExecutablePaths = missingPaths,
            NewPrimaryPath = newPrimaryPath
        };
    }

    public static long GetEffectiveSessionDurationSeconds(
        long storedDurationSeconds,
        DateTimeOffset startedAtUtc,
        bool isOpen,
        DateTimeOffset utcNow)
    {
        var stored = Math.Max(0L, storedDurationSeconds);
        if (!isOpen)
            return stored;

        var elapsed = (long)Math.Max(0, (utcNow.ToUniversalTime() - startedAtUtc.ToUniversalTime()).TotalSeconds);
        return Math.Max(stored, elapsed);
    }

    public LibrarySummary GetLibrarySummary(bool includeHidden = false, DateTimeOffset? utcNow = null)
    {
        var includeHiddenParam = includeHidden ? 1L : 0L;
        using var conn = OpenConnection();

        int gameCount = 0;
        long totalSeconds = 0;

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT
                    COUNT(*),
                    COALESCE(SUM(g.ManualOffsetSeconds + COALESCE(s.ClosedRecorded, 0)), 0)
                FROM Games g
                LEFT JOIN (
                    SELECT GameId, SUM(DurationSeconds) AS ClosedRecorded
                    FROM Sessions
                    WHERE IsOpen = 0
                    GROUP BY GameId
                ) s ON s.GameId = g.Id
                WHERE (@includeHidden = 1 OR g.IsHidden = 0);
                """;
            cmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);

            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                gameCount = (int)reader.GetInt64(0);
                totalSeconds = reader.GetInt64(1);
            }
        }

        using (var openCmd = conn.CreateCommand())
        {
            openCmd.CommandText = """
                SELECT s.StartedAtUtc, s.DurationSeconds
                FROM Sessions s
                INNER JOIN Games g ON g.Id = s.GameId
                WHERE s.IsOpen = 1
                  AND (@includeHidden = 1 OR g.IsHidden = 0);
                """;
            openCmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);

            using var reader = openCmd.ExecuteReader();
            while (reader.Read())
            {
                var startedUtc = ParseUtc(reader.GetString(0));
                var stored = reader.GetInt64(1);
                totalSeconds += utcNow.HasValue
                    ? GetEffectiveSessionDurationSeconds(stored, startedUtc, isOpen: true, utcNow.Value)
                    : Math.Max(0L, stored);
            }
        }

        return new LibrarySummary
        {
            GameCount = gameCount,
            TotalSeconds = totalSeconds
        };
    }

    private static void EnsureNoDuplicateRule(
        SqliteConnection conn,
        SqliteTransaction tx,
        long gameId,
        long? excludeRuleId,
        string? normalizedPath,
        string normalizedExeName,
        string? normalizedRegex)
    {
        if (normalizedRegex is null && normalizedPath is not null)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = excludeRuleId.HasValue
                ? "SELECT GameId FROM GameRules WHERE Id != @excludeId AND TitleRegex IS NULL AND ExePath = @exePath LIMIT 1;"
                : "SELECT GameId FROM GameRules WHERE TitleRegex IS NULL AND ExePath = @exePath LIMIT 1;";
            if (excludeRuleId.HasValue)
                cmd.Parameters.AddWithValue("@excludeId", excludeRuleId.Value);
            cmd.Parameters.AddWithValue("@exePath", normalizedPath);

            var existing = cmd.ExecuteScalar();
            if (existing is long ownerGameId)
            {
                throw new InvalidOperationException(ownerGameId == gameId
                    ? "This executable path is already tracked by this game."
                    : "This executable path is already tracked by another game.");
            }
        }
        else if (normalizedRegex is not null)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = excludeRuleId.HasValue
                ? """
                  SELECT 1 FROM GameRules
                  WHERE GameId = @gameId AND Id != @excludeId
                    AND ExeName = @exeName AND TitleRegex = @titleRegex
                    AND COALESCE(ExePath, '') = COALESCE(@exePath, '')
                  LIMIT 1;
                  """
                : """
                  SELECT 1 FROM GameRules
                  WHERE GameId = @gameId
                    AND ExeName = @exeName AND TitleRegex = @titleRegex
                    AND COALESCE(ExePath, '') = COALESCE(@exePath, '')
                  LIMIT 1;
                  """;
            cmd.Parameters.AddWithValue("@gameId", gameId);
            if (excludeRuleId.HasValue)
                cmd.Parameters.AddWithValue("@excludeId", excludeRuleId.Value);
            cmd.Parameters.AddWithValue("@exeName", normalizedExeName);
            cmd.Parameters.AddWithValue("@titleRegex", normalizedRegex);
            cmd.Parameters.AddWithValue("@exePath", (object?)normalizedPath ?? DBNull.Value);

            if (cmd.ExecuteScalar() is not null and not DBNull)
                throw new InvalidOperationException("An identical detection rule already exists for this game.");
        }
    }

    internal static void SyncPrimaryRuleToGame(SqliteConnection conn, SqliteTransaction tx, long gameId)
    {
        string? primaryExePath = null;
        string? primaryExeName = null;
        string? primaryTitleRegex = null;
        string primaryMatchMode = RuleMatchMode.Executable.ToDbString();

        using (var selectCmd = conn.CreateCommand())
        {
            selectCmd.Transaction = tx;
            selectCmd.CommandText = """
                SELECT ExePath, ExeName, TitleRegex, MatchMode
                FROM GameRules
                WHERE GameId = @gameId
                ORDER BY Id ASC
                LIMIT 1;
                """;
            selectCmd.Parameters.AddWithValue("@gameId", gameId);
            using var reader = selectCmd.ExecuteReader();
            if (!reader.Read())
                return;

            primaryExePath = reader.IsDBNull(0) ? null : reader.GetString(0);
            primaryExeName = reader.GetString(1);
            primaryTitleRegex = reader.IsDBNull(2) ? null : reader.GetString(2);
            primaryMatchMode = reader.GetString(3);
        }

        using var updateCmd = conn.CreateCommand();
        updateCmd.Transaction = tx;
        updateCmd.CommandText = """
            UPDATE Games
            SET ExePath = @exePath,
                ExeName = @exeName,
                TitleRegex = @titleRegex,
                MatchMode = @matchMode
            WHERE Id = @gameId;
            """;
        updateCmd.Parameters.AddWithValue("@gameId", gameId);
        updateCmd.Parameters.AddWithValue("@exePath", (object?)primaryExePath ?? DBNull.Value);
        updateCmd.Parameters.AddWithValue("@exeName", primaryExeName!);
        updateCmd.Parameters.AddWithValue("@titleRegex", (object?)primaryTitleRegex ?? DBNull.Value);
        updateCmd.Parameters.AddWithValue("@matchMode", primaryMatchMode);
        updateCmd.ExecuteNonQuery();
    }

    private static readonly HashSet<string> GenericBinarySubfolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "bin32", "bin64", "x64", "x86", "binaries", "win64", "win32",
        "shipping", "engine", "game", "release", "retail", "system", "launcher", "client"
    };

    private static readonly HashSet<string> ContainerStopFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Games", "GOG Games", "Program Files", "Program Files (x86)",
        "Users", "Desktop", "Downloads", "Steam", "common"
    };

    private static readonly HashSet<string> RelocateSkipDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "rbx-storage", "cache", "caches", "shadercache", "shader_cache",
        "logs", "crashdumps", "node_modules", ".git", "__pycache__", "temp", "tmp"
    };

    private static readonly EnumerationOptions RelocateEnumOptions = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    private static string DetectOldRootDirectory(List<GameRule> exeRules, string fullNewFolder)
    {
        var resolvedRoots = new List<string>(exeRules.Count);
        foreach (var rule in exeRules)
        {
            var root = rule.MatchMode == RuleMatchMode.Folder
                ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(rule.ExePath!.Trim()))
                : ResolveGameRootFromExePath(rule.ExePath!);
            if (!string.IsNullOrWhiteSpace(root))
                resolvedRoots.Add(root);
        }

        if (resolvedRoots.Count == 0)
            return Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(exeRules[0].ExePath!) ?? string.Empty);

        var candidate = resolvedRoots[0];
        for (int i = 1; i < resolvedRoots.Count; i++)
        {
            var common = GetCommonDirectoryPrefix(candidate, resolvedRoots[i]);
            if (common is not null && !IsDriveRootOrContainer(common))
                candidate = common;
        }

        var newFolderName = Path.GetFileName(fullNewFolder);
        if (!string.IsNullOrWhiteSpace(newFolderName))
        {
            var probe = candidate;
            for (int depth = 0; depth < 2; depth++)
            {
                if (string.Equals(Path.GetFileName(probe), newFolderName, StringComparison.OrdinalIgnoreCase))
                {
                    candidate = probe;
                    break;
                }

                var parent = Path.GetDirectoryName(probe);
                if (string.IsNullOrWhiteSpace(parent))
                    break;

                parent = Path.TrimEndingDirectorySeparator(parent);
                if (IsDriveRootOrContainer(parent))
                    break;

                probe = parent;
            }
        }

        return candidate;
    }

    private static string? ResolveGameRootFromExePath(string exePath)
    {
        var fullExePath = Path.GetFullPath(exePath.Trim());
        var current = Path.GetDirectoryName(fullExePath);
        if (string.IsNullOrWhiteSpace(current))
            return null;

        current = Path.TrimEndingDirectorySeparator(current);
        while (true)
        {
            var folderName = Path.GetFileName(current);
            if (string.IsNullOrWhiteSpace(folderName) || !GenericBinarySubfolders.Contains(folderName))
                break;

            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrWhiteSpace(parent))
                break;

            var trimmedParent = Path.TrimEndingDirectorySeparator(parent);
            if (IsDriveRootOrContainer(trimmedParent))
                break;

            current = trimmedParent;
        }

        return current;
    }

    private static bool IsDriveRootOrContainer(string dirPath)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(dirPath);
        var folderName = Path.GetFileName(trimmed);
        return string.IsNullOrWhiteSpace(folderName) || ContainerStopFolders.Contains(folderName);
    }

    private static string? GetCommonDirectoryPrefix(string dirA, string dirB)
    {
        var partsA = Path.TrimEndingDirectorySeparator(dirA).Split(Path.DirectorySeparatorChar);
        var partsB = Path.TrimEndingDirectorySeparator(dirB).Split(Path.DirectorySeparatorChar);
        int commonLen = 0;
        int minLen = Math.Min(partsA.Length, partsB.Length);
        while (commonLen < minLen && string.Equals(partsA[commonLen], partsB[commonLen], StringComparison.OrdinalIgnoreCase))
            commonLen++;

        if (commonLen == 0)
            return null;

        var combined = string.Join(Path.DirectorySeparatorChar, partsA.Take(commonLen));
        return combined.EndsWith(':') ? combined + Path.DirectorySeparatorChar : combined;
    }

    private static string? TryGetRelativeSubpath(string rootDir, string filePath)
    {
        var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDir));
        var normalizedFile = Path.GetFullPath(filePath);
        var prefix = normalizedRoot + Path.DirectorySeparatorChar;
        if (!normalizedFile.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return null;

        return normalizedFile[prefix.Length..];
    }

    private static string? TryFindExecutableByName(string rootFolder, string targetExeName, int maxDepth)
    {
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((rootFolder, 0));

        while (queue.Count > 0)
        {
            var (currentDir, depth) = queue.Dequeue();

            try
            {
                foreach (var file in Directory.EnumerateFiles(currentDir, "*.exe", RelocateEnumOptions))
                {
                    if (string.Equals(Path.GetFileName(file), targetExeName, StringComparison.OrdinalIgnoreCase))
                        return file;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PathTooLongException or DirectoryNotFoundException)
            {
            }

            if (depth >= maxDepth)
                continue;

            try
            {
                foreach (var subDir in Directory.EnumerateDirectories(currentDir, "*", RelocateEnumOptions))
                {
                    var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(subDir));
                    if (string.IsNullOrWhiteSpace(name) || RelocateSkipDirs.Contains(name))
                        continue;

                    queue.Enqueue((subDir, depth + 1));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PathTooLongException or DirectoryNotFoundException)
            {
            }
        }

        return null;
    }

    public bool DeleteGame(long gameId)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM Games WHERE Id = @id;";
        cmd.Parameters.AddWithValue("@id", gameId);
        return cmd.ExecuteNonQuery() > 0;
    }

    public Game? GetGameById(long gameId)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, DisplayName, ExePath, ExeName, TitleRegex, Developer,
                   ManualOffsetSeconds, Status, TagsCsv, Notes, IconCachePath, IsHidden, CreatedAtUtc,
                   InstallSizeBytes, InstallSizeUpdatedAtUtc, IsTrackingPaused, MatchMode, CompletedAtUtc
            FROM Games
            WHERE Id = @id;
            """;
        cmd.Parameters.AddWithValue("@id", gameId);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadGame(reader) : null;
    }

    public IReadOnlyList<Game> GetAllGames(bool includeHidden = true)
    {
        using var conn = OpenConnection();
        return GetAllGames(conn, null, includeHidden);
    }

    internal static List<Game> GetAllGames(SqliteConnection conn, SqliteTransaction? tx, bool includeHidden = true)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = includeHidden
            ? """
              SELECT Id, DisplayName, ExePath, ExeName, TitleRegex, Developer,
                     ManualOffsetSeconds, Status, TagsCsv, Notes, IconCachePath, IsHidden, CreatedAtUtc,
                     InstallSizeBytes, InstallSizeUpdatedAtUtc, IsTrackingPaused, MatchMode, CompletedAtUtc
              FROM Games
              ORDER BY Id ASC;
              """
            : """
              SELECT Id, DisplayName, ExePath, ExeName, TitleRegex, Developer,
                     ManualOffsetSeconds, Status, TagsCsv, Notes, IconCachePath, IsHidden, CreatedAtUtc,
                     InstallSizeBytes, InstallSizeUpdatedAtUtc, IsTrackingPaused, MatchMode, CompletedAtUtc
              FROM Games
              WHERE IsHidden = 0
              ORDER BY Id ASC;
              """;

        using var reader = cmd.ExecuteReader();
        var list = new List<Game>();
        while (reader.Read())
            list.Add(ReadGame(reader));
        return list;
    }

    public long InsertOpenSession(long gameId, DateTimeOffset startedAtUtc)
    {
        var utcStr = FormatUtc(startedAtUtc);
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);

        long sessionId;
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO Sessions (GameId, StartedAtUtc, EndedAtUtc, DurationSeconds, IsOpen, EndReason)
                VALUES (@gameId, @startedAt, @endedAt, 0, 1, NULL);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("@gameId", gameId);
            cmd.Parameters.AddWithValue("@startedAt", utcStr);
            cmd.Parameters.AddWithValue("@endedAt", utcStr);
            sessionId = (long)cmd.ExecuteScalar()!;
        }

        PromoteNoneStatusToPlaying(conn, tx, gameId);
        tx.Commit();
        return sessionId;
    }

    private static void PromoteNoneStatusToPlaying(SqliteConnection conn, SqliteTransaction tx, long gameId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            UPDATE Games
            SET Status = @playing
            WHERE Id = @gameId AND Status = @none;
            """;
        cmd.Parameters.AddWithValue("@playing", GameStatus.Playing.ToDbString());
        cmd.Parameters.AddWithValue("@none", GameStatus.None.ToDbString());
        cmd.Parameters.AddWithValue("@gameId", gameId);
        cmd.ExecuteNonQuery();
    }

    public bool CheckpointSession(long sessionId, long gameId, long durationSeconds, DateTimeOffset endedAtUtc)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE Sessions
            SET DurationSeconds = @duration,
                EndedAtUtc = @endedAt
            WHERE Id = @id AND GameId = @gameId AND IsOpen = 1;
            """;
        cmd.Parameters.AddWithValue("@id", sessionId);
        cmd.Parameters.AddWithValue("@gameId", gameId);
        cmd.Parameters.AddWithValue("@duration", durationSeconds);
        cmd.Parameters.AddWithValue("@endedAt", FormatUtc(endedAtUtc));
        return cmd.ExecuteNonQuery() > 0;
    }

    public bool CloseSession(long sessionId, long gameId, long durationSeconds, DateTimeOffset endedAtUtc, SessionEndReason endReason)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE Sessions
            SET DurationSeconds = @duration,
                EndedAtUtc = @endedAt,
                IsOpen = 0,
                EndReason = @endReason
            WHERE Id = @id AND GameId = @gameId AND IsOpen = 1;
            """;
        cmd.Parameters.AddWithValue("@id", sessionId);
        cmd.Parameters.AddWithValue("@gameId", gameId);
        cmd.Parameters.AddWithValue("@duration", durationSeconds);
        cmd.Parameters.AddWithValue("@endedAt", FormatUtc(endedAtUtc));
        cmd.Parameters.AddWithValue("@endReason", endReason.ToDbString());
        return cmd.ExecuteNonQuery() > 0;
    }

    public int RecoverOpenSessions()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE Sessions
            SET IsOpen = 0,
                EndReason = @reason
            WHERE IsOpen = 1;
            """;
        cmd.Parameters.AddWithValue("@reason", SessionEndReason.CrashRecovery.ToDbString());
        return cmd.ExecuteNonQuery();
    }

    public Session? GetSessionById(long sessionId)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, GameId, StartedAtUtc, EndedAtUtc, DurationSeconds, IsOpen, EndReason, Note
            FROM Sessions
            WHERE Id = @id;
            """;
        cmd.Parameters.AddWithValue("@id", sessionId);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadSession(reader) : null;
    }

    public IReadOnlyList<Session> GetSessionsByGameId(long gameId)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, GameId, StartedAtUtc, EndedAtUtc, DurationSeconds, IsOpen, EndReason, Note
            FROM Sessions
            WHERE GameId = @gameId
            ORDER BY Id ASC;
            """;
        cmd.Parameters.AddWithValue("@gameId", gameId);
        using var reader = cmd.ExecuteReader();
        var list = new List<Session>();
        while (reader.Read())
            list.Add(ReadSession(reader));
        return list;
    }

    public bool DeleteClosedSession(long sessionId)
    {
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM Sessions WHERE Id = @id AND IsOpen = 0;";
        cmd.Parameters.AddWithValue("@id", sessionId);
        var deleted = cmd.ExecuteNonQuery();
        tx.Commit();
        return deleted > 0;
    }

    public bool UpdateClosedSessionDuration(long sessionId, long newDurationSeconds)
    {
        if (newDurationSeconds <= 0 || newDurationSeconds > MaxManualSessionDurationSeconds)
            throw new ArgumentOutOfRangeException(nameof(newDurationSeconds), "Duration must be between 1 second and 24 hours.");

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);

        DateTimeOffset startedAtUtc;
        using (var selectCmd = conn.CreateCommand())
        {
            selectCmd.Transaction = tx;
            selectCmd.CommandText = "SELECT StartedAtUtc, IsOpen FROM Sessions WHERE Id = @id;";
            selectCmd.Parameters.AddWithValue("@id", sessionId);

            using var reader = selectCmd.ExecuteReader();
            if (!reader.Read())
                return false;

            if (reader.GetInt64(1) != 0)
                return false;

            startedAtUtc = ParseUtc(reader.GetString(0));
        }

        var endedAtUtc = startedAtUtc.AddSeconds(newDurationSeconds);

        int updated;
        using (var updateCmd = conn.CreateCommand())
        {
            updateCmd.Transaction = tx;
            updateCmd.CommandText = """
                UPDATE Sessions
                SET DurationSeconds = @duration,
                    EndedAtUtc = @endedAt
                WHERE Id = @id AND IsOpen = 0;
                """;
            updateCmd.Parameters.AddWithValue("@id", sessionId);
            updateCmd.Parameters.AddWithValue("@duration", newDurationSeconds);
            updateCmd.Parameters.AddWithValue("@endedAt", FormatUtc(endedAtUtc));
            updated = updateCmd.ExecuteNonQuery();
        }

        tx.Commit();
        return updated > 0;
    }

    public bool UpdateClosedSession(long sessionId, long newDurationSeconds, string? note)
    {
        if (newDurationSeconds <= 0 || newDurationSeconds > MaxManualSessionDurationSeconds)
            throw new ArgumentOutOfRangeException(nameof(newDurationSeconds), "Duration must be between 1 second and 24 hours.");

        var normalizedNote = NormalizeSessionNote(note);

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);

        DateTimeOffset startedAtUtc;
        using (var selectCmd = conn.CreateCommand())
        {
            selectCmd.Transaction = tx;
            selectCmd.CommandText = "SELECT StartedAtUtc, IsOpen FROM Sessions WHERE Id = @id;";
            selectCmd.Parameters.AddWithValue("@id", sessionId);

            using var reader = selectCmd.ExecuteReader();
            if (!reader.Read())
                return false;

            if (reader.GetInt64(1) != 0)
                return false;

            startedAtUtc = ParseUtc(reader.GetString(0));
        }

        var endedAtUtc = startedAtUtc.AddSeconds(newDurationSeconds);

        int updated;
        using (var updateCmd = conn.CreateCommand())
        {
            updateCmd.Transaction = tx;
            updateCmd.CommandText = """
                UPDATE Sessions
                SET DurationSeconds = @duration,
                    EndedAtUtc = @endedAt,
                    Note = @note
                WHERE Id = @id AND IsOpen = 0;
                """;
            updateCmd.Parameters.AddWithValue("@id", sessionId);
            updateCmd.Parameters.AddWithValue("@duration", newDurationSeconds);
            updateCmd.Parameters.AddWithValue("@endedAt", FormatUtc(endedAtUtc));
            updateCmd.Parameters.AddWithValue("@note", (object?)normalizedNote ?? DBNull.Value);
            updated = updateCmd.ExecuteNonQuery();
        }

        tx.Commit();
        return updated > 0;
    }

    public long AddManualSession(long gameId, DateTimeOffset startedAt, long durationSeconds, DateTimeOffset? utcNow = null, string? note = null)
    {
        if (durationSeconds <= 0 || durationSeconds > MaxManualSessionDurationSeconds)
            throw new ArgumentOutOfRangeException(nameof(durationSeconds), "Duration must be between 1 second and 24 hours.");

        var normalizedNote = NormalizeSessionNote(note);

        var startedAtUtc = startedAt.ToUniversalTime();
        var referenceUtc = (utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime();
        if (startedAtUtc > referenceUtc.Add(ManualSessionFutureTolerance))
            throw new ArgumentOutOfRangeException(nameof(startedAt), "Session start time cannot be more than 5 minutes in the future.");

        var endedAtUtc = startedAtUtc.AddSeconds(durationSeconds);

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);

        using (var checkGame = conn.CreateCommand())
        {
            checkGame.Transaction = tx;
            checkGame.CommandText = "SELECT 1 FROM Games WHERE Id = @gameId;";
            checkGame.Parameters.AddWithValue("@gameId", gameId);
            var exists = checkGame.ExecuteScalar();
            if (exists is null or DBNull)
                throw new KeyNotFoundException($"Game {gameId} does not exist.");
        }

        long sessionId;
        using (var insertCmd = conn.CreateCommand())
        {
            insertCmd.Transaction = tx;
            insertCmd.CommandText = """
                INSERT INTO Sessions (GameId, StartedAtUtc, EndedAtUtc, DurationSeconds, IsOpen, EndReason, Note)
                VALUES (@gameId, @startedAt, @endedAt, @duration, 0, @endReason, @note);
                SELECT last_insert_rowid();
                """;
            insertCmd.Parameters.AddWithValue("@gameId", gameId);
            insertCmd.Parameters.AddWithValue("@startedAt", FormatUtc(startedAtUtc));
            insertCmd.Parameters.AddWithValue("@endedAt", FormatUtc(endedAtUtc));
            insertCmd.Parameters.AddWithValue("@duration", durationSeconds);
            insertCmd.Parameters.AddWithValue("@endReason", SessionEndReason.Manual.ToDbString());
            insertCmd.Parameters.AddWithValue("@note", (object?)normalizedNote ?? DBNull.Value);
            sessionId = (long)insertCmd.ExecuteScalar()!;
        }

        PromoteNoneStatusToPlaying(conn, tx, gameId);
        tx.Commit();
        return sessionId;
    }

    internal static string? NormalizeSessionNote(string? note)
    {
        if (string.IsNullOrWhiteSpace(note))
            return null;

        var trimmed = note.Trim();
        if (trimmed.Length > MaxSessionNoteLength)
            throw new ArgumentException($"Session note cannot exceed {MaxSessionNoteLength} characters.", nameof(note));

        return trimmed;
    }

    public IReadOnlyList<Session> GetSessionsForGame(long gameId, int limit = 20, int offset = 0)
    {
        if (limit <= 0)
            throw new ArgumentOutOfRangeException(nameof(limit), "Limit must be positive.");
        if (offset < 0)
            throw new ArgumentOutOfRangeException(nameof(offset), "Offset cannot be negative.");

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, GameId, StartedAtUtc, EndedAtUtc, DurationSeconds, IsOpen, EndReason, Note
            FROM Sessions
            WHERE GameId = @gameId
            ORDER BY StartedAtUtc DESC, Id DESC
            LIMIT @limit OFFSET @offset;
            """;
        cmd.Parameters.AddWithValue("@gameId", gameId);
        cmd.Parameters.AddWithValue("@limit", limit);
        cmd.Parameters.AddWithValue("@offset", offset);
        using var reader = cmd.ExecuteReader();
        var list = new List<Session>();
        while (reader.Read())
            list.Add(ReadSession(reader));
        return list;
    }

    public IReadOnlyList<Session> GetRecentSessions(long gameId, int limit = 20) =>
        GetSessionsForGame(gameId, limit, offset: 0);

    public IReadOnlyList<GameSummary> GetGameSummaries(bool includeHidden = true, DateTimeOffset? utcNow = null)
    {
        var liveNowUtc = utcNow?.ToUniversalTime();
        using var conn = OpenConnection();

        var openSecondsByGame = new Dictionary<long, long>();
        using (var openCmd = conn.CreateCommand())
        {
            openCmd.CommandText = """
                SELECT GameId, StartedAtUtc, DurationSeconds
                FROM Sessions
                WHERE IsOpen = 1;
                """;
            using var openReader = openCmd.ExecuteReader();
            while (openReader.Read())
            {
                var gameId = openReader.GetInt64(0);
                var startedUtc = ParseUtc(openReader.GetString(1));
                var stored = openReader.GetInt64(2);
                var effective = liveNowUtc.HasValue
                    ? GetEffectiveSessionDurationSeconds(stored, startedUtc, isOpen: true, liveNowUtc.Value)
                    : Math.Max(0L, stored);
                if (openSecondsByGame.TryGetValue(gameId, out var prev))
                    openSecondsByGame[gameId] = prev + effective;
                else
                    openSecondsByGame[gameId] = effective;
            }
        }

        using var cmd = conn.CreateCommand();
        cmd.CommandText = includeHidden
            ? """
              SELECT g.Id, g.DisplayName, g.ExePath, g.ExeName, g.TitleRegex, g.Developer,
                     g.ManualOffsetSeconds, g.Status, g.TagsCsv, g.Notes, g.IconCachePath, g.IsHidden, g.CreatedAtUtc,
                     g.InstallSizeBytes, g.InstallSizeUpdatedAtUtc, g.IsTrackingPaused, g.MatchMode, g.CompletedAtUtc,
                     COALESCE(SUM(CASE WHEN s.IsOpen = 0 THEN s.DurationSeconds ELSE 0 END), 0),
                     MAX(s.EndedAtUtc),
                     COALESCE(MAX(s.IsOpen), 0)
              FROM Games g
              LEFT JOIN Sessions s ON s.GameId = g.Id
              GROUP BY g.Id
              ORDER BY g.Id ASC;
              """
            : """
              SELECT g.Id, g.DisplayName, g.ExePath, g.ExeName, g.TitleRegex, g.Developer,
                     g.ManualOffsetSeconds, g.Status, g.TagsCsv, g.Notes, g.IconCachePath, g.IsHidden, g.CreatedAtUtc,
                     g.InstallSizeBytes, g.InstallSizeUpdatedAtUtc, g.IsTrackingPaused, g.MatchMode, g.CompletedAtUtc,
                     COALESCE(SUM(CASE WHEN s.IsOpen = 0 THEN s.DurationSeconds ELSE 0 END), 0),
                     MAX(s.EndedAtUtc),
                     COALESCE(MAX(s.IsOpen), 0)
              FROM Games g
              LEFT JOIN Sessions s ON s.GameId = g.Id
              WHERE g.IsHidden = 0
              GROUP BY g.Id
              ORDER BY g.Id ASC;
              """;

        using var reader = cmd.ExecuteReader();
        var list = new List<GameSummary>();
        while (reader.Read())
        {
            var game = ReadGame(reader);
            var closedRecorded = reader.GetInt64(18);
            var isPlaying = reader.GetInt64(20) != 0;
            var openRecorded = openSecondsByGame.TryGetValue(game.Id, out var o) ? o : 0L;
            var lastPlayed = reader.IsDBNull(19) ? (DateTimeOffset?)null : ParseUtc(reader.GetString(19));
            if (isPlaying && liveNowUtc.HasValue && (!lastPlayed.HasValue || liveNowUtc.Value > lastPlayed.Value))
                lastPlayed = liveNowUtc.Value;

            list.Add(new GameSummary
            {
                Game = game,
                RecordedSeconds = closedRecorded + openRecorded,
                LastPlayedUtc = lastPlayed,
                IsCurrentlyPlaying = isPlaying
            });
        }

        return list;
    }

    public GameDetailStats GetGameDetailStats(long gameId, DateTimeOffset utcNow)
    {
        var nowUtc = utcNow.ToUniversalTime();
        var cutoff7 = nowUtc.AddDays(-7);
        var cutoff30 = nowUtc.AddDays(-30);

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT StartedAtUtc, EndedAtUtc, DurationSeconds, IsOpen
            FROM Sessions
            WHERE GameId = @gameId;
            """;
        cmd.Parameters.AddWithValue("@gameId", gameId);

        long recorded = 0;
        DateTimeOffset? firstPlayedUtc = null;
        DateTimeOffset? lastPlayedUtc = null;
        int count = 0;
        long longest = 0;
        long last7 = 0;
        long last30 = 0;
        bool isPlaying = false;

        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                var startedAtUtc = ParseUtc(reader.GetString(0));
                var endedAtUtc = ParseUtc(reader.GetString(1));
                var storedDuration = reader.GetInt64(2);
                var isOpen = reader.GetInt64(3) != 0;

                var effectiveDuration = GetEffectiveSessionDurationSeconds(storedDuration, startedAtUtc, isOpen, nowUtc);
                var effectiveEndedUtc = isOpen && nowUtc > endedAtUtc ? nowUtc : endedAtUtc;

                recorded += effectiveDuration;
                count++;
                if (effectiveDuration > longest)
                    longest = effectiveDuration;
                if (!firstPlayedUtc.HasValue || startedAtUtc < firstPlayedUtc.Value)
                    firstPlayedUtc = startedAtUtc;
                if (!lastPlayedUtc.HasValue || effectiveEndedUtc > lastPlayedUtc.Value)
                    lastPlayedUtc = effectiveEndedUtc;
                if (effectiveEndedUtc >= cutoff7)
                    last7 += effectiveDuration;
                if (effectiveEndedUtc >= cutoff30)
                    last30 += effectiveDuration;
                if (isOpen)
                    isPlaying = true;
            }
        }

        var isPossibleBootstrapper = EvaluatePossibleBootstrapper(conn, gameId);

        return new GameDetailStats
        {
            RecordedSeconds = recorded,
            FirstPlayedUtc = firstPlayedUtc,
            LastPlayedUtc = lastPlayedUtc,
            SessionCount = count,
            AverageSessionSeconds = count > 0 ? recorded / count : 0,
            LongestSessionSeconds = longest,
            Last7DaysSeconds = last7,
            Last30DaysSeconds = last30,
            IsCurrentlyPlaying = isPlaying,
            IsPossibleBootstrapper = isPossibleBootstrapper
        };
    }

    private static bool EvaluatePossibleBootstrapper(SqliteConnection conn, long gameId)
    {
        var normalReason = SessionEndReason.Normal.ToDbString();

        using (var aggCmd = conn.CreateCommand())
        {
            aggCmd.CommandText = """
                SELECT COUNT(*), COALESCE(MAX(DurationSeconds), 0)
                FROM Sessions
                WHERE GameId = @gameId AND IsOpen = 0 AND EndReason = @normal;
                """;
            aggCmd.Parameters.AddWithValue("@gameId", gameId);
            aggCmd.Parameters.AddWithValue("@normal", normalReason);

            using var reader = aggCmd.ExecuteReader();
            if (!reader.Read())
                return false;

            var normalCount = reader.GetInt64(0);
            var maxNormalDuration = reader.GetInt64(1);
            if (normalCount < 3 || maxNormalDuration >= 120)
                return false;
        }

        using var recentCmd = conn.CreateCommand();
        recentCmd.CommandText = """
            SELECT DurationSeconds
            FROM Sessions
            WHERE GameId = @gameId AND IsOpen = 0 AND EndReason = @normal
            ORDER BY StartedAtUtc DESC, Id DESC
            LIMIT 3;
            """;
        recentCmd.Parameters.AddWithValue("@gameId", gameId);
        recentCmd.Parameters.AddWithValue("@normal", normalReason);

        int checkedCount = 0;
        using var recentReader = recentCmd.ExecuteReader();
        while (recentReader.Read())
        {
            checkedCount++;
            if (recentReader.GetInt64(0) >= 20)
                return false;
        }

        return checkedCount == 3;
    }

    public GlobalOverviewStats GetGlobalOverviewStats(
        bool includeHidden = false,
        DateTimeOffset? utcNow = null,
        TimeZoneInfo? localTimeZone = null)
    {
        var nowUtc = (utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var cutoff7 = nowUtc.AddDays(-7);
        var cutoff30 = nowUtc.AddDays(-30);
        var includeHiddenParam = includeHidden ? 1L : 0L;

        using var conn = OpenConnection();

        long totalManualOffset = 0;
        var gameTotals = new Dictionary<long, long>();

        using (var gamesCmd = conn.CreateCommand())
        {
            gamesCmd.CommandText = """
                SELECT Id, ManualOffsetSeconds
                FROM Games
                WHERE (@includeHidden = 1 OR IsHidden = 0);
                """;
            gamesCmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);

            using var reader = gamesCmd.ExecuteReader();
            while (reader.Read())
            {
                var gameId = reader.GetInt64(0);
                var offset = reader.GetInt64(1);
                totalManualOffset += offset;
                gameTotals[gameId] = offset;
            }
        }

        long totalRecorded = 0;
        int totalSessionCount = 0;
        long last7Seconds = 0;
        long last30Seconds = 0;
        var activeDays = new HashSet<DateOnly>();

        using (var sessCmd = conn.CreateCommand())
        {
            sessCmd.CommandText = """
                SELECT s.GameId, s.StartedAtUtc, s.EndedAtUtc, s.DurationSeconds, s.IsOpen
                FROM Sessions s
                INNER JOIN Games g ON g.Id = s.GameId
                WHERE (@includeHidden = 1 OR g.IsHidden = 0);
                """;
            sessCmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);

            using var reader = sessCmd.ExecuteReader();
            while (reader.Read())
            {
                var gameId = reader.GetInt64(0);
                var startedAtUtc = ParseUtc(reader.GetString(1));
                var endedAtUtc = ParseUtc(reader.GetString(2));
                var storedDuration = reader.GetInt64(3);
                var isOpen = reader.GetInt64(4) != 0;

                var duration = GetEffectiveSessionDurationSeconds(storedDuration, startedAtUtc, isOpen, nowUtc);
                var effectiveEndedUtc = isOpen && nowUtc > endedAtUtc ? nowUtc : endedAtUtc;

                totalRecorded += duration;
                totalSessionCount++;
                if (gameTotals.TryGetValue(gameId, out var prevTotal))
                    gameTotals[gameId] = prevTotal + duration;

                if (effectiveEndedUtc >= cutoff30)
                {
                    if (effectiveEndedUtc >= cutoff7)
                        last7Seconds += duration;

                    last30Seconds += duration;
                    var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(startedAtUtc, tz).DateTime);
                    activeDays.Add(localDate);
                }
            }
        }

        int playedGamesCount = 0;
        foreach (var total in gameTotals.Values)
        {
            if (total > 0)
                playedGamesCount++;
        }

        return new GlobalOverviewStats
        {
            TotalRecordedSeconds = totalRecorded,
            TotalManualOffsetSeconds = totalManualOffset,
            Last7DaysSeconds = last7Seconds,
            Last30DaysSeconds = last30Seconds,
            TotalSessionCount = totalSessionCount,
            ActiveDaysLast30Days = activeDays.Count,
            PlayedGamesCount = playedGamesCount
        };
    }

    public IReadOnlyList<DailyActivityPoint> GetDailyActivity(
        DateOnly startDateLocal,
        DateOnly endDateLocal,
        bool includeHidden = false,
        TimeZoneInfo? localTimeZone = null,
        DateTimeOffset? utcNow = null)
    {
        if (endDateLocal < startDateLocal)
            throw new ArgumentException("endDateLocal cannot be earlier than startDateLocal.", nameof(endDateLocal));

        var liveNowUtc = utcNow?.ToUniversalTime();
        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var includeHiddenParam = includeHidden ? 1L : 0L;
        var startBoundUtc = new DateTimeOffset(startDateLocal.AddDays(-1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var endBoundUtc = new DateTimeOffset(endDateLocal.AddDays(2).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

        var totalsByDate = new Dictionary<DateOnly, (long Seconds, int Count)>();

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT s.StartedAtUtc, s.DurationSeconds, s.IsOpen
            FROM Sessions s
            INNER JOIN Games g ON g.Id = s.GameId
            WHERE (@includeHidden = 1 OR g.IsHidden = 0)
              AND s.StartedAtUtc >= @startBound
              AND s.StartedAtUtc < @endBound;
            """;
        cmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);
        cmd.Parameters.AddWithValue("@startBound", FormatUtc(startBoundUtc));
        cmd.Parameters.AddWithValue("@endBound", FormatUtc(endBoundUtc));

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var startedAtUtc = ParseUtc(reader.GetString(0));
            var storedDuration = reader.GetInt64(1);
            var isOpen = reader.GetInt64(2) != 0;
            var duration = liveNowUtc.HasValue
                ? GetEffectiveSessionDurationSeconds(storedDuration, startedAtUtc, isOpen, liveNowUtc.Value)
                : Math.Max(0L, storedDuration);
            var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(startedAtUtc, tz).DateTime);
            if (localDate < startDateLocal || localDate > endDateLocal)
                continue;

            if (totalsByDate.TryGetValue(localDate, out var acc))
                totalsByDate[localDate] = (acc.Seconds + duration, acc.Count + 1);
            else
                totalsByDate[localDate] = (duration, 1);
        }

        var dayCount = endDateLocal.DayNumber - startDateLocal.DayNumber + 1;
        var result = new List<DailyActivityPoint>(dayCount);
        for (int i = 0; i < dayCount; i++)
        {
            var date = startDateLocal.AddDays(i);
            if (totalsByDate.TryGetValue(date, out var acc))
            {
                result.Add(new DailyActivityPoint
                {
                    Date = date,
                    TotalSeconds = acc.Seconds,
                    SessionCount = acc.Count
                });
            }
            else
            {
                result.Add(new DailyActivityPoint
                {
                    Date = date,
                    TotalSeconds = 0,
                    SessionCount = 0
                });
            }
        }

        return result;
    }

    public IReadOnlyList<TopGameEntry> GetTopGamesByPeriod(
        TimeframePeriod period,
        int limit = 10,
        bool includeHidden = false,
        DateTimeOffset? utcNow = null)
    {
        if (limit <= 0)
            throw new ArgumentOutOfRangeException(nameof(limit), "Limit must be positive.");

        var nowUtc = (utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var includeHiddenParam = includeHidden ? 1L : 0L;
        var cutoff = period == TimeframePeriod.Last7Days
            ? nowUtc.AddDays(-7)
            : period == TimeframePeriod.Last30Days
                ? nowUtc.AddDays(-30)
                : DateTimeOffset.MinValue;

        using var conn = OpenConnection();

        var totalsByGame = new Dictionary<long, (string Name, string? Icon, long Duration, int Sessions)>();

        if (period == TimeframePeriod.AllTime)
        {
            using var gamesCmd = conn.CreateCommand();
            gamesCmd.CommandText = """
                SELECT Id, DisplayName, IconCachePath, ManualOffsetSeconds
                FROM Games
                WHERE (@includeHidden = 1 OR IsHidden = 0);
                """;
            gamesCmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);

            using var gReader = gamesCmd.ExecuteReader();
            while (gReader.Read())
            {
                totalsByGame[gReader.GetInt64(0)] = (
                    gReader.GetString(1),
                    gReader.IsDBNull(2) ? null : gReader.GetString(2),
                    gReader.GetInt64(3),
                    0);
            }
        }

        using (var sessCmd = conn.CreateCommand())
        {
            sessCmd.CommandText = """
                SELECT g.Id, g.DisplayName, g.IconCachePath, s.StartedAtUtc, s.EndedAtUtc, s.DurationSeconds, s.IsOpen
                FROM Sessions s
                INNER JOIN Games g ON g.Id = s.GameId
                WHERE (@includeHidden = 1 OR g.IsHidden = 0);
                """;
            sessCmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);

            using var reader = sessCmd.ExecuteReader();
            while (reader.Read())
            {
                var gameId = reader.GetInt64(0);
                var name = reader.GetString(1);
                var icon = reader.IsDBNull(2) ? null : reader.GetString(2);
                var startedUtc = ParseUtc(reader.GetString(3));
                var endedUtc = ParseUtc(reader.GetString(4));
                var stored = reader.GetInt64(5);
                var isOpen = reader.GetInt64(6) != 0;

                var effectiveEndedUtc = isOpen && nowUtc > endedUtc ? nowUtc : endedUtc;
                if (period != TimeframePeriod.AllTime && effectiveEndedUtc < cutoff)
                    continue;

                var duration = GetEffectiveSessionDurationSeconds(stored, startedUtc, isOpen, nowUtc);
                if (totalsByGame.TryGetValue(gameId, out var acc))
                    totalsByGame[gameId] = (acc.Name, acc.Icon, acc.Duration + duration, acc.Sessions + 1);
                else
                    totalsByGame[gameId] = (name, icon, duration, 1);
            }
        }

        var ranked = totalsByGame
            .Where(static kvp => kvp.Value.Duration > 0)
            .OrderByDescending(static kvp => kvp.Value.Duration)
            .ThenBy(static kvp => kvp.Value.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        long totalPeriodDuration = 0;
        foreach (var kvp in ranked)
            totalPeriodDuration += kvp.Value.Duration;

        var result = new List<TopGameEntry>(Math.Min(limit, ranked.Count));
        for (int i = 0; i < ranked.Count && i < limit; i++)
        {
            var kvp = ranked[i];
            result.Add(new TopGameEntry
            {
                GameId = kvp.Key,
                DisplayName = kvp.Value.Name,
                IconCachePath = kvp.Value.Icon,
                DurationSeconds = kvp.Value.Duration,
                SessionCount = kvp.Value.Sessions,
                ShareRatio = totalPeriodDuration > 0 ? (double)kvp.Value.Duration / totalPeriodDuration : 0.0
            });
        }

        return result;
    }

    public IReadOnlyList<RecentActivityEntry> GetRecentSessionsAcrossGames(
        int limit = 15,
        bool includeHidden = false)
    {
        if (limit <= 0)
            throw new ArgumentOutOfRangeException(nameof(limit), "Limit must be positive.");

        var includeHiddenParam = includeHidden ? 1L : 0L;

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT s.Id, s.GameId, g.DisplayName, s.StartedAtUtc, s.DurationSeconds, s.IsOpen, s.EndReason
            FROM Sessions s
            INNER JOIN Games g ON g.Id = s.GameId
            WHERE (@includeHidden = 1 OR g.IsHidden = 0)
            ORDER BY s.StartedAtUtc DESC, s.Id DESC
            LIMIT @limit;
            """;
        cmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);
        cmd.Parameters.AddWithValue("@limit", limit);

        using var reader = cmd.ExecuteReader();
        var list = new List<RecentActivityEntry>();
        while (reader.Read())
        {
            list.Add(new RecentActivityEntry
            {
                SessionId = reader.GetInt64(0),
                GameId = reader.GetInt64(1),
                GameName = reader.GetString(2),
                StartedAtUtc = ParseUtc(reader.GetString(3)),
                DurationSeconds = reader.GetInt64(4),
                IsOpen = reader.GetInt64(5) != 0,
                EndReason = reader.IsDBNull(6) ? null : EnumStorage.ParseSessionEndReason(reader.GetString(6))
            });
        }

        return list;
    }

    private static readonly DayOfWeek[] OrderedWeekdays =
    [
        DayOfWeek.Monday,
        DayOfWeek.Tuesday,
        DayOfWeek.Wednesday,
        DayOfWeek.Thursday,
        DayOfWeek.Friday,
        DayOfWeek.Saturday,
        DayOfWeek.Sunday
    ];

    public AvailableRecapPeriods GetAvailableRecapPeriods(
        bool includeHidden = false,
        DateTimeOffset? utcNow = null,
        TimeZoneInfo? localTimeZone = null)
    {
        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var nowLocal = TimeZoneInfo.ConvertTime((utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime(), tz);
        var years = new HashSet<int> { nowLocal.Year };
        var months = new HashSet<RecapMonthKey> { new(nowLocal.Year, nowLocal.Month) };
        var includeHiddenParam = includeHidden ? 1L : 0L;

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT s.StartedAtUtc
            FROM Sessions s
            INNER JOIN Games g ON g.Id = s.GameId
            WHERE (@includeHidden = 1 OR g.IsHidden = 0);
            """;
        cmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var startedUtc = ParseUtc(reader.GetString(0));
            var localDt = TimeZoneInfo.ConvertTime(startedUtc, tz).DateTime;
            years.Add(localDt.Year);
            months.Add(new RecapMonthKey(localDt.Year, localDt.Month));
        }

        return new AvailableRecapPeriods
        {
            Years = years.OrderByDescending(static y => y).ToList(),
            Months = months
                .OrderByDescending(static m => m.Year)
                .ThenByDescending(static m => m.Month)
                .ToList()
        };
    }

    public PeriodRecap GetPeriodRecap(
        DateOnly startDateLocal,
        DateOnly endDateLocal,
        bool includeHidden = false,
        TimeZoneInfo? localTimeZone = null,
        DateTimeOffset? utcNow = null)
    {
        if (endDateLocal < startDateLocal)
            throw new ArgumentException("endDateLocal cannot be earlier than startDateLocal.", nameof(endDateLocal));

        var liveNowUtc = utcNow?.ToUniversalTime();
        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var includeHiddenParam = includeHidden ? 1L : 0L;
        var totalDaysInPeriod = endDateLocal.DayNumber - startDateLocal.DayNumber + 1;
        var startBoundUtc = new DateTimeOffset(startDateLocal.AddDays(-1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var endBoundUtc = new DateTimeOffset(endDateLocal.AddDays(2).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

        long totalSeconds = 0;
        int sessionCount = 0;
        long longestSessionSeconds = 0;
        long? longestSessionGameId = null;
        string? longestSessionGameName = null;
        DateOnly? longestSessionDateLocal = null;

        var dailySeconds = new Dictionary<DateOnly, long>();
        var weekdayTotals = new Dictionary<DayOfWeek, (long Seconds, int Count)>(7);
        foreach (var dow in OrderedWeekdays)
            weekdayTotals[dow] = (0, 0);

        var hourlyTotals = new (long Seconds, int Count)[24];
        var gameTotals = new Dictionary<long, (string DisplayName, string? IconCachePath, long Seconds, int Count)>();

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT s.GameId, g.DisplayName, g.IconCachePath, s.StartedAtUtc, s.DurationSeconds, s.IsOpen
            FROM Sessions s
            INNER JOIN Games g ON g.Id = s.GameId
            WHERE (@includeHidden = 1 OR g.IsHidden = 0)
              AND s.StartedAtUtc >= @startBound
              AND s.StartedAtUtc < @endBound
            ORDER BY s.StartedAtUtc ASC, s.Id ASC;
            """;
        cmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);
        cmd.Parameters.AddWithValue("@startBound", FormatUtc(startBoundUtc));
        cmd.Parameters.AddWithValue("@endBound", FormatUtc(endBoundUtc));

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var gameId = reader.GetInt64(0);
            var gameName = reader.GetString(1);
            var iconPath = reader.IsDBNull(2) ? null : reader.GetString(2);
            var startedUtc = ParseUtc(reader.GetString(3));
            var storedDuration = reader.GetInt64(4);
            var isOpen = reader.GetInt64(5) != 0;
            var duration = liveNowUtc.HasValue
                ? GetEffectiveSessionDurationSeconds(storedDuration, startedUtc, isOpen, liveNowUtc.Value)
                : Math.Max(0L, storedDuration);

            var localDt = TimeZoneInfo.ConvertTime(startedUtc, tz).DateTime;
            var localDate = DateOnly.FromDateTime(localDt);
            if (localDate < startDateLocal || localDate > endDateLocal)
                continue;

            totalSeconds += duration;
            sessionCount++;

            if (duration > longestSessionSeconds || (longestSessionGameId is null && duration >= 0))
            {
                longestSessionSeconds = duration;
                longestSessionGameId = gameId;
                longestSessionGameName = gameName;
                longestSessionDateLocal = localDate;
            }

            if (dailySeconds.TryGetValue(localDate, out var existingDay))
                dailySeconds[localDate] = existingDay + duration;
            else
                dailySeconds[localDate] = duration;

            var dow = localDate.DayOfWeek;
            var wd = weekdayTotals[dow];
            weekdayTotals[dow] = (wd.Seconds + duration, wd.Count + 1);

            var hour = localDt.Hour;
            var ht = hourlyTotals[hour];
            hourlyTotals[hour] = (ht.Seconds + duration, ht.Count + 1);

            if (gameTotals.TryGetValue(gameId, out var gt))
                gameTotals[gameId] = (gt.DisplayName, gt.IconCachePath, gt.Seconds + duration, gt.Count + 1);
            else
                gameTotals[gameId] = (gameName, iconPath, duration, 1);
        }

        var activeDates = new List<DateOnly>();
        DateOnly? peakDayDateLocal = null;
        long peakDaySeconds = 0;

        foreach (var kvp in dailySeconds.OrderBy(static k => k.Key))
        {
            if (kvp.Value <= 0)
                continue;

            activeDates.Add(kvp.Key);
            if (kvp.Value > peakDaySeconds)
            {
                peakDaySeconds = kvp.Value;
                peakDayDateLocal = kvp.Key;
            }
        }

        int longestStreakDays = 0;
        int currentStreak = 0;
        for (int i = 0; i < activeDates.Count; i++)
        {
            if (i == 0 || activeDates[i].DayNumber == activeDates[i - 1].DayNumber + 1)
                currentStreak++;
            else
                currentStreak = 1;

            if (currentStreak > longestStreakDays)
                longestStreakDays = currentStreak;
        }

        long maxWeekdaySeconds = 0;
        foreach (var dow in OrderedWeekdays)
        {
            if (weekdayTotals[dow].Seconds > maxWeekdaySeconds)
                maxWeekdaySeconds = weekdayTotals[dow].Seconds;
        }

        var breakdown = new List<WeekdayActivityEntry>(7);
        foreach (var dow in OrderedWeekdays)
        {
            var (sec, cnt) = weekdayTotals[dow];
            breakdown.Add(new WeekdayActivityEntry
            {
                DayOfWeek = dow,
                TotalSeconds = sec,
                SessionCount = cnt,
                ShareRatio = totalSeconds > 0 ? (double)sec / totalSeconds : 0.0,
                RelativeBarRatio = maxWeekdaySeconds > 0 ? (double)sec / maxWeekdaySeconds : 0.0
            });
        }

        long maxHourlySeconds = 0;
        int? peakHour = null;
        for (int h = 0; h < 24; h++)
        {
            if (hourlyTotals[h].Seconds > maxHourlySeconds)
            {
                maxHourlySeconds = hourlyTotals[h].Seconds;
                peakHour = h;
            }
        }

        var hourlyBreakdown = new List<HourlyActivityEntry>(24);
        for (int h = 0; h < 24; h++)
        {
            var (sec, cnt) = hourlyTotals[h];
            hourlyBreakdown.Add(new HourlyActivityEntry
            {
                Hour = h,
                TotalSeconds = sec,
                SessionCount = cnt,
                RelativeBarRatio = maxHourlySeconds > 0 ? (double)sec / maxHourlySeconds : 0.0
            });
        }

        var topGames = gameTotals
            .Where(static kvp => kvp.Value.Seconds > 0)
            .OrderByDescending(static kvp => kvp.Value.Seconds)
            .ThenBy(static kvp => kvp.Value.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Take(10)
            .Select(kvp => new TopGameEntry
            {
                GameId = kvp.Key,
                DisplayName = kvp.Value.DisplayName,
                IconCachePath = kvp.Value.IconCachePath,
                DurationSeconds = kvp.Value.Seconds,
                SessionCount = kvp.Value.Count,
                ShareRatio = totalSeconds > 0 ? (double)kvp.Value.Seconds / totalSeconds : 0.0
            })
            .ToList();

        return new PeriodRecap
        {
            StartDateLocal = startDateLocal,
            EndDateLocal = endDateLocal,
            TotalSeconds = totalSeconds,
            SessionCount = sessionCount,
            ActiveDays = activeDates.Count,
            TotalDaysInPeriod = totalDaysInPeriod,
            AverageSessionSeconds = sessionCount > 0 ? totalSeconds / sessionCount : 0,
            LongestSessionSeconds = longestSessionSeconds,
            LongestSessionGameId = longestSessionGameId,
            LongestSessionGameName = longestSessionGameName,
            LongestSessionDateLocal = longestSessionDateLocal,
            LongestStreakDays = longestStreakDays,
            PeakDayDateLocal = peakDayDateLocal,
            PeakDaySeconds = peakDaySeconds,
            DayOfWeekBreakdown = breakdown,
            HourlyBreakdown = hourlyBreakdown,
            PeakHour = peakHour,
            TopGames = topGames
        };
    }

    public IReadOnlyList<Session> GetOpenSessions()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, GameId, StartedAtUtc, EndedAtUtc, DurationSeconds, IsOpen, EndReason, Note
            FROM Sessions
            WHERE IsOpen = 1
            ORDER BY Id ASC;
            """;
        using var reader = cmd.ExecuteReader();
        var list = new List<Session>();
        while (reader.Read())
            list.Add(ReadSession(reader));
        return list;
    }

    public IReadOnlyList<Session> GetAllSessions()
    {
        using var conn = OpenConnection();
        return GetAllSessions(conn, null);
    }

    internal static List<Session> GetAllSessions(SqliteConnection conn, SqliteTransaction? tx)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT Id, GameId, StartedAtUtc, EndedAtUtc, DurationSeconds, IsOpen, EndReason, Note
            FROM Sessions
            ORDER BY Id ASC;
            """;
        using var reader = cmd.ExecuteReader();
        var list = new List<Session>();
        while (reader.Read())
            list.Add(ReadSession(reader));
        return list;
    }

    public void MergeGame(long sourceGameId, long targetGameId)
    {
        if (sourceGameId == targetGameId)
            throw new ArgumentException("Source and target game IDs must differ.");

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);

        long sourceOffset;
        using (var checkSource = conn.CreateCommand())
        {
            checkSource.Transaction = tx;
            checkSource.CommandText = "SELECT ManualOffsetSeconds FROM Games WHERE Id = @id;";
            checkSource.Parameters.AddWithValue("@id", sourceGameId);
            var scalar = checkSource.ExecuteScalar();
            if (scalar is null or DBNull)
                throw new KeyNotFoundException($"Source game {sourceGameId} does not exist.");
            sourceOffset = (long)scalar;
        }

        using (var checkTarget = conn.CreateCommand())
        {
            checkTarget.Transaction = tx;
            checkTarget.CommandText = "SELECT 1 FROM Games WHERE Id = @id;";
            checkTarget.Parameters.AddWithValue("@id", targetGameId);
            var scalar = checkTarget.ExecuteScalar();
            if (scalar is null or DBNull)
                throw new KeyNotFoundException($"Target game {targetGameId} does not exist.");
        }

        using (var moveSessions = conn.CreateCommand())
        {
            moveSessions.Transaction = tx;
            moveSessions.CommandText = "UPDATE Sessions SET GameId = @targetId WHERE GameId = @sourceId;";
            moveSessions.Parameters.AddWithValue("@sourceId", sourceGameId);
            moveSessions.Parameters.AddWithValue("@targetId", targetGameId);
            moveSessions.ExecuteNonQuery();
        }

        using (var addOffset = conn.CreateCommand())
        {
            addOffset.Transaction = tx;
            addOffset.CommandText = """
                UPDATE Games
                SET ManualOffsetSeconds = ManualOffsetSeconds + @sourceOffset
                WHERE Id = @targetId;
                """;
            addOffset.Parameters.AddWithValue("@sourceOffset", sourceOffset);
            addOffset.Parameters.AddWithValue("@targetId", targetGameId);
            addOffset.ExecuteNonQuery();
        }

        using (var deleteSource = conn.CreateCommand())
        {
            deleteSource.Transaction = tx;
            deleteSource.CommandText = "DELETE FROM Games WHERE Id = @sourceId;";
            deleteSource.Parameters.AddWithValue("@sourceId", sourceGameId);
            deleteSource.ExecuteNonQuery();
        }

        tx.Commit();
    }

    public DatabaseDiagnostics GetDatabaseDiagnostics()
    {
        using var conn = OpenConnection();

        var schemaVersion = GetSchemaVersion(conn, null);

        string journalMode;
        using (var jmCmd = conn.CreateCommand())
        {
            jmCmd.CommandText = "PRAGMA journal_mode;";
            journalMode = Convert.ToString(jmCmd.ExecuteScalar(), CultureInfo.InvariantCulture) ?? "unknown";
        }

        int totalGames = 0;
        int activeTrackedGames = 0;
        int pausedGames = 0;
        int hiddenGames = 0;
        using (var gamesCmd = conn.CreateCommand())
        {
            gamesCmd.CommandText = """
                SELECT
                    COUNT(*),
                    COALESCE(SUM(CASE WHEN IsTrackingPaused = 0 THEN 1 ELSE 0 END), 0),
                    COALESCE(SUM(CASE WHEN IsTrackingPaused != 0 THEN 1 ELSE 0 END), 0),
                    COALESCE(SUM(CASE WHEN IsHidden != 0 THEN 1 ELSE 0 END), 0)
                FROM Games;
                """;
            using var reader = gamesCmd.ExecuteReader();
            if (reader.Read())
            {
                totalGames = (int)reader.GetInt64(0);
                activeTrackedGames = (int)reader.GetInt64(1);
                pausedGames = (int)reader.GetInt64(2);
                hiddenGames = (int)reader.GetInt64(3);
            }
        }

        int totalSessions = 0;
        int openSessions = 0;
        using (var sessCmd = conn.CreateCommand())
        {
            sessCmd.CommandText = """
                SELECT
                    COUNT(*),
                    COALESCE(SUM(CASE WHEN IsOpen != 0 THEN 1 ELSE 0 END), 0)
                FROM Sessions;
                """;
            using var reader = sessCmd.ExecuteReader();
            if (reader.Read())
            {
                totalSessions = (int)reader.GetInt64(0);
                openSessions = (int)reader.GetInt64(1);
            }
        }

        return new DatabaseDiagnostics
        {
            DatabasePath = DatabasePath,
            DatabaseSizeBytes = TryGetFileLength(DatabasePath),
            WalSizeBytes = TryGetFileLength(DatabasePath + "-wal"),
            ShmSizeBytes = TryGetFileLength(DatabasePath + "-shm"),
            SchemaVersion = schemaVersion,
            JournalMode = journalMode,
            TotalGames = totalGames,
            ActiveTrackedGames = activeTrackedGames,
            PausedGames = pausedGames,
            HiddenGames = hiddenGames,
            TotalSessions = totalSessions,
            OpenSessions = openSessions
        };
    }

    public DatabaseOptimizationResult OptimizeDatabase()
    {
        var bytesBefore = GetTotalDatabaseBytes();
        try
        {
            using (var conn = OpenConnection())
            {
                using (var checkpointCmd = conn.CreateCommand())
                {
                    checkpointCmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                    checkpointCmd.ExecuteNonQuery();
                }

                using (var vacuumCmd = conn.CreateCommand())
                {
                    vacuumCmd.CommandText = "VACUUM;";
                    vacuumCmd.ExecuteNonQuery();
                }

                using (var postCheckpointCmd = conn.CreateCommand())
                {
                    postCheckpointCmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                    postCheckpointCmd.ExecuteNonQuery();
                }
            }

            var bytesAfter = GetTotalDatabaseBytes();
            var saved = Math.Max(0L, bytesBefore - bytesAfter);
            return new DatabaseOptimizationResult
            {
                Success = true,
                Message = saved > 0
                    ? $"Optimized (saved {FormatCompactBytes(saved)})."
                    : "Database optimized (already compact).",
                BytesBefore = bytesBefore,
                BytesAfter = bytesAfter,
                SavedBytes = saved
            };
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6)
        {
            var bytesAfter = GetTotalDatabaseBytes();
            return new DatabaseOptimizationResult
            {
                Success = false,
                Message = "Database is currently busy (background checkpoint). Try again shortly.",
                BytesBefore = bytesBefore,
                BytesAfter = bytesAfter,
                SavedBytes = 0
            };
        }
        catch (SqliteException ex)
        {
            var bytesAfter = GetTotalDatabaseBytes();
            return new DatabaseOptimizationResult
            {
                Success = false,
                Message = $"Optimization failed: {ex.Message}",
                BytesBefore = bytesBefore,
                BytesAfter = bytesAfter,
                SavedBytes = 0
            };
        }
    }

    private long GetTotalDatabaseBytes() =>
        TryGetFileLength(DatabasePath) +
        TryGetFileLength(DatabasePath + "-wal") +
        TryGetFileLength(DatabasePath + "-shm");

    private static string FormatCompactBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double value = Math.Max(0, bytes);
        int unitIndex = 0;
        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        return unitIndex == 0
            ? $"{(long)value} B"
            : $"{value.ToString("0.#", CultureInfo.InvariantCulture)} {units[unitIndex]}";
    }

    private static long TryGetFileLength(string path)
    {
        try
        {
            return File.Exists(path) ? new FileInfo(path).Length : 0;
        }
        catch
        {
            return 0;
        }
    }

    internal static void BindGameParameters(
        SqliteCommand cmd,
        Game game,
        string? normalizedPath,
        string normalizedExeName,
        string? titleRegex,
        RuleMatchMode matchMode,
        string? iconCachePath,
        DateTimeOffset? createdAtUtc,
        DateTimeOffset? completedAtUtc)
    {
        cmd.Parameters.AddWithValue("@displayName", game.DisplayName);
        cmd.Parameters.AddWithValue("@exePath", (object?)normalizedPath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@exeName", normalizedExeName);
        cmd.Parameters.AddWithValue("@titleRegex", (object?)titleRegex ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@developer", (object?)game.Developer ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@manualOffset", game.ManualOffsetSeconds);
        cmd.Parameters.AddWithValue("@status", game.Status.ToDbString());
        cmd.Parameters.AddWithValue("@tagsCsv", game.TagsCsv ?? string.Empty);
        cmd.Parameters.AddWithValue("@notes", game.Notes ?? string.Empty);
        cmd.Parameters.AddWithValue("@iconCachePath", (object?)iconCachePath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@isHidden", game.IsHidden ? 1L : 0L);
        cmd.Parameters.AddWithValue("@installSizeBytes", (object?)game.InstallSizeBytes ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@installSizeUpdatedAt", game.InstallSizeUpdatedAtUtc.HasValue ? FormatUtc(game.InstallSizeUpdatedAtUtc.Value) : DBNull.Value);
        cmd.Parameters.AddWithValue("@isTrackingPaused", game.IsTrackingPaused ? 1L : 0L);
        cmd.Parameters.AddWithValue("@matchMode", matchMode.ToDbString());
        cmd.Parameters.AddWithValue("@completedAt", completedAtUtc.HasValue ? FormatUtc(completedAtUtc.Value) : DBNull.Value);
        if (createdAtUtc.HasValue)
            cmd.Parameters.AddWithValue("@createdAt", FormatUtc(createdAtUtc.Value));
    }

    internal static string FormatUtc(DateTimeOffset value) =>
        value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseUtc(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime();

    private static Game ReadGame(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt64(0),
        DisplayName = reader.GetString(1),
        ExePath = reader.IsDBNull(2) ? null : reader.GetString(2),
        ExeName = reader.GetString(3),
        TitleRegex = reader.IsDBNull(4) ? null : reader.GetString(4),
        Developer = reader.IsDBNull(5) ? null : reader.GetString(5),
        ManualOffsetSeconds = reader.GetInt64(6),
        Status = EnumStorage.ParseGameStatus(reader.GetString(7)),
        TagsCsv = reader.GetString(8),
        Notes = reader.GetString(9),
        IconCachePath = reader.IsDBNull(10) ? null : reader.GetString(10),
        IsHidden = reader.GetInt64(11) != 0,
        CreatedAtUtc = ParseUtc(reader.GetString(12)),
        InstallSizeBytes = reader.IsDBNull(13) ? null : reader.GetInt64(13),
        InstallSizeUpdatedAtUtc = reader.IsDBNull(14) ? null : ParseUtc(reader.GetString(14)),
        IsTrackingPaused = reader.GetInt64(15) != 0,
        MatchMode = EnumStorage.ParseRuleMatchMode(reader.GetString(16)),
        CompletedAtUtc = reader.IsDBNull(17) ? null : ParseUtc(reader.GetString(17))
    };

    private static GameRule ReadGameRule(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt64(0),
        GameId = reader.GetInt64(1),
        ExePath = reader.IsDBNull(2) ? null : reader.GetString(2),
        ExeName = reader.GetString(3),
        TitleRegex = reader.IsDBNull(4) ? null : reader.GetString(4),
        MatchMode = EnumStorage.ParseRuleMatchMode(reader.GetString(5))
    };

    private static Session ReadSession(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt64(0),
        GameId = reader.GetInt64(1),
        StartedAtUtc = ParseUtc(reader.GetString(2)),
        EndedAtUtc = ParseUtc(reader.GetString(3)),
        DurationSeconds = reader.GetInt64(4),
        IsOpen = reader.GetInt64(5) != 0,
        EndReason = reader.IsDBNull(6) ? null : EnumStorage.ParseSessionEndReason(reader.GetString(6)),
        Note = reader.IsDBNull(7) ? null : reader.GetString(7)
    };

    public void Dispose()
    {
        using var conn = new SqliteConnection(_connectionString);
        SqliteConnection.ClearPool(conn);
    }
}
