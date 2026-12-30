using System.Globalization;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Tactus.Core;

public sealed class TactusDb : IDisposable
{
    public const int CurrentSchemaVersion = 3;
    public const long MaxManualSessionDurationSeconds = 86400;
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

        tx.Commit();
    }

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
        var (normalizedPath, normalizedExeName, titleRegex, iconCachePath) = ValidateAndNormalizeGame(game);
        var createdAt = game.CreatedAtUtc == default ? DateTimeOffset.UtcNow : game.CreatedAtUtc.ToUniversalTime();

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO Games (
                DisplayName, ExePath, ExeName, TitleRegex, Developer,
                ManualOffsetSeconds, Status, TagsCsv, Notes, IconCachePath, IsHidden, CreatedAtUtc,
                InstallSizeBytes, InstallSizeUpdatedAtUtc, IsTrackingPaused
            )
            VALUES (
                @displayName, @exePath, @exeName, @titleRegex, @developer,
                @manualOffset, @status, @tagsCsv, @notes, @iconCachePath, @isHidden, @createdAt,
                @installSizeBytes, @installSizeUpdatedAt, @isTrackingPaused
            );
            SELECT last_insert_rowid();
            """;
        BindGameParameters(cmd, game, normalizedPath, normalizedExeName, titleRegex, iconCachePath, createdAt);
        return (long)cmd.ExecuteScalar()!;
    }

    public bool UpdateGame(Game game)
    {
        var (normalizedPath, normalizedExeName, titleRegex, iconCachePath) = ValidateAndNormalizeGame(game);

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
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
                IsTrackingPaused = @isTrackingPaused
            WHERE Id = @id;
            """;
        cmd.Parameters.AddWithValue("@id", game.Id);
        BindGameParameters(cmd, game, normalizedPath, normalizedExeName, titleRegex, iconCachePath, createdAtUtc: null);
        return cmd.ExecuteNonQuery() > 0;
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

    private static (string? ExePath, string ExeName, string? TitleRegex, string? IconCachePath) ValidateAndNormalizeGame(Game game)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentException.ThrowIfNullOrWhiteSpace(game.DisplayName);

        if (game.ManualOffsetSeconds < 0)
            throw new ArgumentOutOfRangeException(nameof(game), "ManualOffsetSeconds cannot be negative.");
        if (game.InstallSizeBytes is < 0)
            throw new ArgumentOutOfRangeException(nameof(game), "InstallSizeBytes cannot be negative.");

        var normalizedPath = PathNormalizer.NormalizeExePath(game.ExePath);
        var titleRegex = string.IsNullOrWhiteSpace(game.TitleRegex) ? null : game.TitleRegex;

        if (normalizedPath is null && titleRegex is null)
            throw new ArgumentException("A game must specify either ExePath or TitleRegex.", nameof(game));

        if (titleRegex is not null)
            RegexValidator.Validate(titleRegex);

        var iconCachePath = PathNormalizer.ValidateIconCachePath(game.IconCachePath);

        string normalizedExeName;
        if (titleRegex is null && normalizedPath is not null)
        {
            normalizedExeName = PathNormalizer.NormalizeExeName(normalizedPath);
        }
        else
        {
            var exeNameSource = !string.IsNullOrWhiteSpace(game.ExeName) ? game.ExeName : normalizedPath;
            if (string.IsNullOrWhiteSpace(exeNameSource))
                throw new ArgumentException("ExeName is required.", nameof(game));

            normalizedExeName = PathNormalizer.NormalizeExeName(exeNameSource);
        }

        return (normalizedPath, normalizedExeName, titleRegex, iconCachePath);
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
                   InstallSizeBytes, InstallSizeUpdatedAtUtc, IsTrackingPaused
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
                     InstallSizeBytes, InstallSizeUpdatedAtUtc, IsTrackingPaused
              FROM Games
              ORDER BY Id ASC;
              """
            : """
              SELECT Id, DisplayName, ExePath, ExeName, TitleRegex, Developer,
                     ManualOffsetSeconds, Status, TagsCsv, Notes, IconCachePath, IsHidden, CreatedAtUtc,
                     InstallSizeBytes, InstallSizeUpdatedAtUtc, IsTrackingPaused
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
            SELECT Id, GameId, StartedAtUtc, EndedAtUtc, DurationSeconds, IsOpen, EndReason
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
            SELECT Id, GameId, StartedAtUtc, EndedAtUtc, DurationSeconds, IsOpen, EndReason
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

    public long AddManualSession(long gameId, DateTimeOffset startedAt, long durationSeconds, DateTimeOffset? utcNow = null)
    {
        if (durationSeconds <= 0 || durationSeconds > MaxManualSessionDurationSeconds)
            throw new ArgumentOutOfRangeException(nameof(durationSeconds), "Duration must be between 1 second and 24 hours.");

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
                INSERT INTO Sessions (GameId, StartedAtUtc, EndedAtUtc, DurationSeconds, IsOpen, EndReason)
                VALUES (@gameId, @startedAt, @endedAt, @duration, 0, @endReason);
                SELECT last_insert_rowid();
                """;
            insertCmd.Parameters.AddWithValue("@gameId", gameId);
            insertCmd.Parameters.AddWithValue("@startedAt", FormatUtc(startedAtUtc));
            insertCmd.Parameters.AddWithValue("@endedAt", FormatUtc(endedAtUtc));
            insertCmd.Parameters.AddWithValue("@duration", durationSeconds);
            insertCmd.Parameters.AddWithValue("@endReason", SessionEndReason.Manual.ToDbString());
            sessionId = (long)insertCmd.ExecuteScalar()!;
        }

        PromoteNoneStatusToPlaying(conn, tx, gameId);
        tx.Commit();
        return sessionId;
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
            SELECT Id, GameId, StartedAtUtc, EndedAtUtc, DurationSeconds, IsOpen, EndReason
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

    public IReadOnlyList<GameSummary> GetGameSummaries(bool includeHidden = true)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = includeHidden
            ? """
              SELECT g.Id, g.DisplayName, g.ExePath, g.ExeName, g.TitleRegex, g.Developer,
                     g.ManualOffsetSeconds, g.Status, g.TagsCsv, g.Notes, g.IconCachePath, g.IsHidden, g.CreatedAtUtc,
                     g.InstallSizeBytes, g.InstallSizeUpdatedAtUtc, g.IsTrackingPaused,
                     COALESCE(SUM(s.DurationSeconds), 0),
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
                     g.InstallSizeBytes, g.InstallSizeUpdatedAtUtc, g.IsTrackingPaused,
                     COALESCE(SUM(s.DurationSeconds), 0),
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
            list.Add(new GameSummary
            {
                Game = ReadGame(reader),
                RecordedSeconds = reader.GetInt64(16),
                LastPlayedUtc = reader.IsDBNull(17) ? null : ParseUtc(reader.GetString(17)),
                IsCurrentlyPlaying = reader.GetInt64(18) != 0
            });
        }

        return list;
    }

    public GameDetailStats GetGameDetailStats(long gameId, DateTimeOffset utcNow)
    {
        var nowUtc = utcNow.ToUniversalTime();
        var cutoff7 = FormatUtc(nowUtc.AddDays(-7));
        var cutoff30 = FormatUtc(nowUtc.AddDays(-30));

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT
                COALESCE(SUM(DurationSeconds), 0),
                MIN(StartedAtUtc),
                MAX(EndedAtUtc),
                COUNT(*),
                COALESCE(MAX(DurationSeconds), 0),
                COALESCE(SUM(CASE WHEN EndedAtUtc >= @cutoff7 THEN DurationSeconds ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN EndedAtUtc >= @cutoff30 THEN DurationSeconds ELSE 0 END), 0),
                COALESCE(MAX(IsOpen), 0)
            FROM Sessions
            WHERE GameId = @gameId;
            """;
        cmd.Parameters.AddWithValue("@gameId", gameId);
        cmd.Parameters.AddWithValue("@cutoff7", cutoff7);
        cmd.Parameters.AddWithValue("@cutoff30", cutoff30);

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
            if (!reader.Read())
                return new GameDetailStats();

            recorded = reader.GetInt64(0);
            firstPlayedUtc = reader.IsDBNull(1) ? null : ParseUtc(reader.GetString(1));
            lastPlayedUtc = reader.IsDBNull(2) ? null : ParseUtc(reader.GetString(2));
            count = (int)reader.GetInt64(3);
            longest = reader.GetInt64(4);
            last7 = reader.GetInt64(5);
            last30 = reader.GetInt64(6);
            isPlaying = reader.GetInt64(7) != 0;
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
        long totalRecorded = 0;
        int playedGamesCount = 0;
        int totalSessionCount = 0;

        using (var summaryCmd = conn.CreateCommand())
        {
            summaryCmd.CommandText = """
                SELECT
                    COALESCE(SUM(g.ManualOffsetSeconds), 0),
                    COALESCE(SUM(COALESCE(s.Recorded, 0)), 0),
                    COALESCE(SUM(CASE WHEN (g.ManualOffsetSeconds + COALESCE(s.Recorded, 0)) > 0 THEN 1 ELSE 0 END), 0),
                    COALESCE(SUM(COALESCE(s.SessCount, 0)), 0)
                FROM Games g
                LEFT JOIN (
                    SELECT GameId, SUM(DurationSeconds) AS Recorded, COUNT(*) AS SessCount
                    FROM Sessions
                    GROUP BY GameId
                ) s ON s.GameId = g.Id
                WHERE (@includeHidden = 1 OR g.IsHidden = 0);
                """;
            summaryCmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);

            using var reader = summaryCmd.ExecuteReader();
            if (reader.Read())
            {
                totalManualOffset = reader.GetInt64(0);
                totalRecorded = reader.GetInt64(1);
                playedGamesCount = (int)reader.GetInt64(2);
                totalSessionCount = (int)reader.GetInt64(3);
            }
        }

        long last7Seconds = 0;
        long last30Seconds = 0;
        var activeDays = new HashSet<DateOnly>();

        using (var windowCmd = conn.CreateCommand())
        {
            windowCmd.CommandText = """
                SELECT s.StartedAtUtc, s.EndedAtUtc, s.DurationSeconds
                FROM Sessions s
                INNER JOIN Games g ON g.Id = s.GameId
                WHERE (@includeHidden = 1 OR g.IsHidden = 0)
                  AND s.EndedAtUtc >= @cutoff30;
                """;
            windowCmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);
            windowCmd.Parameters.AddWithValue("@cutoff30", FormatUtc(cutoff30));

            using var reader = windowCmd.ExecuteReader();
            while (reader.Read())
            {
                var startedAtUtc = ParseUtc(reader.GetString(0));
                var endedAtUtc = ParseUtc(reader.GetString(1));
                var duration = reader.GetInt64(2);

                if (endedAtUtc >= cutoff7)
                    last7Seconds += duration;

                last30Seconds += duration;
                var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(startedAtUtc, tz).DateTime);
                activeDays.Add(localDate);
            }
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
        TimeZoneInfo? localTimeZone = null)
    {
        if (endDateLocal < startDateLocal)
            throw new ArgumentException("endDateLocal cannot be earlier than startDateLocal.", nameof(endDateLocal));

        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var includeHiddenParam = includeHidden ? 1L : 0L;
        var startBoundUtc = new DateTimeOffset(startDateLocal.AddDays(-1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var endBoundUtc = new DateTimeOffset(endDateLocal.AddDays(2).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

        var totalsByDate = new Dictionary<DateOnly, (long Seconds, int Count)>();

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT s.StartedAtUtc, s.DurationSeconds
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
            var duration = reader.GetInt64(1);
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

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();

        if (period == TimeframePeriod.AllTime)
        {
            cmd.CommandText = """
                SELECT
                    g.Id,
                    g.DisplayName,
                    g.IconCachePath,
                    (g.ManualOffsetSeconds + COALESCE(SUM(s.DurationSeconds), 0)) AS TotalDuration,
                    COUNT(s.Id) AS SessionCount
                FROM Games g
                LEFT JOIN Sessions s ON s.GameId = g.Id
                WHERE (@includeHidden = 1 OR g.IsHidden = 0)
                GROUP BY g.Id
                HAVING TotalDuration > 0
                ORDER BY TotalDuration DESC, g.DisplayName COLLATE NOCASE ASC;
                """;
            cmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);
        }
        else
        {
            var cutoff = period == TimeframePeriod.Last7Days ? nowUtc.AddDays(-7) : nowUtc.AddDays(-30);
            cmd.CommandText = """
                SELECT
                    g.Id,
                    g.DisplayName,
                    g.IconCachePath,
                    COALESCE(SUM(s.DurationSeconds), 0) AS TotalDuration,
                    COUNT(s.Id) AS SessionCount
                FROM Games g
                INNER JOIN Sessions s ON s.GameId = g.Id
                WHERE (@includeHidden = 1 OR g.IsHidden = 0)
                  AND s.EndedAtUtc >= @cutoff
                GROUP BY g.Id
                HAVING TotalDuration > 0
                ORDER BY TotalDuration DESC, g.DisplayName COLLATE NOCASE ASC;
                """;
            cmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);
            cmd.Parameters.AddWithValue("@cutoff", FormatUtc(cutoff));
        }

        var raw = new List<(long Id, string Name, string? Icon, long Duration, int Sessions)>();
        long totalPeriodDuration = 0;

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var duration = reader.GetInt64(3);
            totalPeriodDuration += duration;
            if (raw.Count < limit)
            {
                raw.Add((
                    reader.GetInt64(0),
                    reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2),
                    duration,
                    (int)reader.GetInt64(4)));
            }
        }

        var result = new List<TopGameEntry>(raw.Count);
        foreach (var item in raw)
        {
            result.Add(new TopGameEntry
            {
                GameId = item.Id,
                DisplayName = item.Name,
                IconCachePath = item.Icon,
                DurationSeconds = item.Duration,
                SessionCount = item.Sessions,
                ShareRatio = totalPeriodDuration > 0 ? (double)item.Duration / totalPeriodDuration : 0.0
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

    public IReadOnlyList<Session> GetOpenSessions()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, GameId, StartedAtUtc, EndedAtUtc, DurationSeconds, IsOpen, EndReason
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
            SELECT Id, GameId, StartedAtUtc, EndedAtUtc, DurationSeconds, IsOpen, EndReason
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
        string? iconCachePath,
        DateTimeOffset? createdAtUtc)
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
        IsTrackingPaused = reader.GetInt64(15) != 0
    };

    private static Session ReadSession(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt64(0),
        GameId = reader.GetInt64(1),
        StartedAtUtc = ParseUtc(reader.GetString(2)),
        EndedAtUtc = ParseUtc(reader.GetString(3)),
        DurationSeconds = reader.GetInt64(4),
        IsOpen = reader.GetInt64(5) != 0,
        EndReason = reader.IsDBNull(6) ? null : EnumStorage.ParseSessionEndReason(reader.GetString(6))
    };

    public void Dispose()
    {
        using var conn = new SqliteConnection(_connectionString);
        SqliteConnection.ClearPool(conn);
    }
}
