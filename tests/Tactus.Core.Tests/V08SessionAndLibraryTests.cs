using Tactus.Core;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class V08SessionAndLibraryTests
{
    [Fact]
    public void DiscardActiveSession_DeletesOpenSession_SuppressesPidUntilExit_AndDoesNotFireSessionClosed()
    {
        using var scope = new TempDbScope();
        var unbiased = new FakeUnbiasedClock(TimeSpan.FromSeconds(10));
        var system = new FakeSystemClock(new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero));

        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Elden Ring",
            ExePath = @"D:\Games\EldenRing\eldenring.exe",
            ExeName = "eldenring.exe",
            CreatedAtUtc = system.UtcNow
        });

        var tracker = new SessionTracker(scope.Db, unbiased, system);
        var closedEvents = new List<ClosedSessionInfo>();
        tracker.SessionClosed += info => closedEvents.Add(info);

        var matched = new Dictionary<long, int[]> { [gameId] = [4242] };
        var running = new HashSet<int> { 4242 };

        tracker.ProcessTick(matched, running);
        Assert.Equal(1, tracker.ActiveSessionCount);
        Assert.Single(scope.Db.GetOpenSessions());

        unbiased.Advance(TimeSpan.FromSeconds(10));
        system.Advance(TimeSpan.FromSeconds(10));
        tracker.ProcessTick(matched, running);

        bool discarded = tracker.DiscardActiveSession(gameId, [4242]);
        Assert.True(discarded);
        Assert.Equal(0, tracker.ActiveSessionCount);
        Assert.True(tracker.IsPidSuppressed(4242));
        Assert.Empty(scope.Db.GetSessionsByGameId(gameId));
        Assert.Empty(closedEvents);

        unbiased.Advance(TimeSpan.FromSeconds(5));
        system.Advance(TimeSpan.FromSeconds(5));
        tracker.ProcessTick(matched, running);

        Assert.Equal(0, tracker.ActiveSessionCount);
        Assert.Empty(scope.Db.GetSessionsByGameId(gameId));
        Assert.True(tracker.IsPidSuppressed(4242));
    }

    [Fact]
    public void DiscardActiveSession_AfterPidExits_EvictsSuppressedPidAndTracksRelaunchNormally()
    {
        using var scope = new TempDbScope();
        var unbiased = new FakeUnbiasedClock(TimeSpan.Zero);
        var system = new FakeSystemClock(new DateTimeOffset(2026, 12, 30, 14, 0, 0, TimeSpan.Zero));

        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Hades II",
            ExePath = @"D:\Games\Hades2\Hades2.exe",
            ExeName = "hades2.exe",
            CreatedAtUtc = system.UtcNow
        });

        var tracker = new SessionTracker(scope.Db, unbiased, system);
        var matchedRun1 = new Dictionary<long, int[]> { [gameId] = [1111] };
        var runningRun1 = new HashSet<int> { 1111 };

        tracker.ProcessTick(matchedRun1, runningRun1);
        Assert.True(tracker.DiscardActiveSession(gameId, [1111]));
        Assert.True(tracker.IsPidSuppressed(1111));

        unbiased.Advance(TimeSpan.FromSeconds(5));
        system.Advance(TimeSpan.FromSeconds(5));
        tracker.ProcessTick(new Dictionary<long, int[]>(), new HashSet<int>());

        Assert.False(tracker.IsPidSuppressed(1111));
        Assert.Equal(0, tracker.SuppressedPidCount);

        var matchedRun2 = new Dictionary<long, int[]> { [gameId] = [2222] };
        var runningRun2 = new HashSet<int> { 2222 };
        unbiased.Advance(TimeSpan.FromSeconds(5));
        system.Advance(TimeSpan.FromSeconds(5));
        tracker.ProcessTick(matchedRun2, runningRun2);

        Assert.Equal(1, tracker.ActiveSessionCount);
        var sessions = scope.Db.GetSessionsByGameId(gameId);
        Assert.Single(sessions);
        Assert.True(sessions[0].IsOpen);
    }

    [Fact]
    public void TrimSessionEnd_ReducesDurationAndPullsEndedAtBack_Atomically()
    {
        using var scope = new TempDbScope();
        var startUtc = new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Celeste",
            ExePath = @"D:\Games\Celeste\Celeste.exe",
            ExeName = "celeste.exe",
            CreatedAtUtc = startUtc
        });

        var sessionId = scope.Db.AddManualSession(gameId, startUtc, durationSeconds: 3600, utcNow: startUtc.AddHours(2), note: "AFK at end");
        var trimmed = scope.Db.TrimSessionEnd(sessionId, trimSeconds: 900);

        Assert.Equal(2700, trimmed.DurationSeconds);
        Assert.Equal(startUtc.AddSeconds(2700), trimmed.EndedAtUtc);
        Assert.Equal("AFK at end", trimmed.Note);

        var reloaded = scope.Db.GetSessionById(sessionId)!;
        Assert.Equal(2700, reloaded.DurationSeconds);
        Assert.Equal(startUtc.AddSeconds(2700), reloaded.EndedAtUtc);
    }

    [Fact]
    public void TrimSessionEnd_RejectsOpenSession_ZeroOrNegativeTrim_AndExcessiveTrim()
    {
        using var scope = new TempDbScope();
        var nowUtc = new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Balatro",
            ExePath = @"D:\Games\Balatro\Balatro.exe",
            ExeName = "balatro.exe",
            CreatedAtUtc = nowUtc
        });

        var openId = scope.Db.InsertOpenSession(gameId, nowUtc);
        Assert.Throws<InvalidOperationException>(() => scope.Db.TrimSessionEnd(openId, 10));

        var closedId = scope.Db.AddManualSession(gameId, nowUtc.AddHours(-1), durationSeconds: 120, utcNow: nowUtc);
        Assert.Throws<ArgumentOutOfRangeException>(() => scope.Db.TrimSessionEnd(closedId, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => scope.Db.TrimSessionEnd(closedId, -5));
        Assert.Throws<ArgumentOutOfRangeException>(() => scope.Db.TrimSessionEnd(closedId, 120));
        Assert.Throws<ArgumentOutOfRangeException>(() => scope.Db.TrimSessionEnd(closedId, 150));

        Assert.Equal(120, scope.Db.GetSessionById(closedId)!.DurationSeconds);
    }

    [Fact]
    public void SplitSession_SplitsAtomically_PreservesPart1Note_AndCreatesConsecutivePart2()
    {
        using var scope = new TempDbScope();
        var startUtc = new DateTimeOffset(2026, 12, 30, 8, 0, 0, TimeSpan.Zero);
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Hollow Knight",
            ExePath = @"D:\Games\HK\hollow_knight.exe",
            ExeName = "hollow_knight.exe",
            CreatedAtUtc = startUtc
        });

        var sessionId = scope.Db.AddManualSession(gameId, startUtc, durationSeconds: 3600, utcNow: startUtc.AddHours(2), note: "Boss attempts");
        var part2Id = scope.Db.SplitSession(sessionId, firstPartSeconds: 1500);

        Assert.True(part2Id > sessionId);

        var part1 = scope.Db.GetSessionById(sessionId)!;
        var part2 = scope.Db.GetSessionById(part2Id)!;

        Assert.Equal(startUtc, part1.StartedAtUtc);
        Assert.Equal(startUtc.AddSeconds(1500), part1.EndedAtUtc);
        Assert.Equal(1500, part1.DurationSeconds);
        Assert.Equal("Boss attempts", part1.Note);
        Assert.False(part1.IsOpen);

        Assert.Equal(startUtc.AddSeconds(1500), part2.StartedAtUtc);
        Assert.Equal(startUtc.AddSeconds(3600), part2.EndedAtUtc);
        Assert.Equal(2100, part2.DurationSeconds);
        Assert.Null(part2.Note);
        Assert.Equal(SessionEndReason.Manual, part2.EndReason);
        Assert.False(part2.IsOpen);
    }

    [Fact]
    public void SplitSession_RejectsOpenSession_TooShortSession_AndOutOfRangeSplitPoint()
    {
        using var scope = new TempDbScope();
        var nowUtc = new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Dead Cells",
            ExePath = @"D:\Games\DeadCells\deadcells.exe",
            ExeName = "deadcells.exe",
            CreatedAtUtc = nowUtc
        });

        var openId = scope.Db.InsertOpenSession(gameId, nowUtc);
        Assert.Throws<InvalidOperationException>(() => scope.Db.SplitSession(openId, 1));

        var oneSecId = scope.Db.AddManualSession(gameId, nowUtc.AddMinutes(-10), durationSeconds: 1, utcNow: nowUtc);
        Assert.Throws<InvalidOperationException>(() => scope.Db.SplitSession(oneSecId, 1));

        var closedId = scope.Db.AddManualSession(gameId, nowUtc.AddMinutes(-5), durationSeconds: 60, utcNow: nowUtc);
        Assert.Throws<ArgumentOutOfRangeException>(() => scope.Db.SplitSession(closedId, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => scope.Db.SplitSession(closedId, 60));
        Assert.Throws<ArgumentOutOfRangeException>(() => scope.Db.SplitSession(closedId, 90));

        Assert.Equal(3, scope.Db.GetSessionsByGameId(gameId).Count);
    }

    [Fact]
    public void MergeGames_MovesSessionsRulesOffsetTagsNotesAndMetadata_Atomically()
    {
        using var scope = new TempDbScope();
        var nowUtc = new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);

        var sourceId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Witcher 3 (DX11)",
            ExePath = @"D:\Games\Witcher3\bin\x64\witcher3.exe",
            ExeName = "witcher3.exe",
            ManualOffsetSeconds = 1800,
            Status = GameStatus.Completed,
            CompletedAtUtc = nowUtc.AddDays(-5),
            PersonalRating = 9,
            TagsCsv = "RPG, Open World",
            Notes = "DX11 playthrough notes",
            CreatedAtUtc = nowUtc.AddDays(-10)
        });

        var targetId = scope.Db.InsertGame(new Game
        {
            DisplayName = "The Witcher 3",
            ExePath = @"D:\Games\Witcher3\bin\x64_dx12\witcher3.exe",
            ExeName = "witcher3.exe",
            ManualOffsetSeconds = 3600,
            Status = GameStatus.Playing,
            TagsCsv = "rpg, Story",
            Notes = "Next-gen DX12 run",
            CreatedAtUtc = nowUtc.AddDays(-2)
        });

        scope.Db.AddManualSession(sourceId, nowUtc.AddDays(-6), 1200, nowUtc);
        scope.Db.AddManualSession(sourceId, nowUtc.AddDays(-5), 2400, nowUtc);
        scope.Db.AddManualSession(targetId, nowUtc.AddDays(-1), 600, nowUtc);

        var result = scope.Db.MergeGames(sourceId, targetId);

        Assert.Equal(2, result.MovedSessions);
        Assert.Equal(1, result.AddedRules);
        Assert.Equal(5400, result.CombinedOffsetSeconds);

        Assert.Null(scope.Db.GetGameById(sourceId));
        var mergedTarget = scope.Db.GetGameById(targetId)!;
        Assert.Equal(5400, mergedTarget.ManualOffsetSeconds);
        Assert.Equal("rpg, Story, Open World", mergedTarget.TagsCsv);
        Assert.Contains("Next-gen DX12 run", mergedTarget.Notes);
        Assert.Contains("DX11 playthrough notes", mergedTarget.Notes);
        Assert.Equal(nowUtc.AddDays(-5), mergedTarget.CompletedAtUtc);
        Assert.Equal(9, mergedTarget.PersonalRating);

        Assert.Equal(3, scope.Db.GetSessionsByGameId(targetId).Count);
        Assert.Equal(2, scope.Db.GetRulesForGame(targetId).Count);
    }

    [Fact]
    public void MergeGames_DeduplicatesMatchingTitleRegexRules_AndRejectsSelfOrOpenSessions()
    {
        using var scope = new TempDbScope();
        var nowUtc = new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);

        var sourceId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Persona 5 (Copy)",
            ExeName = "rpcs3.exe",
            TitleRegex = "Persona 5",
            MatchMode = RuleMatchMode.TitleRegex,
            CreatedAtUtc = nowUtc
        });

        var targetId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Persona 5",
            ExeName = "rpcs3.exe",
            TitleRegex = "persona 5",
            MatchMode = RuleMatchMode.TitleRegex,
            CreatedAtUtc = nowUtc
        });

        Assert.Throws<ArgumentException>(() => scope.Db.MergeGames(sourceId, sourceId));

        var openSessionId = scope.Db.InsertOpenSession(sourceId, nowUtc);
        Assert.Throws<InvalidOperationException>(() => scope.Db.MergeGames(sourceId, targetId));
        Assert.NotNull(scope.Db.GetGameById(sourceId));

        scope.Db.CloseSession(openSessionId, sourceId, 300, nowUtc.AddMinutes(5), SessionEndReason.Normal);

        var targetOpenId = scope.Db.InsertOpenSession(targetId, nowUtc.AddMinutes(10));
        Assert.Throws<InvalidOperationException>(() => scope.Db.MergeGames(sourceId, targetId));
        scope.Db.CloseSession(targetOpenId, targetId, 300, nowUtc.AddMinutes(15), SessionEndReason.Normal);

        var result = scope.Db.MergeGames(sourceId, targetId);
        Assert.Equal(1, result.MovedSessions);
        Assert.Equal(0, result.AddedRules);
        Assert.Single(scope.Db.GetRulesForGame(targetId));
    }

    [Fact]
    public void WatchedFolders_CrudNormalizesAndDeduplicatesCaseInsensitively_KeepsSchemaVersion8()
    {
        using var scope = new TempDbScope();

        Assert.Equal(TactusDb.CurrentSchemaVersion, scope.Db.GetSchemaVersion());
        Assert.Empty(scope.Db.GetWatchedFolders());

        Assert.True(scope.Db.AddWatchedFolder(@"D:\GAMES\"));
        Assert.False(scope.Db.AddWatchedFolder(@"d:\games"));
        Assert.True(scope.Db.AddWatchedFolder(@"E:\IndieGames\"));

        var folders = scope.Db.GetWatchedFolders();
        Assert.Equal(2, folders.Count);
        Assert.Equal(@"D:\GAMES", folders[0]);
        Assert.Equal(@"E:\IndieGames", folders[1]);

        Assert.True(scope.Db.RemoveWatchedFolder(@"d:\games\"));
        Assert.False(scope.Db.RemoveWatchedFolder(@"C:\NotWatched"));

        var remaining = scope.Db.GetWatchedFolders();
        Assert.Single(remaining);
        Assert.Equal(@"E:\IndieGames", remaining[0]);
        Assert.Equal(TactusDb.CurrentSchemaVersion, scope.Db.GetSchemaVersion());
    }

    [Fact]
    public void FilterUntrackedExecutablePaths_ExcludesDirectExeAndFolderRuleMatches()
    {
        var rules = new List<GameRule>
        {
            new()
            {
                Id = 1,
                GameId = 1,
                ExePath = @"d:\games\pes2018\pes2018.exe",
                ExeName = "pes2018.exe",
                MatchMode = RuleMatchMode.Executable
            },
            new()
            {
                Id = 2,
                GameId = 2,
                ExePath = @"d:\games\stellar blade",
                ExeName = "stellar blade",
                MatchMode = RuleMatchMode.Folder
            }
        };

        var discovered = new[]
        {
            @"D:\GAMES\PES2018\PES2018.exe",
            @"D:\GAMES\Stellar Blade\SB\Binaries\Win64\SB-Win64-Shipping.exe",
            @"D:\GAMES\MotoGP 26\motogp26.exe",
            @"d:\games\motogp 26\motogp26.exe"
        };

        var untracked = LibraryFilter.FilterUntrackedExecutablePaths(discovered, rules);
        var only = Assert.Single(untracked);
        Assert.Equal(@"D:\GAMES\MotoGP 26\motogp26.exe", only);
    }

    [Fact]
    public void BulkUpdateStatus_SetsCompletedAtOnlyForCompleted_AndClearsForOtherStatuses()
    {
        using var scope = new TempDbScope();
        var nowUtc = new DateTimeOffset(2026, 12, 30, 15, 0, 0, TimeSpan.Zero);

        var id1 = scope.Db.InsertGame(new Game
        {
            DisplayName = "Game A",
            ExePath = @"D:\Games\A\a.exe",
            ExeName = "a.exe",
            Status = GameStatus.Playing,
            CreatedAtUtc = nowUtc
        });
        var id2 = scope.Db.InsertGame(new Game
        {
            DisplayName = "Game B",
            ExePath = @"D:\Games\B\b.exe",
            ExeName = "b.exe",
            Status = GameStatus.Completed,
            CompletedAtUtc = nowUtc.AddDays(-20),
            CreatedAtUtc = nowUtc
        });

        int updated = scope.Db.BulkUpdateStatus([id1, id2], GameStatus.Completed, nowUtc);
        Assert.Equal(2, updated);

        var g1 = scope.Db.GetGameById(id1)!;
        var g2 = scope.Db.GetGameById(id2)!;
        Assert.Equal(GameStatus.Completed, g1.Status);
        Assert.Equal(nowUtc, g1.CompletedAtUtc);
        Assert.Equal(GameStatus.Completed, g2.Status);
        Assert.Equal(nowUtc.AddDays(-20), g2.CompletedAtUtc);

        int cleared = scope.Db.BulkUpdateStatus([id1, id2], GameStatus.OnHold, nowUtc.AddHours(1));
        Assert.Equal(2, cleared);
        Assert.Null(scope.Db.GetGameById(id1)!.CompletedAtUtc);
        Assert.Null(scope.Db.GetGameById(id2)!.CompletedAtUtc);
        Assert.Equal(GameStatus.OnHold, scope.Db.GetGameById(id1)!.Status);
    }

    [Fact]
    public void BulkAddTagAndBulkSetHidden_UpdatesMultipleGamesWithoutDuplicateTags()
    {
        using var scope = new TempDbScope();
        var nowUtc = new DateTimeOffset(2026, 12, 30, 15, 0, 0, TimeSpan.Zero);

        var id1 = scope.Db.InsertGame(new Game
        {
            DisplayName = "Game One",
            ExePath = @"D:\Games\One\one.exe",
            ExeName = "one.exe",
            TagsCsv = "Action",
            CreatedAtUtc = nowUtc
        });
        var id2 = scope.Db.InsertGame(new Game
        {
            DisplayName = "Game Two",
            ExePath = @"D:\Games\Two\two.exe",
            ExeName = "two.exe",
            TagsCsv = "RPG, Indie",
            CreatedAtUtc = nowUtc
        });

        Assert.Equal(2, scope.Db.BulkAddTag([id1, id2], "  indie  "));
        Assert.Equal("Action, indie", scope.Db.GetGameById(id1)!.TagsCsv);
        Assert.Equal("RPG, Indie", scope.Db.GetGameById(id2)!.TagsCsv);

        Assert.Equal(2, scope.Db.BulkSetHidden([id1, id2], isHidden: true));
        Assert.True(scope.Db.GetGameById(id1)!.IsHidden);
        Assert.True(scope.Db.GetGameById(id2)!.IsHidden);

        Assert.Equal(2, scope.Db.BulkSetHidden([id1, id2], isHidden: false));
        Assert.False(scope.Db.GetGameById(id1)!.IsHidden);
        Assert.False(scope.Db.GetGameById(id2)!.IsHidden);
    }
}
