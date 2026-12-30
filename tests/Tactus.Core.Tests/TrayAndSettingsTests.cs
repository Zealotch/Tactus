using Microsoft.Data.Sqlite;
using Tactus.Core;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class TrayAndSettingsTests : IDisposable
{
    private readonly string _tempRoot;

    public TrayAndSettingsTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "tactus-tray-settings-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
        }
    }

    [Fact]
    public void Initialize_MigratesV6DatabaseToV7IdempotentlyPreservingAllData()
    {
        var dbPath = Path.Combine(_tempRoot, "legacy-v6.db");
        using (var seedDb = new TactusDb(dbPath))
        {
            seedDb.Initialize();
            var gameId = seedDb.InsertGame(new Game
            {
                DisplayName = "Hades",
                ExePath = @"D:\Games\Hades\Hades.exe",
                ExeName = "Hades.exe",
                ManualOffsetSeconds = 1200
            });
            seedDb.AddManualSession(gameId, new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero), 1800, note: "Boss run");

            using var conn = seedDb.OpenConnection();
            using var downgrade = conn.CreateCommand();
            downgrade.CommandText = """
                DROP TABLE IF EXISTS AppSettings;
                PRAGMA user_version = 6;
                """;
            downgrade.ExecuteNonQuery();
            Assert.Equal(6, seedDb.GetSchemaVersion());
        }

        using var migratedDb = new TactusDb(dbPath);
        migratedDb.Initialize();
        Assert.Equal(TactusDb.CurrentSchemaVersion, migratedDb.GetSchemaVersion());
        Assert.False(migratedDb.IsGlobalTrackingPaused());

        migratedDb.Initialize();
        Assert.Equal(TactusDb.CurrentSchemaVersion, migratedDb.GetSchemaVersion());

        var games = migratedDb.GetAllGames(includeHidden: true);
        var game = Assert.Single(games);
        Assert.Equal("Hades", game.DisplayName);
        Assert.Equal(1200, game.ManualOffsetSeconds);

        var rules = migratedDb.GetRulesForGame(game.Id);
        Assert.Single(rules);

        var sessions = migratedDb.GetSessionsForGame(game.Id);
        var session = Assert.Single(sessions);
        Assert.Equal(1800, session.DurationSeconds);
        Assert.Equal("Boss run", session.Note);
    }

    [Fact]
    public void GlobalTrackingPaused_PersistsAcrossConnectionsAndV6BackupRestoreDefaultsToFalse()
    {
        var dbPath = Path.Combine(_tempRoot, "settings.db");
        using var db1 = new TactusDb(dbPath);
        db1.Initialize();
        Assert.False(db1.IsGlobalTrackingPaused());

        db1.SetGlobalTrackingPaused(true);
        Assert.True(db1.IsGlobalTrackingPaused());
        Assert.Equal("1", db1.GetSetting(TactusDb.GlobalTrackingPausedSettingKey));

        using var db2 = new TactusDb(dbPath);
        Assert.True(db2.IsGlobalTrackingPaused());

        var v6BackupPath = Path.Combine(_tempRoot, "v6-backup.json");
        File.WriteAllText(v6BackupPath, """
            {
              "schemaVersion": 6,
              "exportedAtUtc": "2026-12-20T00:00:00+00:00",
              "games": [
                {
                  "id": 1,
                  "displayName": "Celeste",
                  "exePath": "c:\\games\\celeste\\celeste.exe",
                  "exeName": "celeste.exe",
                  "matchMode": 0,
                  "manualOffsetSeconds": 300,
                  "status": 1,
                  "tagsCsv": "Indie",
                  "notes": "",
                  "isHidden": false,
                  "isTrackingPaused": false,
                  "createdAtUtc": "2026-12-01T00:00:00+00:00"
                }
              ],
              "sessions": []
            }
            """);

        var backupService = new BackupService(db2);
        backupService.Import(v6BackupPath);

        Assert.False(db2.IsGlobalTrackingPaused());
        Assert.Single(db2.GetAllGames(includeHidden: true));

        db2.SetGlobalTrackingPaused(true);
        var v7BackupPath = Path.Combine(_tempRoot, "v7-backup.json");
        backupService.Export(v7BackupPath);

        db2.SetGlobalTrackingPaused(false);
        Assert.False(db2.IsGlobalTrackingPaused());

        backupService.Import(v7BackupPath);
        Assert.True(db2.IsGlobalTrackingPaused());
    }

    [Fact]
    public void SessionTracker_GlobalPauseClosesActiveSessionsCleanlyAndBlocksNewSessionsUntilResumed()
    {
        var dbPath = Path.Combine(_tempRoot, "pause-tracker.db");
        using var db = new TactusDb(dbPath);
        db.Initialize();

        var gameId = db.InsertGame(new Game
        {
            DisplayName = "MotoGP 26",
            ExePath = @"D:\Games\MotoGP 26\motogp26-Win64-Shipping.exe",
            ExeName = "motogp26-Win64-Shipping.exe"
        });

        var unbiased = new FakeUnbiasedClock(TimeSpan.FromSeconds(100));
        var systemClock = new FakeSystemClock(new DateTimeOffset(2026, 12, 30, 8, 0, 0, TimeSpan.Zero));
        var tracker = new SessionTracker(db, unbiased, systemClock);

        tracker.ProcessTick(new HashSet<long> { gameId });
        Assert.Equal(1, tracker.ActiveSessionCount);

        unbiased.Advance(TimeSpan.FromSeconds(10));
        systemClock.Advance(TimeSpan.FromSeconds(10));
        tracker.ProcessTick(new HashSet<long> { gameId });

        unbiased.Advance(TimeSpan.FromSeconds(10));
        systemClock.Advance(TimeSpan.FromSeconds(10));
        tracker.SetGlobalPause(true);

        Assert.True(tracker.IsGloballyPaused);
        Assert.Equal(0, tracker.ActiveSessionCount);

        var sessionsAfterPause = db.GetSessionsForGame(gameId);
        var closedSession = Assert.Single(sessionsAfterPause);
        Assert.False(closedSession.IsOpen);
        Assert.Equal(SessionEndReason.Normal, closedSession.EndReason);
        Assert.Equal(20, closedSession.DurationSeconds);

        unbiased.Advance(TimeSpan.FromSeconds(15));
        systemClock.Advance(TimeSpan.FromSeconds(15));
        tracker.ProcessTick(new HashSet<long> { gameId });
        Assert.Equal(0, tracker.ActiveSessionCount);
        Assert.Single(db.GetSessionsForGame(gameId));

        tracker.SetGlobalPause(false);
        Assert.False(tracker.IsGloballyPaused);

        unbiased.Advance(TimeSpan.FromSeconds(5));
        systemClock.Advance(TimeSpan.FromSeconds(5));
        tracker.ProcessTick(new HashSet<long> { gameId });
        Assert.Equal(1, tracker.ActiveSessionCount);
        Assert.Equal(2, db.GetSessionsForGame(gameId).Count);
    }

    [Fact]
    public void TrayStatusFormatter_FormatsPausedIdleSingleAndMultiGameStatesAccurately()
    {
        Assert.Equal(
            "Tactus — Tracking Paused",
            TrayStatusFormatter.FormatTooltip(true, [new ActiveTrayGame("Hades", 900)], 5));
        Assert.Equal(
            "Tracking Paused",
            TrayStatusFormatter.FormatMenuStatus(true, [new ActiveTrayGame("Hades", 900)], 5));

        Assert.Equal(
            "Tactus — Idle",
            TrayStatusFormatter.FormatTooltip(false, [], 0));
        Assert.Equal(
            "Tactus — Idle (Monitoring 1 game)",
            TrayStatusFormatter.FormatTooltip(false, [], 1));
        Assert.Equal(
            "Tactus — Idle (Monitoring 7 games)",
            TrayStatusFormatter.FormatTooltip(false, [], 7));
        Assert.Equal(
            "Idle • 7 games tracked",
            TrayStatusFormatter.FormatMenuStatus(false, [], 7));

        Assert.Equal(
            "Tactus — Playing: MotoGP 26 (14m)",
            TrayStatusFormatter.FormatTooltip(false, [new ActiveTrayGame("MotoGP 26", 14 * 60)], 7));
        Assert.Equal(
            "Playing: MotoGP 26 (1h 5m)",
            TrayStatusFormatter.FormatMenuStatus(false, [new ActiveTrayGame("MotoGP 26", 65 * 60)], 7));

        Assert.Equal(
            "Tactus — Playing 3 games (Hades +2)",
            TrayStatusFormatter.FormatTooltip(false, [
                new ActiveTrayGame("Hades", 300),
                new ActiveTrayGame("Celeste", 120),
                new ActiveTrayGame("Balatro", 60)
            ], 7));
    }

    [Fact]
    public void TrayStatusFormatter_TruncatesVeryLongGameTitlesWithin127CharWin32Limit()
    {
        var veryLongTitle = new string('X', 200);

        var singleTip = TrayStatusFormatter.FormatTooltip(
            isGloballyPaused: false,
            [new ActiveTrayGame(veryLongTitle, 3720)],
            trackedGameCount: 10);

        Assert.True(singleTip.Length <= TrayStatusFormatter.MaxTooltipLength);
        Assert.StartsWith("Tactus — Playing: ", singleTip, StringComparison.Ordinal);
        Assert.EndsWith("... (1h 2m)", singleTip, StringComparison.Ordinal);

        var multiTip = TrayStatusFormatter.FormatTooltip(
            isGloballyPaused: false,
            [new ActiveTrayGame(veryLongTitle, 600), new ActiveTrayGame("Other", 300)],
            trackedGameCount: 10);

        Assert.True(multiTip.Length <= TrayStatusFormatter.MaxTooltipLength);
        Assert.StartsWith("Tactus — Playing 2 games (", multiTip, StringComparison.Ordinal);
        Assert.EndsWith("... +1)", multiTip, StringComparison.Ordinal);
    }

    [Fact]
    public void AppSettings_WalConcurrentReadsWritesAndRuleMatcherTrackedCountAreConsistent()
    {
        var dbPath = Path.Combine(_tempRoot, "wal-settings.db");
        using var dbWriter = new TactusDb(dbPath);
        dbWriter.Initialize();
        using var dbReader = new TactusDb(dbPath);

        var g1 = dbWriter.InsertGame(new Game
        {
            DisplayName = "Elden Ring",
            ExePath = @"D:\Games\EldenRing\eldenring.exe",
            ExeName = "eldenring.exe"
        });
        var g2 = dbWriter.InsertGame(new Game
        {
            DisplayName = "Paused Game",
            ExePath = @"D:\Games\Paused\paused.exe",
            ExeName = "paused.exe",
            IsTrackingPaused = true
        });

        var matcher = new RuleMatcher(dbReader);
        Assert.Equal(1, matcher.TrackedGameCount);
        Assert.Equal("Elden Ring", matcher.GetGameDisplayName(g1));
        Assert.Equal("Paused Game", matcher.GetGameDisplayName(g2));

        for (var i = 0; i < 10; i++)
        {
            var expected = i % 2 == 0;
            dbWriter.SetGlobalTrackingPaused(expected);
            Assert.Equal(expected, dbReader.IsGlobalTrackingPaused());
        }
    }

    private sealed class FakeUnbiasedClock(TimeSpan initial) : IUnbiasedClock
    {
        private TimeSpan _current = initial;
        public TimeSpan GetUnbiasedTime() => _current;
        public void Advance(TimeSpan delta) => _current += delta;
    }

    private sealed class FakeSystemClock(DateTimeOffset initial) : ISystemClock
    {
        private DateTimeOffset _current = initial;
        public DateTimeOffset UtcNow => _current;
        public void Advance(TimeSpan delta) => _current += delta;
    }
}
