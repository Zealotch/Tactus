using Microsoft.Data.Sqlite;
using Tactus.Core;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class V10DogfoodWave1Tests
{
    [Fact]
    public void CompletionDateEditor_ClampsLeapYearAndShortMonths()
    {
        // 2024-02-29 -> 2025-02-28
        Assert.Equal(new DateOnly(2024, 2, 29), DossierDisplayHelpers.ClampCompletionDate(2024, 2, 29));
        Assert.Equal(new DateOnly(2025, 2, 28), DossierDisplayHelpers.ClampCompletionDate(2025, 2, 29));

        // 2026-01-31 -> 2026-04-30 and 2026-02-28
        Assert.Equal(new DateOnly(2026, 4, 30), DossierDisplayHelpers.ClampCompletionDate(2026, 4, 31));
        Assert.Equal(new DateOnly(2026, 2, 28), DossierDisplayHelpers.ClampCompletionDate(2026, 2, 31));

        // Descending year list from maxYear down to 1990
        var years = DossierDisplayHelpers.BuildCompletionYears(2027);
        Assert.Equal(2027, years[0]);
        Assert.Equal(1990, years[^1]);
        Assert.Equal(2027 - 1990 + 1, years.Count);
    }

    [Fact]
    public void CompletionDateEditor_ClearPersistsNullAcrossSubsequentUpdates_AndResolvesLastSession()
    {
        using var scope = new TempDbScope();
        var wib = TimeZoneInfo.CreateCustomTimeZone("WIB", TimeSpan.FromHours(7), "WIB", "WIB");

        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Metaphor: ReFantazio",
            ExePath = @"C:\Games\Metaphor\metaphor.exe",
            ExeName = "metaphor.exe",
            Status = GameStatus.Completed,
            CompletedAtUtc = new DateTimeOffset(2027, 1, 1, 18, 0, 0, TimeSpan.Zero),
            PersonalRating = 10
        });

        // Clear completion date while keeping Completed status
        Assert.True(scope.Db.SetGameCompletedAt(gameId, null));
        var cleared = scope.Db.GetGameById(gameId)!;
        Assert.Equal(GameStatus.Completed, cleared.Status);
        Assert.Null(cleared.CompletedAtUtc);

        // Editing notes/rating afterward must NOT re-stamp UtcNow
        scope.Db.UpdateGame(cleared with { Notes = "Unforgettable RPG", PersonalRating = 10 });
        var afterEdit = scope.Db.GetGameById(gameId)!;
        Assert.Equal(GameStatus.Completed, afterEdit.Status);
        Assert.Null(afterEdit.CompletedAtUtc);
        Assert.Equal("Unforgettable RPG", afterEdit.Notes);

        // Last session date resolution: 2027-01-01T18:30:00Z = 2027-01-02 01:30 WIB
        var sessionStartUtc = new DateTimeOffset(2027, 1, 1, 17, 30, 0, TimeSpan.Zero);
        scope.Db.AddManualSession(gameId, sessionStartUtc, durationSeconds: 3600);
        var stats = scope.Db.GetGameDetailStats(gameId, new DateTimeOffset(2027, 1, 2, 10, 0, 0, TimeSpan.Zero));
        Assert.NotNull(stats.LastPlayedUtc);

        var lastSessionLocal = DossierDisplayHelpers.ResolveLastSessionLocalDate(stats.LastPlayedUtc, wib);
        Assert.Equal(new DateOnly(2027, 1, 2), lastSessionLocal);
        Assert.Null(DossierDisplayHelpers.ResolveLastSessionLocalDate(null, wib));

        // Schema stays frozen at v9
        using var conn = new SqliteConnection($"Data Source={scope.Db.DatabasePath}");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        Assert.Equal(9L, Convert.ToInt64(cmd.ExecuteScalar()));
    }

    [Fact]
    public void SidebarPrestigeIcons_IncludePlayingTriangle_AndKeepNoneCollapsed()
    {
        Assert.Equal(PrestigeStatusIconKind.PlayingTriangle, DossierDisplayHelpers.ResolvePrestigeStatusIcon(GameStatus.Playing));
        Assert.Equal("Playing", DossierDisplayHelpers.GetPrestigeStatusToolTip(GameStatus.Playing));

        Assert.Equal(PrestigeStatusIconKind.CompletedStar, DossierDisplayHelpers.ResolvePrestigeStatusIcon(GameStatus.Completed));
        Assert.Equal("Completed", DossierDisplayHelpers.GetPrestigeStatusToolTip(GameStatus.Completed));

        Assert.Equal(PrestigeStatusIconKind.EndlessInfinity, DossierDisplayHelpers.ResolvePrestigeStatusIcon(GameStatus.Endless));
        Assert.Equal("Endless", DossierDisplayHelpers.GetPrestigeStatusToolTip(GameStatus.Endless));

        Assert.Equal(PrestigeStatusIconKind.OnHoldPause, DossierDisplayHelpers.ResolvePrestigeStatusIcon(GameStatus.OnHold));
        Assert.Equal("On Hold", DossierDisplayHelpers.GetPrestigeStatusToolTip(GameStatus.OnHold));

        Assert.Equal(PrestigeStatusIconKind.None, DossierDisplayHelpers.ResolvePrestigeStatusIcon(GameStatus.None));
        Assert.Null(DossierDisplayHelpers.GetPrestigeStatusToolTip(GameStatus.None));
    }

    [Fact]
    public void CompletedAtUtc_EarlyMorningLocalTimestamp_DoesNotShiftBackOneDayInAnalyticsOrHelpers()
    {
        using var scope = new TempDbScope();
        var wib = TimeZoneInfo.CreateCustomTimeZone("WIB", TimeSpan.FromHours(7), "WIB", "WIB");

        // 2027-01-01 18:15 UTC == 2027-01-02 01:15 WIB (+07:00)
        var earlyMorningWibUtc = new DateTimeOffset(2027, 1, 1, 18, 15, 0, TimeSpan.Zero);

        Assert.Equal(new DateOnly(2027, 1, 2), DossierDisplayHelpers.ToLocalCompletedDate(earlyMorningWibUtc, wib));
        Assert.Equal("2027-01-02", DossierDisplayHelpers.FormatCompletedDateIso(earlyMorningWibUtc, wib));
        Assert.Equal("Jan 2, 2027", DossierDisplayHelpers.FormatCompletedDateFriendly(earlyMorningWibUtc, wib));

        // Round-trip CreateCompletedAtUtcFromLocalDate -> ToLocalCompletedDate
        var roundTripUtc = DossierDisplayHelpers.CreateCompletedAtUtcFromLocalDate(new DateOnly(2027, 1, 2), wib);
        Assert.Equal(new DateOnly(2027, 1, 2), DossierDisplayHelpers.ToLocalCompletedDate(roundTripUtc, wib));
        Assert.Equal("2027-01-02", DossierDisplayHelpers.FormatCompletedDateIso(roundTripUtc, wib));

        // Year-boundary early morning: 2026-12-31 19:00 UTC == 2027-01-01 02:00 WIB (+07:00)
        var newYearEarlyWibUtc = new DateTimeOffset(2026, 12, 31, 19, 0, 0, TimeSpan.Zero);

        var g1 = scope.Db.InsertGame(new Game
        {
            DisplayName = "Stellar Blade",
            ExePath = @"C:\Games\SB\sb.exe",
            ExeName = "sb.exe",
            Status = GameStatus.Completed,
            CompletedAtUtc = earlyMorningWibUtc,
            PersonalRating = 9
        });

        var g2 = scope.Db.InsertGame(new Game
        {
            DisplayName = "New Year Finish",
            ExePath = @"C:\Games\NY\ny.exe",
            ExeName = "ny.exe",
            Status = GameStatus.Completed,
            CompletedAtUtc = newYearEarlyWibUtc,
            PersonalRating = 8
        });

        var nowUtc = new DateTimeOffset(2027, 1, 2, 10, 0, 0, TimeSpan.Zero);

        // Hall of Fame converts CompletedAtUtc to local WIB date without shifting back
        var hof = scope.Db.GetHallOfFame(includeHidden: false, utcNow: nowUtc, localTimeZone: wib);
        var hofG1 = Assert.Single(hof.TopRatedClassics, c => c.GameId == g1);
        var hofG2 = Assert.Single(hof.TopRatedClassics, c => c.GameId == g2);
        Assert.Equal(new DateOnly(2027, 1, 2), DateOnly.FromDateTime(hofG1.CompletedAtLocal!.Value.DateTime));
        Assert.Equal(new DateOnly(2027, 1, 1), DateOnly.FromDateTime(hofG2.CompletedAtLocal!.Value.DateTime));

        // Annual Recap 2027 buckets both games in 2027 with exact local dates (not 2026 / Jan 1)
        var annual2027 = scope.Db.GetAnnualRecap(2027, includeHidden: false, utcNow: nowUtc, localTimeZone: wib);
        var annG1 = Assert.Single(annual2027.CompletedGames, c => c.GameId == g1);
        var annG2 = Assert.Single(annual2027.CompletedGames, c => c.GameId == g2);
        Assert.Equal(new DateOnly(2027, 1, 2), DateOnly.FromDateTime(annG1.CompletedAtLocal.DateTime));
        Assert.Equal(new DateOnly(2027, 1, 1), DateOnly.FromDateTime(annG2.CompletedAtLocal.DateTime));

        var annual2026 = scope.Db.GetAnnualRecap(2026, includeHidden: false, utcNow: nowUtc, localTimeZone: wib);
        Assert.Empty(annual2026.CompletedGames);

        // Replay Deck 2027 also preserves local WIB completion dates
        var replay2027 = scope.Db.GetAnnualReplayDeck(2027, includeHidden: false, utcNow: nowUtc, localTimeZone: wib);
        var repG1 = Assert.Single(replay2027.CompletedGames, c => c.GameId == g1);
        Assert.Equal(new DateOnly(2027, 1, 2), DateOnly.FromDateTime(repG1.CompletedAtLocal.DateTime));
    }

    [Fact]
    public void SanitizeSingleLineText_StripsNewlinesAndTrims()
    {
        Assert.Equal("Konami Digital Entertainment", DossierDisplayHelpers.SanitizeSingleLineText("  Konami\r\nDigital\nEntertainment  "));
        Assert.Equal(string.Empty, DossierDisplayHelpers.SanitizeSingleLineText("  \r\n  "));
    }
}
