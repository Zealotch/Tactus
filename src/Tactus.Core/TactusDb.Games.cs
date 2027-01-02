using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Tactus.Core;

public sealed partial class TactusDb
{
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
                    InstallSizeBytes, InstallSizeUpdatedAtUtc, IsTrackingPaused, MatchMode, CompletedAtUtc, PersonalRating, FirstPlayedOverrideUtc
                )
                VALUES (
                    @displayName, @exePath, @exeName, @titleRegex, @developer,
                    @manualOffset, @status, @tagsCsv, @notes, @iconCachePath, @isHidden, @createdAt,
                    @installSizeBytes, @installSizeUpdatedAt, @isTrackingPaused, @matchMode, @completedAt, @personalRating, @firstPlayedOverride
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
        GameStatus existingStatus = GameStatus.None;
        using (var prevCmd = conn.CreateCommand())
        {
            prevCmd.Transaction = tx;
            prevCmd.CommandText = "SELECT Status, CompletedAtUtc FROM Games WHERE Id = @id;";
            prevCmd.Parameters.AddWithValue("@id", game.Id);
            using var reader = prevCmd.ExecuteReader();
            if (reader.Read())
            {
                existingStatus = EnumStorage.ParseGameStatus(reader.GetString(0));
                if (!reader.IsDBNull(1))
                {
                    var prevStr = reader.GetString(1);
                    if (!string.IsNullOrWhiteSpace(prevStr))
                        existingCompletedAt = ParseUtc(prevStr);
                }
            }
        }

        DateTimeOffset? effectiveCompletedAt;
        if (game.Status != GameStatus.Completed)
        {
            effectiveCompletedAt = null;
        }
        else if (game.CompletedAtUtc.HasValue)
        {
            effectiveCompletedAt = game.CompletedAtUtc.Value.ToUniversalTime();
        }
        else if (existingStatus == GameStatus.Completed)
        {
            effectiveCompletedAt = existingCompletedAt;
        }
        else
        {
            effectiveCompletedAt = DateTimeOffset.UtcNow;
        }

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
                    CompletedAtUtc = @completedAt,
                    PersonalRating = @personalRating,
                    FirstPlayedOverrideUtc = @firstPlayedOverride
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

    public bool SetGameManualOffset(long gameId, long manualOffsetSeconds)
    {
        if (manualOffsetSeconds < 0)
            throw new ArgumentOutOfRangeException(nameof(manualOffsetSeconds), "ManualOffsetSeconds cannot be negative.");

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE Games
            SET ManualOffsetSeconds = @offset
            WHERE Id = @id;
            """;
        cmd.Parameters.AddWithValue("@id", gameId);
        cmd.Parameters.AddWithValue("@offset", manualOffsetSeconds);
        return cmd.ExecuteNonQuery() > 0;
    }

    public bool SetGameFirstPlayedOverride(long gameId, DateTimeOffset? firstPlayedOverrideUtc)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE Games
            SET FirstPlayedOverrideUtc = @overrideUtc
            WHERE Id = @id;
            """;
        cmd.Parameters.AddWithValue("@id", gameId);
        cmd.Parameters.AddWithValue("@overrideUtc", firstPlayedOverrideUtc.HasValue ? FormatUtc(firstPlayedOverrideUtc.Value) : DBNull.Value);
        return cmd.ExecuteNonQuery() > 0;
    }

    public bool SetGameCompletedAt(long gameId, DateTimeOffset? completedAtUtc)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE Games
            SET CompletedAtUtc = @completedAt
            WHERE Id = @id;
            """;
        cmd.Parameters.AddWithValue("@id", gameId);
        cmd.Parameters.AddWithValue("@completedAt", completedAtUtc.HasValue ? FormatUtc(completedAtUtc.Value) : DBNull.Value);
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
        if (game.PersonalRating.HasValue &&
            (double.IsNaN(game.PersonalRating.Value) ||
             double.IsInfinity(game.PersonalRating.Value) ||
             game.PersonalRating.Value < DossierDisplayHelpers.MinRating ||
             game.PersonalRating.Value > DossierDisplayHelpers.MaxRating))
        {
            throw new ArgumentOutOfRangeException(nameof(game), "PersonalRating must be between 0.5 and 10.");
        }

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
                   InstallSizeBytes, InstallSizeUpdatedAtUtc, IsTrackingPaused, MatchMode, CompletedAtUtc, PersonalRating, FirstPlayedOverrideUtc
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
                     InstallSizeBytes, InstallSizeUpdatedAtUtc, IsTrackingPaused, MatchMode, CompletedAtUtc, PersonalRating, FirstPlayedOverrideUtc
              FROM Games
              ORDER BY Id ASC;
              """
            : """
              SELECT Id, DisplayName, ExePath, ExeName, TitleRegex, Developer,
                     ManualOffsetSeconds, Status, TagsCsv, Notes, IconCachePath, IsHidden, CreatedAtUtc,
                     InstallSizeBytes, InstallSizeUpdatedAtUtc, IsTrackingPaused, MatchMode, CompletedAtUtc, PersonalRating, FirstPlayedOverrideUtc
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


    public void MergeGame(long sourceGameId, long targetGameId) =>
        MergeGames(sourceGameId, targetGameId);

    public GameMergeResult MergeGames(long sourceGameId, long targetGameId)
    {
        if (sourceGameId == targetGameId)
            throw new ArgumentException("Source and target game IDs must differ.");

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);

        Game? sourceGame = null;
        Game? targetGame = null;

        using (var loadGames = conn.CreateCommand())
        {
            loadGames.Transaction = tx;
            loadGames.CommandText = """
                SELECT Id, DisplayName, ExePath, ExeName, TitleRegex, Developer,
                       ManualOffsetSeconds, Status, TagsCsv, Notes, IconCachePath, IsHidden, CreatedAtUtc,
                       InstallSizeBytes, InstallSizeUpdatedAtUtc, IsTrackingPaused, MatchMode, CompletedAtUtc, PersonalRating, FirstPlayedOverrideUtc
                FROM Games
                WHERE Id IN (@sourceId, @targetId);
                """;
            loadGames.Parameters.AddWithValue("@sourceId", sourceGameId);
            loadGames.Parameters.AddWithValue("@targetId", targetGameId);

            using var reader = loadGames.ExecuteReader();
            while (reader.Read())
            {
                var g = ReadGame(reader);
                if (g.Id == sourceGameId)
                    sourceGame = g;
                else if (g.Id == targetGameId)
                    targetGame = g;
            }
        }

        if (sourceGame is null)
            throw new KeyNotFoundException($"Source game {sourceGameId} does not exist.");
        if (targetGame is null)
            throw new KeyNotFoundException($"Target game {targetGameId} does not exist.");

        using (var openCheck = conn.CreateCommand())
        {
            openCheck.Transaction = tx;
            openCheck.CommandText = """
                SELECT COUNT(*)
                FROM Sessions
                WHERE GameId IN (@sourceId, @targetId) AND IsOpen = 1;
                """;
            openCheck.Parameters.AddWithValue("@sourceId", sourceGameId);
            openCheck.Parameters.AddWithValue("@targetId", targetGameId);
            var openCount = (long)openCheck.ExecuteScalar()!;
            if (openCount > 0)
                throw new InvalidOperationException("Cannot merge games while either game has an active open session.");
        }

        int movedSessions;
        using (var moveSessions = conn.CreateCommand())
        {
            moveSessions.Transaction = tx;
            moveSessions.CommandText = "UPDATE Sessions SET GameId = @targetId WHERE GameId = @sourceId;";
            moveSessions.Parameters.AddWithValue("@sourceId", sourceGameId);
            moveSessions.Parameters.AddWithValue("@targetId", targetGameId);
            movedSessions = moveSessions.ExecuteNonQuery();
        }

        var targetRules = GetRulesForGame(conn, tx, targetGameId);
        var sourceRules = GetRulesForGame(conn, tx, sourceGameId);

        static string BuildRuleKey(GameRule rule) =>
            $"{rule.MatchMode}|{(rule.ExePath ?? string.Empty).ToLowerInvariant()}|{rule.ExeName.ToLowerInvariant()}|{(rule.TitleRegex ?? string.Empty).ToLowerInvariant()}";

        var seenRuleKeys = new HashSet<string>(StringComparer.Ordinal);
        var seenDirectExePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tr in targetRules)
        {
            seenRuleKeys.Add(BuildRuleKey(tr));
            if (tr.TitleRegex is null && !string.IsNullOrWhiteSpace(tr.ExePath))
                seenDirectExePaths.Add(tr.ExePath);
        }

        int addedRules = 0;
        foreach (var sr in sourceRules)
        {
            var key = BuildRuleKey(sr);
            bool isDirectDup = sr.TitleRegex is null &&
                               !string.IsNullOrWhiteSpace(sr.ExePath) &&
                               seenDirectExePaths.Contains(sr.ExePath);

            if (isDirectDup || !seenRuleKeys.Add(key))
            {
                using var delRule = conn.CreateCommand();
                delRule.Transaction = tx;
                delRule.CommandText = "DELETE FROM GameRules WHERE Id = @ruleId;";
                delRule.Parameters.AddWithValue("@ruleId", sr.Id);
                delRule.ExecuteNonQuery();
            }
            else
            {
                if (sr.TitleRegex is null && !string.IsNullOrWhiteSpace(sr.ExePath))
                    seenDirectExePaths.Add(sr.ExePath);

                using var moveRule = conn.CreateCommand();
                moveRule.Transaction = tx;
                moveRule.CommandText = "UPDATE GameRules SET GameId = @targetId WHERE Id = @ruleId;";
                moveRule.Parameters.AddWithValue("@targetId", targetGameId);
                moveRule.Parameters.AddWithValue("@ruleId", sr.Id);
                moveRule.ExecuteNonQuery();
                addedRules++;
            }
        }

        long combinedOffset = checked(targetGame.ManualOffsetSeconds + sourceGame.ManualOffsetSeconds);
        string mergedTags = LibraryFilter.AddTag(targetGame.TagsCsv, sourceGame.TagsCsv);
        string mergedNotes = MergeGameNotes(targetGame.Notes, sourceGame.Notes);
        DateTimeOffset? mergedCompletedAt = targetGame.Status == GameStatus.Completed
            ? (targetGame.CompletedAtUtc ?? sourceGame.CompletedAtUtc)
            : null;
        double? mergedRating = targetGame.PersonalRating ?? sourceGame.PersonalRating;
        DateTimeOffset? mergedFirstPlayedOverride = (targetGame.FirstPlayedOverrideUtc, sourceGame.FirstPlayedOverrideUtc) switch
        {
            (DateTimeOffset a, DateTimeOffset b) => a <= b ? a : b,
            (DateTimeOffset a, null) => a,
            (null, DateTimeOffset b) => b,
            _ => null
        };

        using (var repointScreenshots = conn.CreateCommand())
        {
            repointScreenshots.Transaction = tx;
            repointScreenshots.CommandText = """
                UPDATE ScreenshotCache
                SET MatchedGameId = @targetId
                WHERE MatchedGameId = @sourceId;
                """;
            repointScreenshots.Parameters.AddWithValue("@targetId", targetGameId);
            repointScreenshots.Parameters.AddWithValue("@sourceId", sourceGameId);
            repointScreenshots.ExecuteNonQuery();
        }

        using (var dedupTierEntries = conn.CreateCommand())
        {
            dedupTierEntries.Transaction = tx;
            dedupTierEntries.CommandText = """
                DELETE FROM TierListEntries
                WHERE GameId = @sourceId
                  AND TierListId IN (
                      SELECT TierListId FROM TierListEntries WHERE GameId = @targetId
                  );
                """;
            dedupTierEntries.Parameters.AddWithValue("@sourceId", sourceGameId);
            dedupTierEntries.Parameters.AddWithValue("@targetId", targetGameId);
            dedupTierEntries.ExecuteNonQuery();
        }

        using (var moveTierEntries = conn.CreateCommand())
        {
            moveTierEntries.Transaction = tx;
            moveTierEntries.CommandText = """
                UPDATE TierListEntries
                SET GameId = @targetId
                WHERE GameId = @sourceId;
                """;
            moveTierEntries.Parameters.AddWithValue("@targetId", targetGameId);
            moveTierEntries.Parameters.AddWithValue("@sourceId", sourceGameId);
            moveTierEntries.ExecuteNonQuery();
        }

        using (var updateTarget = conn.CreateCommand())
        {
            updateTarget.Transaction = tx;
            updateTarget.CommandText = """
                UPDATE Games
                SET ManualOffsetSeconds = @offset,
                    TagsCsv = @tagsCsv,
                    Notes = @notes,
                    CompletedAtUtc = @completedAt,
                    PersonalRating = @rating,
                    FirstPlayedOverrideUtc = @firstPlayedOverride
                WHERE Id = @targetId;
                """;
            updateTarget.Parameters.AddWithValue("@offset", combinedOffset);
            updateTarget.Parameters.AddWithValue("@tagsCsv", mergedTags);
            updateTarget.Parameters.AddWithValue("@notes", mergedNotes);
            updateTarget.Parameters.AddWithValue("@completedAt", mergedCompletedAt.HasValue ? FormatUtc(mergedCompletedAt.Value) : DBNull.Value);
            updateTarget.Parameters.AddWithValue("@rating", (object?)mergedRating ?? DBNull.Value);
            updateTarget.Parameters.AddWithValue("@firstPlayedOverride", mergedFirstPlayedOverride.HasValue ? FormatUtc(mergedFirstPlayedOverride.Value) : DBNull.Value);
            updateTarget.Parameters.AddWithValue("@targetId", targetGameId);
            updateTarget.ExecuteNonQuery();
        }

        using (var deleteSource = conn.CreateCommand())
        {
            deleteSource.Transaction = tx;
            deleteSource.CommandText = "DELETE FROM Games WHERE Id = @sourceId;";
            deleteSource.Parameters.AddWithValue("@sourceId", sourceGameId);
            deleteSource.ExecuteNonQuery();
        }

        SyncPrimaryRuleToGame(conn, tx, targetGameId);
        tx.Commit();
        return new GameMergeResult(movedSessions, addedRules, combinedOffset);
    }

    private static string MergeGameNotes(string? targetNotes, string? sourceNotes)
    {
        var a = string.IsNullOrWhiteSpace(targetNotes) ? null : targetNotes.Trim();
        var b = string.IsNullOrWhiteSpace(sourceNotes) ? null : sourceNotes.Trim();

        if (a is null && b is null)
            return string.Empty;
        if (a is null)
            return b!;
        if (b is null || string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
            return a;

        return $"{a}\n\n{b}";
    }

    public int BulkUpdateStatus(IEnumerable<long> gameIds, GameStatus status, DateTimeOffset? utcNow = null)
    {
        ArgumentNullException.ThrowIfNull(gameIds);
        var ids = gameIds.Where(static id => id > 0).Distinct().ToList();
        if (ids.Count == 0)
            return 0;

        var nowUtc = (utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime();
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);

        int updated = 0;
        foreach (var id in ids)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            if (status == GameStatus.Completed)
            {
                cmd.CommandText = """
                    UPDATE Games
                    SET Status = @status,
                        CompletedAtUtc = COALESCE(CompletedAtUtc, @completedAt)
                    WHERE Id = @id;
                    """;
                cmd.Parameters.AddWithValue("@completedAt", FormatUtc(nowUtc));
            }
            else
            {
                cmd.CommandText = """
                    UPDATE Games
                    SET Status = @status,
                        CompletedAtUtc = NULL
                    WHERE Id = @id;
                    """;
            }

            cmd.Parameters.AddWithValue("@status", status.ToDbString());
            cmd.Parameters.AddWithValue("@id", id);
            updated += cmd.ExecuteNonQuery();
        }

        tx.Commit();
        return updated;
    }

    public int BulkAddTag(IEnumerable<long> gameIds, string tag)
    {
        ArgumentNullException.ThrowIfNull(gameIds);
        if (string.IsNullOrWhiteSpace(tag))
            throw new ArgumentException("Tag cannot be empty.", nameof(tag));

        var ids = gameIds.Where(static id => id > 0).Distinct().ToList();
        if (ids.Count == 0)
            return 0;

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);

        int updated = 0;
        foreach (var id in ids)
        {
            string? existingTags = null;
            using (var readCmd = conn.CreateCommand())
            {
                readCmd.Transaction = tx;
                readCmd.CommandText = "SELECT TagsCsv FROM Games WHERE Id = @id;";
                readCmd.Parameters.AddWithValue("@id", id);
                var scalar = readCmd.ExecuteScalar();
                if (scalar is null or DBNull)
                    continue;
                existingTags = Convert.ToString(scalar, CultureInfo.InvariantCulture) ?? string.Empty;
            }

            var nextTags = LibraryFilter.AddTag(existingTags, tag);
            using var updateCmd = conn.CreateCommand();
            updateCmd.Transaction = tx;
            updateCmd.CommandText = "UPDATE Games SET TagsCsv = @tagsCsv WHERE Id = @id;";
            updateCmd.Parameters.AddWithValue("@tagsCsv", nextTags);
            updateCmd.Parameters.AddWithValue("@id", id);
            updated += updateCmd.ExecuteNonQuery();
        }

        tx.Commit();
        return updated;
    }

    public int BulkSetHidden(IEnumerable<long> gameIds, bool isHidden)
    {
        ArgumentNullException.ThrowIfNull(gameIds);
        var ids = gameIds.Where(static id => id > 0).Distinct().ToList();
        if (ids.Count == 0)
            return 0;

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);

        int updated = 0;
        foreach (var id in ids)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE Games SET IsHidden = @isHidden WHERE Id = @id;";
            cmd.Parameters.AddWithValue("@isHidden", isHidden ? 1L : 0L);
            cmd.Parameters.AddWithValue("@id", id);
            updated += cmd.ExecuteNonQuery();
        }

        tx.Commit();
        return updated;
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
        var normalizedRating = DossierDisplayHelpers.NormalizeRating(game.PersonalRating);
        cmd.Parameters.AddWithValue("@personalRating", normalizedRating.HasValue ? normalizedRating.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("@firstPlayedOverride", game.FirstPlayedOverrideUtc.HasValue ? FormatUtc(game.FirstPlayedOverrideUtc.Value) : DBNull.Value);
        if (createdAtUtc.HasValue)
            cmd.Parameters.AddWithValue("@createdAt", FormatUtc(createdAtUtc.Value));
    }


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
        CompletedAtUtc = reader.IsDBNull(17) ? null : ParseUtc(reader.GetString(17)),
        PersonalRating = reader.IsDBNull(18) ? null : DossierDisplayHelpers.NormalizeRating(reader.GetDouble(18)),
        FirstPlayedOverrideUtc = reader.IsDBNull(19) ? null : ParseUtc(reader.GetString(19))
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

}
