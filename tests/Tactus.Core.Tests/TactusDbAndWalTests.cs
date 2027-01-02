using System.Collections.Concurrent;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class TactusDbAndWalTests
{
    [Fact]
    public async Task SqliteWalConcurrency_PhysicalTempDatabase_ParallelReadersAndWriters_ZeroSqliteBusy()
    {
        using var scope = new TempDbScope();

        Assert.DoesNotContain(":memory:", scope.Paths.DatabasePath, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(scope.Paths.DatabasePath));
        Assert.Equal(TactusDb.CurrentSchemaVersion, scope.Db.GetSchemaVersion());

        using (var conn = scope.Db.OpenConnection())
        {
            using var journalCmd = conn.CreateCommand();
            journalCmd.CommandText = "PRAGMA journal_mode;";
            var mode = (string)journalCmd.ExecuteScalar()!;
            Assert.Equal("wal", mode, ignoreCase: true);

            using var tablesCmd = conn.CreateCommand();
            tablesCmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name;";
            using var reader = tablesCmd.ExecuteReader();
            var tables = new List<string>();
            while (reader.Read())
                tables.Add(reader.GetString(0));

            Assert.Equal(["AppSettings", "GameRules", "Games", "ScreenshotCache", "Sessions", "TierListEntries", "TierLists"], tables);
        }

        var seedGameIds = new long[4];
        for (int i = 0; i < seedGameIds.Length; i++)
        {
            seedGameIds[i] = scope.Db.InsertGame(new Game
            {
                DisplayName = $"Seed Game {i}",
                ExePath = $@"C:\Games\Seed{i}\seed{i}.exe",
                ExeName = $"seed{i}.exe"
            });
        }

        using var startGate = new ManualResetEventSlim(false);
        var errors = new ConcurrentBag<Exception>();
        var tasks = new List<Task>();

        const int writerCount = 6;
        const int writesPerWriter = 25;
        const int readerCount = 6;
        const int readsPerReader = 40;

        for (int w = 0; w < writerCount; w++)
        {
            int writerIndex = w;
            tasks.Add(Task.Run(() =>
            {
                startGate.Wait();
                try
                {
                    var gameId = scope.Db.InsertGame(new Game
                    {
                        DisplayName = $"ConcurrentWriter_{writerIndex}",
                        ExePath = $@"C:\Games\Writer{writerIndex}\game_{writerIndex}.exe",
                        ExeName = $"game_{writerIndex}.exe"
                    });

                    for (int op = 0; op < writesPerWriter; op++)
                    {
                        var now = DateTimeOffset.UtcNow;
                        var sessionId = scope.Db.InsertOpenSession(gameId, now);
                        Assert.True(scope.Db.CheckpointSession(sessionId, gameId, op + 1, now.AddSeconds(op + 1)));
                        Assert.True(scope.Db.CloseSession(sessionId, gameId, op + 5, now.AddSeconds(op + 5), SessionEndReason.Normal));
                    }
                }
                catch (Exception ex)
                {
                    errors.Add(ex);
                }
            }));
        }

        for (int r = 0; r < readerCount; r++)
        {
            int readerIndex = r;
            tasks.Add(Task.Run(() =>
            {
                startGate.Wait();
                try
                {
                    for (int op = 0; op < readsPerReader; op++)
                    {
                        var games = scope.Db.GetAllGames();
                        Assert.True(games.Count >= 4);
                        _ = scope.Db.GetOpenSessions();
                        _ = scope.Db.GetSessionsByGameId(seedGameIds[readerIndex % seedGameIds.Length]);
                    }
                }
                catch (Exception ex)
                {
                    errors.Add(ex);
                }
            }));
        }

        startGate.Set();
        await Task.WhenAll(tasks);

        Assert.Empty(errors);
        Assert.Equal(4 + writerCount, scope.Db.GetAllGames().Count);
        Assert.Equal(writerCount * writesPerWriter, scope.Db.GetAllSessions().Count);
    }

    [Fact]
    public void MergeGame_MovesSessionsAddsManualOffsetAndDeletesSourceAtomically_RejectsInvalidIds()
    {
        using var scope = new TempDbScope();
        var t0 = new DateTimeOffset(2026, 12, 29, 8, 0, 0, TimeSpan.Zero);

        var sourceId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Hollow Knight (Old Path)",
            ExePath = @"D:\OldGames\Hollow Knight\hollow_knight.exe",
            ExeName = "hollow_knight.exe",
            ManualOffsetSeconds = 1200,
            CreatedAtUtc = t0
        });

        var targetId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Hollow Knight",
            ExePath = @"C:\Games\Hollow Knight\hollow_knight.exe",
            ExeName = "hollow_knight.exe",
            ManualOffsetSeconds = 600,
            CreatedAtUtc = t0
        });

        var s1 = scope.Db.InsertOpenSession(sourceId, t0);
        Assert.True(scope.Db.CloseSession(s1, sourceId, 300, t0.AddMinutes(5), SessionEndReason.Normal));
        var s2 = scope.Db.InsertOpenSession(sourceId, t0.AddHours(1));
        Assert.True(scope.Db.CloseSession(s2, sourceId, 900, t0.AddHours(1).AddMinutes(15), SessionEndReason.Normal));

        var t1 = scope.Db.InsertOpenSession(targetId, t0.AddHours(2));
        Assert.True(scope.Db.CloseSession(t1, targetId, 1800, t0.AddHours(2).AddMinutes(30), SessionEndReason.Normal));

        Assert.Throws<ArgumentException>(() => scope.Db.MergeGame(targetId, targetId));
        Assert.Throws<KeyNotFoundException>(() => scope.Db.MergeGame(99999, targetId));
        Assert.Throws<KeyNotFoundException>(() => scope.Db.MergeGame(sourceId, 99999));

        scope.Db.MergeGame(sourceId, targetId);

        Assert.Null(scope.Db.GetGameById(sourceId));

        var mergedTarget = scope.Db.GetGameById(targetId)!;
        Assert.Equal(1800, mergedTarget.ManualOffsetSeconds);

        var sessions = scope.Db.GetSessionsByGameId(targetId);
        Assert.Equal(3, sessions.Count);
        Assert.Equal(3000, sessions.Sum(static s => s.DurationSeconds));
    }

    [Fact]
    public void Win32UnbiasedClock_QueryUnbiasedInterruptTime_ReturnsNonNegativeTimeSpan()
    {
        var clock = new Win32UnbiasedClock();
        var t1 = clock.GetUnbiasedTime();
        var t2 = clock.GetUnbiasedTime();

        Assert.True(t1 >= TimeSpan.Zero);
        Assert.True(t2 >= t1);
    }

    [Fact]
    public void WalMode_PersistsAcrossFreshConnections_WithoutReExecutingWalPragma()
    {
        using var scope = new TempDbScope();

        using var secondDbHandle = new TactusDb(scope.Paths.DatabasePath);
        using var conn = secondDbHandle.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode;";
        var mode = (string)cmd.ExecuteScalar()!;
        Assert.Equal("wal", mode, ignoreCase: true);
    }

    [Fact]
    public void SessionGuards_RejectWrongGameIdAndAlreadyClosedSessions()
    {
        using var scope = new TempDbScope();
        var t0 = new DateTimeOffset(2026, 12, 29, 11, 0, 0, TimeSpan.Zero);

        var gameA = scope.Db.InsertGame(new Game
        {
            DisplayName = "Game A",
            ExePath = @"C:\Games\A\a.exe",
            ExeName = "a.exe",
            CreatedAtUtc = t0
        });
        var gameB = scope.Db.InsertGame(new Game
        {
            DisplayName = "Game B",
            ExePath = @"C:\Games\B\b.exe",
            ExeName = "b.exe",
            CreatedAtUtc = t0
        });

        var sessionId = scope.Db.InsertOpenSession(gameA, t0);

        Assert.False(scope.Db.CheckpointSession(sessionId, gameB, 999, t0.AddSeconds(999)));
        Assert.False(scope.Db.CloseSession(sessionId, gameB, 999, t0.AddSeconds(999), SessionEndReason.Normal));

        var stillOpen = scope.Db.GetSessionById(sessionId)!;
        Assert.True(stillOpen.IsOpen);
        Assert.Equal(0, stillOpen.DurationSeconds);

        Assert.True(scope.Db.CheckpointSession(sessionId, gameA, 60, t0.AddSeconds(60)));
        Assert.True(scope.Db.CloseSession(sessionId, gameA, 75, t0.AddSeconds(75), SessionEndReason.Normal));

        Assert.False(scope.Db.CheckpointSession(sessionId, gameA, 500, t0.AddSeconds(500)));
        Assert.False(scope.Db.CloseSession(sessionId, gameA, 500, t0.AddSeconds(500), SessionEndReason.AppShutdown));

        var finalSession = scope.Db.GetSessionById(sessionId)!;
        Assert.False(finalSession.IsOpen);
        Assert.Equal(75, finalSession.DurationSeconds);
        Assert.Equal(SessionEndReason.Normal, finalSession.EndReason);
    }

    [Fact]
    public void GameIntegrityAndExeNameSync_EnforcedOnInsertAndUpdate()
    {
        using var scope = new TempDbScope();

        var id = scope.Db.InsertGame(new Game
        {
            DisplayName = "Elden Ring",
            ExePath = @"C:\Games\EldenRing\start_protected_game.exe",
            ExeName = "stale_name.exe",
            IconCachePath = "42.png"
        });

        var inserted = scope.Db.GetGameById(id)!;
        Assert.Equal("start_protected_game.exe", inserted.ExeName);

        var updated = scope.Db.UpdateGame(inserted with
        {
            ExePath = @"D:\SteamLibrary\EldenRing\Game\eldenring.exe",
            ExeName = "stale_name.exe"
        });
        Assert.True(updated);

        var afterUpdate = scope.Db.GetGameById(id)!;
        Assert.Equal("eldenring.exe", afterUpdate.ExeName);
        Assert.Equal(@"d:\steamlibrary\eldenring\game\eldenring.exe", afterUpdate.ExePath);

        Assert.Throws<ArgumentException>(() => scope.Db.InsertGame(new Game
        {
            DisplayName = "Orphan",
            ExePath = null,
            ExeName = "orphan.exe",
            TitleRegex = null
        }));

        Assert.Throws<ArgumentException>(() => scope.Db.UpdateGame(afterUpdate with
        {
            ExePath = null,
            TitleRegex = null
        }));

        Assert.Throws<ArgumentOutOfRangeException>(() => scope.Db.InsertGame(new Game
        {
            DisplayName = "Negative Offset",
            ExePath = @"C:\Games\Neg\neg.exe",
            ExeName = "neg.exe",
            ManualOffsetSeconds = -1
        }));

        Assert.Throws<ArgumentOutOfRangeException>(() => scope.Db.UpdateGame(afterUpdate with
        {
            ManualOffsetSeconds = -10
        }));

        string[] invalidIcons = [@"C:\icons\42.png", @"icons\42.png", "icons/42.png", @"..\42.png", "..", ""];
        foreach (var badIcon in invalidIcons)
        {
            Assert.Throws<ArgumentException>(() => scope.Db.InsertGame(new Game
            {
                DisplayName = "Bad Icon Insert",
                ExePath = @"C:\Games\BadIcon\bad.exe",
                ExeName = "bad.exe",
                IconCachePath = badIcon
            }));

            Assert.Throws<ArgumentException>(() => scope.Db.UpdateGame(afterUpdate with
            {
                IconCachePath = badIcon
            }));
        }
    }
}
