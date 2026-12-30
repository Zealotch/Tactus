using Tactus.Core;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class V05FeaturesTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;
    private readonly TactusDb _db;

    public V05FeaturesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"tactus_v05_tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "tactus.db");
        _db = new TactusDb(_dbPath);
        _db.Initialize();
    }

    public void Dispose()
    {
        _db.Dispose();
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
        }
    }

    private long InsertSampleGame(string name, string exeName = "game.exe")
    {
        return _db.InsertGame(new Game
        {
            DisplayName = name,
            ExeName = exeName,
            ExePath = $@"C:\Games\{name}\{exeName}",
            CreatedAtUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)
        });
    }

    private static DateTimeOffset LocalDateTime(DateOnly date, int hour, int minute)
    {
        var dt = new DateTime(date.Year, date.Month, date.Day, hour, minute, 0, DateTimeKind.Local);
        return new DateTimeOffset(dt).ToUniversalTime();
    }

    [Fact]
    public void GetGameWeeklyActivity_BucketsChronologicallyByLocalMondayToSunday_AndMarksPeak()
    {
        var gameId = InsertSampleGame("Hollow Knight");
        var wednesday = new DateOnly(2026, 12, 30);
        var currentWeekMonday = new DateOnly(2026, 12, 28);
        var prevWeekSunday = currentWeekMonday.AddDays(-1);
        var peakWeekMonday = currentWeekMonday.AddDays(-4 * 7);
        var outOfRangeWeek = currentWeekMonday.AddDays(-12 * 7);

        var nowUtc = LocalDateTime(wednesday, 14, 0);

        _db.AddManualSession(gameId, LocalDateTime(currentWeekMonday, 0, 15), 1800, nowUtc);
        _db.AddManualSession(gameId, LocalDateTime(prevWeekSunday, 23, 30), 2400, nowUtc);
        _db.AddManualSession(gameId, LocalDateTime(peakWeekMonday, 19, 0), 3600, nowUtc);
        _db.AddManualSession(gameId, LocalDateTime(peakWeekMonday.AddDays(3), 20, 0), 1800, nowUtc);
        _db.AddManualSession(gameId, LocalDateTime(outOfRangeWeek, 12, 0), 7200, nowUtc);

        var entries = _db.GetGameWeeklyActivity(gameId, weeks: 12, utcNow: nowUtc);

        Assert.Equal(12, entries.Count);
        for (int i = 0; i < 12; i++)
        {
            Assert.Equal(DayOfWeek.Monday, entries[i].WeekStartLocal.DayOfWeek);
            if (i > 0)
                Assert.Equal(7, entries[i].WeekStartLocal.DayNumber - entries[i - 1].WeekStartLocal.DayNumber);
        }

        Assert.Equal(currentWeekMonday, entries[^1].WeekStartLocal);
        Assert.Equal("Dec 28", entries[^1].WeekLabel);
        Assert.Equal(1800, entries[^1].TotalSeconds);
        Assert.Equal(1, entries[^1].SessionCount);

        Assert.Equal(currentWeekMonday.AddDays(-7), entries[^2].WeekStartLocal);
        Assert.Equal(2400, entries[^2].TotalSeconds);
        Assert.Equal(1, entries[^2].SessionCount);

        var peakEntry = entries[11 - 4];
        Assert.Equal(peakWeekMonday, peakEntry.WeekStartLocal);
        Assert.Equal(5400, peakEntry.TotalSeconds);
        Assert.Equal(2, peakEntry.SessionCount);
        Assert.True(peakEntry.IsPeak);
        Assert.Equal(1.0, peakEntry.RelativeBarRatio, precision: 6);

        Assert.Single(entries, e => e.IsPeak);
        Assert.Equal(0, entries[0].TotalSeconds);
        Assert.Equal(0.0, entries[0].RelativeBarRatio);
    }

    [Fact]
    public void GetGameWeeklyActivity_IncludesRunningOpenSessionInCurrentWeek()
    {
        var gameId = InsertSampleGame("Celeste");
        var wednesday = new DateOnly(2026, 12, 30);
        var startedUtc = LocalDateTime(wednesday, 15, 0);
        var nowUtc = startedUtc.AddMinutes(25);

        var openId = _db.InsertOpenSession(gameId, startedUtc);
        _db.CheckpointSession(openId, gameId, 60, startedUtc.AddSeconds(60));

        var entries = _db.GetGameWeeklyActivity(gameId, weeks: 12, utcNow: nowUtc);

        Assert.Equal(12, entries.Count);
        var current = entries[^1];
        Assert.Equal(1500, current.TotalSeconds);
        Assert.Equal(1, current.SessionCount);
        Assert.True(current.IsPeak);
        Assert.Equal(1.0, current.RelativeBarRatio, precision: 6);
    }

    [Fact]
    public void MergeClosedSessions_SumsActualPlayedDurations_WithoutInflatingGap()
    {
        var gameId = InsertSampleGame("Elden Ring");
        var t0 = new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.Zero);
        var t1 = t0.AddHours(4);

        var id1 = _db.InsertOpenSession(gameId, t0);
        Assert.True(_db.CloseSession(id1, gameId, 900, t0.AddSeconds(900), SessionEndReason.CrashRecovery));
        Assert.True(_db.UpdateClosedSession(id1, 900, "Before crash"));

        var id2 = _db.InsertOpenSession(gameId, t1);
        Assert.True(_db.CloseSession(id2, gameId, 1200, t1.AddSeconds(1200), SessionEndReason.Normal));
        Assert.True(_db.UpdateClosedSession(id2, 1200, "After reboot"));

        var merged = _db.MergeClosedSessions(id2, id1);

        Assert.Equal(id1, merged.Id);
        Assert.Equal(gameId, merged.GameId);
        Assert.Equal(t0, merged.StartedAtUtc);
        Assert.Equal(t1.AddSeconds(1200), merged.EndedAtUtc);
        Assert.Equal(2100, merged.DurationSeconds);
        Assert.False(merged.IsOpen);
        Assert.Equal(SessionEndReason.Normal, merged.EndReason);
        Assert.Equal("Before crash | After reboot", merged.Note);

        var remaining = _db.GetSessionsByGameId(gameId);
        Assert.Single(remaining);
        Assert.Equal(2100, remaining[0].DurationSeconds);
    }

    [Fact]
    public void MergeClosedSessions_DeduplicatesIdenticalNotes_AndClampsToMaxLength()
    {
        var gameId = InsertSampleGame("Hades");
        var nowUtc = new DateTimeOffset(2026, 12, 29, 18, 0, 0, TimeSpan.Zero);

        var dupA = _db.AddManualSession(gameId, nowUtc.AddHours(-5), 600, nowUtc, "Heat 16 run");
        var dupB = _db.AddManualSession(gameId, nowUtc.AddHours(-4), 900, nowUtc, "  heat 16 run  ");
        var mergedDup = _db.MergeClosedSessions(dupA, dupB);
        Assert.Equal("Heat 16 run", mergedDup.Note);

        var longNote1 = new string('A', 150);
        var longNote2 = new string('B', 150);
        var longA = _db.AddManualSession(gameId, nowUtc.AddHours(-3), 300, nowUtc, longNote1);
        var longB = _db.AddManualSession(gameId, nowUtc.AddHours(-2), 400, nowUtc, longNote2);
        var mergedLong = _db.MergeClosedSessions(longA, longB);

        Assert.NotNull(mergedLong.Note);
        Assert.True(mergedLong.Note!.Length <= TactusDb.MaxSessionNoteLength);
        Assert.Contains(" | ", mergedLong.Note);
    }

    [Fact]
    public void MergeClosedSessions_RejectsOpenSession_DifferentGames_AndInvalidIds()
    {
        var game1 = InsertSampleGame("Game One", "one.exe");
        var game2 = InsertSampleGame("Game Two", "two.exe");
        var nowUtc = new DateTimeOffset(2026, 12, 29, 18, 0, 0, TimeSpan.Zero);

        var closed1 = _db.AddManualSession(game1, nowUtc.AddHours(-3), 600, nowUtc);
        var open1 = _db.InsertOpenSession(game1, nowUtc.AddMinutes(-10));
        var closed2 = _db.AddManualSession(game2, nowUtc.AddHours(-2), 600, nowUtc);

        Assert.Throws<InvalidOperationException>(() => _db.MergeClosedSessions(closed1, open1));
        Assert.Throws<InvalidOperationException>(() => _db.MergeClosedSessions(open1, closed1));
        Assert.Throws<InvalidOperationException>(() => _db.MergeClosedSessions(closed1, closed2));
        Assert.Throws<ArgumentException>(() => _db.MergeClosedSessions(closed1, closed1));
        Assert.Throws<KeyNotFoundException>(() => _db.MergeClosedSessions(closed1, 999999));

        Assert.Equal(2, _db.GetSessionsByGameId(game1).Count);
        Assert.Single(_db.GetSessionsByGameId(game2));
    }

    [Fact]
    public void TrackingOverlaySetting_DefaultsToTrue_AndPersistsAcrossReopen()
    {
        Assert.Equal(TactusDb.CurrentSchemaVersion, _db.GetSchemaVersion());
        Assert.True(_db.IsTrackingOverlayEnabled());

        _db.SetTrackingOverlayEnabled(false);
        Assert.False(_db.IsTrackingOverlayEnabled());

        using (var reopened = new TactusDb(_dbPath))
        {
            Assert.False(reopened.IsTrackingOverlayEnabled());
            reopened.SetTrackingOverlayEnabled(true);
        }

        Assert.True(_db.IsTrackingOverlayEnabled());
    }
}
