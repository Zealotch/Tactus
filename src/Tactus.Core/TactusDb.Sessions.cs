using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Tactus.Core;

public sealed partial class TactusDb
{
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

    public bool DeleteOpenSession(long gameId)
    {
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM Sessions WHERE GameId = @gameId AND IsOpen = 1;";
        cmd.Parameters.AddWithValue("@gameId", gameId);
        var deleted = cmd.ExecuteNonQuery();
        tx.Commit();
        return deleted > 0;
    }

    public bool DeleteOpenSession(long sessionId, long gameId)
    {
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM Sessions WHERE Id = @id AND GameId = @gameId AND IsOpen = 1;";
        cmd.Parameters.AddWithValue("@id", sessionId);
        cmd.Parameters.AddWithValue("@gameId", gameId);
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

    public bool UpdateClosedSessionNote(long sessionId, string? note)
    {
        var normalizedNote = NormalizeSessionNote(note);

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            UPDATE Sessions
            SET Note = @note
            WHERE Id = @id AND IsOpen = 0;
            """;
        cmd.Parameters.AddWithValue("@id", sessionId);
        cmd.Parameters.AddWithValue("@note", (object?)normalizedNote ?? DBNull.Value);

        var updated = cmd.ExecuteNonQuery();
        tx.Commit();
        return updated > 0;
    }

    public int CountSessionsWithNotesForGame(long gameId)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(*)
            FROM Sessions
            WHERE GameId = @gameId AND Note IS NOT NULL AND TRIM(Note) != '';
            """;
        cmd.Parameters.AddWithValue("@gameId", gameId);
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public Session TrimSessionEnd(long sessionId, int trimSeconds)
    {
        if (trimSeconds <= 0)
            throw new ArgumentOutOfRangeException(nameof(trimSeconds), "Trim duration must be greater than zero.");

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);

        Session? session = null;
        using (var selectCmd = conn.CreateCommand())
        {
            selectCmd.Transaction = tx;
            selectCmd.CommandText = """
                SELECT Id, GameId, StartedAtUtc, EndedAtUtc, DurationSeconds, IsOpen, EndReason, Note
                FROM Sessions
                WHERE Id = @id;
                """;
            selectCmd.Parameters.AddWithValue("@id", sessionId);

            using var reader = selectCmd.ExecuteReader();
            if (reader.Read())
                session = ReadSession(reader);
        }

        if (session is null)
            throw new KeyNotFoundException($"Session {sessionId} does not exist.");

        if (session.IsOpen)
            throw new InvalidOperationException("Cannot trim an active open session.");

        var newDuration = session.DurationSeconds - trimSeconds;
        if (newDuration < 1)
            throw new ArgumentOutOfRangeException(nameof(trimSeconds), "Trim amount leaves less than 1 second of playtime.");

        var candidateEnd = session.EndedAtUtc.AddSeconds(-trimSeconds);
        var minEnd = session.StartedAtUtc.AddSeconds(1);
        var newEndedAt = candidateEnd < minEnd ? minEnd : candidateEnd;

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
            updateCmd.Parameters.AddWithValue("@duration", newDuration);
            updateCmd.Parameters.AddWithValue("@endedAt", FormatUtc(newEndedAt));

            if (updateCmd.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("Session could not be trimmed.");
        }

        tx.Commit();

        return session with
        {
            DurationSeconds = newDuration,
            EndedAtUtc = newEndedAt
        };
    }

    public long SplitSession(long sessionId, int firstPartSeconds)
    {
        if (firstPartSeconds < 1)
            throw new ArgumentOutOfRangeException(nameof(firstPartSeconds), "First part duration must be at least 1 second.");

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);

        Session? session = null;
        using (var selectCmd = conn.CreateCommand())
        {
            selectCmd.Transaction = tx;
            selectCmd.CommandText = """
                SELECT Id, GameId, StartedAtUtc, EndedAtUtc, DurationSeconds, IsOpen, EndReason, Note
                FROM Sessions
                WHERE Id = @id;
                """;
            selectCmd.Parameters.AddWithValue("@id", sessionId);

            using var reader = selectCmd.ExecuteReader();
            if (reader.Read())
                session = ReadSession(reader);
        }

        if (session is null)
            throw new KeyNotFoundException($"Session {sessionId} does not exist.");

        if (session.IsOpen)
            throw new InvalidOperationException("Cannot split an active open session.");

        if (session.DurationSeconds < 2)
            throw new InvalidOperationException("Session must be at least 2 seconds long to split.");

        if (firstPartSeconds >= session.DurationSeconds)
            throw new ArgumentOutOfRangeException(nameof(firstPartSeconds), "Split point must be less than the total session duration.");

        var splitPointUtc = session.StartedAtUtc.AddSeconds(firstPartSeconds);
        var secondPartSeconds = session.DurationSeconds - firstPartSeconds;
        var secondEndedAtUtc = session.EndedAtUtc > splitPointUtc
            ? session.EndedAtUtc
            : splitPointUtc.AddSeconds(secondPartSeconds);
        var endReasonStr = (session.EndReason ?? SessionEndReason.Normal).ToDbString();

        using (var updateCmd = conn.CreateCommand())
        {
            updateCmd.Transaction = tx;
            updateCmd.CommandText = """
                UPDATE Sessions
                SET EndedAtUtc = @endedAt,
                    DurationSeconds = @duration
                WHERE Id = @id AND IsOpen = 0;
                """;
            updateCmd.Parameters.AddWithValue("@id", sessionId);
            updateCmd.Parameters.AddWithValue("@endedAt", FormatUtc(splitPointUtc));
            updateCmd.Parameters.AddWithValue("@duration", (long)firstPartSeconds);

            if (updateCmd.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("Session could not be split.");
        }

        long part2Id;
        using (var insertCmd = conn.CreateCommand())
        {
            insertCmd.Transaction = tx;
            insertCmd.CommandText = """
                INSERT INTO Sessions (GameId, StartedAtUtc, EndedAtUtc, DurationSeconds, IsOpen, EndReason, Note)
                VALUES (@gameId, @startedAt, @endedAt, @duration, 0, @endReason, NULL);
                SELECT last_insert_rowid();
                """;
            insertCmd.Parameters.AddWithValue("@gameId", session.GameId);
            insertCmd.Parameters.AddWithValue("@startedAt", FormatUtc(splitPointUtc));
            insertCmd.Parameters.AddWithValue("@endedAt", FormatUtc(secondEndedAtUtc));
            insertCmd.Parameters.AddWithValue("@duration", secondPartSeconds);
            insertCmd.Parameters.AddWithValue("@endReason", endReasonStr);
            part2Id = (long)insertCmd.ExecuteScalar()!;
        }

        using (var repointShots = conn.CreateCommand())
        {
            repointShots.Transaction = tx;
            repointShots.CommandText = """
                UPDATE ScreenshotCache
                SET MatchedSessionId = @part2Id
                WHERE MatchedSessionId = @originalId
                  AND CapturedUtc >= @splitPointUtc;
                """;
            repointShots.Parameters.AddWithValue("@part2Id", part2Id);
            repointShots.Parameters.AddWithValue("@originalId", sessionId);
            repointShots.Parameters.AddWithValue("@splitPointUtc", FormatUtc(splitPointUtc));
            repointShots.ExecuteNonQuery();
        }

        tx.Commit();
        return part2Id;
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

    public static string? NormalizeSessionNote(string? note)
    {
        if (string.IsNullOrWhiteSpace(note))
            return null;

        var trimmed = note.Trim();
        if (trimmed.Length > MaxSessionNoteLength)
            throw new ArgumentException($"Session note cannot exceed {MaxSessionNoteLength} characters.", nameof(note));

        return trimmed;
    }

    internal static string? MergeSessionNotes(string? firstNote, string? secondNote)
    {
        var a = string.IsNullOrWhiteSpace(firstNote) ? null : firstNote.Trim();
        var b = string.IsNullOrWhiteSpace(secondNote) ? null : secondNote.Trim();

        string? merged;
        if (a is null && b is null)
            return null;
        if (a is null)
            merged = b;
        else if (b is null)
            merged = a;
        else if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
            merged = a;
        else
            merged = $"{a} | {b}";

        if (merged!.Length > MaxSessionNoteLength)
            merged = merged[..MaxSessionNoteLength].TrimEnd();

        return string.IsNullOrWhiteSpace(merged) ? null : merged;
    }

    public Session MergeClosedSessions(long sessionIdA, long sessionIdB)
    {
        if (sessionIdA == sessionIdB)
            throw new ArgumentException("Cannot merge a session with itself.", nameof(sessionIdB));

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);

        Session? sessionA = null;
        Session? sessionB = null;

        using (var selectCmd = conn.CreateCommand())
        {
            selectCmd.Transaction = tx;
            selectCmd.CommandText = """
                SELECT Id, GameId, StartedAtUtc, EndedAtUtc, DurationSeconds, IsOpen, EndReason, Note
                FROM Sessions
                WHERE Id IN (@idA, @idB);
                """;
            selectCmd.Parameters.AddWithValue("@idA", sessionIdA);
            selectCmd.Parameters.AddWithValue("@idB", sessionIdB);

            using var reader = selectCmd.ExecuteReader();
            while (reader.Read())
            {
                var s = ReadSession(reader);
                if (s.Id == sessionIdA)
                    sessionA = s;
                else if (s.Id == sessionIdB)
                    sessionB = s;
            }
        }

        if (sessionA is null || sessionB is null)
            throw new KeyNotFoundException("One or both sessions do not exist.");

        if (sessionA.GameId != sessionB.GameId)
            throw new InvalidOperationException("Cannot merge sessions belonging to different games.");

        if (sessionA.IsOpen || sessionB.IsOpen)
            throw new InvalidOperationException("Cannot merge an active open session.");

        var earlierStarted = sessionA.StartedAtUtc < sessionB.StartedAtUtc ||
                             (sessionA.StartedAtUtc == sessionB.StartedAtUtc && sessionA.Id < sessionB.Id)
            ? sessionA
            : sessionB;
        var laterStarted = ReferenceEquals(earlierStarted, sessionA) ? sessionB : sessionA;

        var laterEnded = sessionA.EndedAtUtc > sessionB.EndedAtUtc ||
                         (sessionA.EndedAtUtc == sessionB.EndedAtUtc &&
                          (sessionA.StartedAtUtc > sessionB.StartedAtUtc ||
                           (sessionA.StartedAtUtc == sessionB.StartedAtUtc && sessionA.Id > sessionB.Id)))
            ? sessionA
            : sessionB;

        var mergedStartedAt = earlierStarted.StartedAtUtc;
        var mergedEndedAt = laterEnded.EndedAtUtc;
        var mergedDuration = checked(Math.Max(0L, sessionA.DurationSeconds) + Math.Max(0L, sessionB.DurationSeconds));
        var mergedEndReason = laterEnded.EndReason ?? SessionEndReason.Normal;
        var mergedNote = MergeSessionNotes(earlierStarted.Note, laterStarted.Note);

        var keepId = earlierStarted.Id;
        var deleteId = laterStarted.Id;

        using (var updateCmd = conn.CreateCommand())
        {
            updateCmd.Transaction = tx;
            updateCmd.CommandText = """
                UPDATE Sessions
                SET StartedAtUtc = @startedAt,
                    EndedAtUtc = @endedAt,
                    DurationSeconds = @duration,
                    EndReason = @endReason,
                    Note = @note
                WHERE Id = @keepId AND GameId = @gameId AND IsOpen = 0;
                """;
            updateCmd.Parameters.AddWithValue("@startedAt", FormatUtc(mergedStartedAt));
            updateCmd.Parameters.AddWithValue("@endedAt", FormatUtc(mergedEndedAt));
            updateCmd.Parameters.AddWithValue("@duration", mergedDuration);
            updateCmd.Parameters.AddWithValue("@endReason", mergedEndReason.ToDbString());
            updateCmd.Parameters.AddWithValue("@note", (object?)mergedNote ?? DBNull.Value);
            updateCmd.Parameters.AddWithValue("@keepId", keepId);
            updateCmd.Parameters.AddWithValue("@gameId", sessionA.GameId);

            if (updateCmd.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("Target session could not be updated.");
        }

        using (var repointShots = conn.CreateCommand())
        {
            repointShots.Transaction = tx;
            repointShots.CommandText = """
                UPDATE ScreenshotCache
                SET MatchedSessionId = @keepId
                WHERE MatchedSessionId = @deleteId;
                """;
            repointShots.Parameters.AddWithValue("@keepId", keepId);
            repointShots.Parameters.AddWithValue("@deleteId", deleteId);
            repointShots.ExecuteNonQuery();
        }

        using (var deleteCmd = conn.CreateCommand())
        {
            deleteCmd.Transaction = tx;
            deleteCmd.CommandText = "DELETE FROM Sessions WHERE Id = @deleteId AND GameId = @gameId AND IsOpen = 0;";
            deleteCmd.Parameters.AddWithValue("@deleteId", deleteId);
            deleteCmd.Parameters.AddWithValue("@gameId", sessionA.GameId);

            if (deleteCmd.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("Merged duplicate session could not be removed.");
        }

        tx.Commit();

        return new Session
        {
            Id = keepId,
            GameId = sessionA.GameId,
            StartedAtUtc = mergedStartedAt,
            EndedAtUtc = mergedEndedAt,
            DurationSeconds = mergedDuration,
            IsOpen = false,
            EndReason = mergedEndReason,
            Note = mergedNote
        };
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

    public IReadOnlyList<int> GetSessionYearsForGame(long gameId, TimeZoneInfo? localTimeZone = null)
    {
        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var years = new HashSet<int>();

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT StartedAtUtc FROM Sessions WHERE GameId = @gameId;";
        cmd.Parameters.AddWithValue("@gameId", gameId);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var startedUtc = ParseUtc(reader.GetString(0));
            years.Add(TimeZoneInfo.ConvertTime(startedUtc, tz).Year);
        }

        return years.OrderByDescending(static y => y).ToList();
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

}
