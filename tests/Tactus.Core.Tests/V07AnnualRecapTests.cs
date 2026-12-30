using Tactus.Core;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class V07AnnualRecapTests
{
    private static readonly TimeZoneInfo UtcTz = TimeZoneInfo.Utc;
    private static readonly DateTimeOffset TestClockUtc = new(2028, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void GetAnnualRecap_FiltersSessionsStrictlyByYearBoundary_AndExcludesManualOffset()
    {
        using var scope = new TempDbScope();
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Boundary Test",
            ExePath = @"C:\Games\boundary.exe",
            ExeName = "boundary.exe",
            ManualOffsetSeconds = 36000,
            CreatedAtUtc = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero)
        });

        scope.Db.AddManualSession(gameId, new DateTimeOffset(2025, 12, 31, 23, 59, 0, TimeSpan.Zero), 1800, utcNow: TestClockUtc);
        scope.Db.AddManualSession(gameId, new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), 3600, utcNow: TestClockUtc);
        scope.Db.AddManualSession(gameId, new DateTimeOffset(2026, 12, 31, 23, 30, 0, TimeSpan.Zero), 1200, utcNow: TestClockUtc);
        scope.Db.AddManualSession(gameId, new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), 2400, utcNow: TestClockUtc);

        var recap = scope.Db.GetAnnualRecap(
            2026,
            includeHidden: false,
            utcNow: new DateTimeOffset(2026, 12, 31, 23, 59, 0, TimeSpan.Zero),
            localTimeZone: UtcTz);

        Assert.Equal(2026, recap.Year);
        Assert.Equal(4800, recap.TotalSeconds);
        Assert.Equal(2, recap.TotalSessions);
        Assert.Equal(2, recap.ActiveDays);
        Assert.Equal(1, recap.PlayedGamesCount);
    }

    [Fact]
    public void GetAnnualRecap_ComputesLongestDailyStreak_DeduplicatingSameDaySessions()
    {
        using var scope = new TempDbScope();
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Streak Game",
            ExePath = @"C:\Games\streak.exe",
            ExeName = "streak.exe",
            CreatedAtUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)
        });

        scope.Db.AddManualSession(gameId, new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero), 600, utcNow: TestClockUtc);
        scope.Db.AddManualSession(gameId, new DateTimeOffset(2026, 3, 1, 18, 0, 0, TimeSpan.Zero), 600, utcNow: TestClockUtc);
        scope.Db.AddManualSession(gameId, new DateTimeOffset(2026, 3, 2, 12, 0, 0, TimeSpan.Zero), 600, utcNow: TestClockUtc);

        scope.Db.AddManualSession(gameId, new DateTimeOffset(2026, 3, 10, 9, 0, 0, TimeSpan.Zero), 600, utcNow: TestClockUtc);
        scope.Db.AddManualSession(gameId, new DateTimeOffset(2026, 3, 11, 9, 0, 0, TimeSpan.Zero), 600, utcNow: TestClockUtc);
        scope.Db.AddManualSession(gameId, new DateTimeOffset(2026, 3, 11, 20, 0, 0, TimeSpan.Zero), 600, utcNow: TestClockUtc);
        scope.Db.AddManualSession(gameId, new DateTimeOffset(2026, 3, 12, 9, 0, 0, TimeSpan.Zero), 600, utcNow: TestClockUtc);
        scope.Db.AddManualSession(gameId, new DateTimeOffset(2026, 3, 13, 9, 0, 0, TimeSpan.Zero), 600, utcNow: TestClockUtc);

        var recap = scope.Db.GetAnnualRecap(
            2026,
            includeHidden: false,
            utcNow: new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero),
            localTimeZone: UtcTz);

        Assert.Equal(6, recap.ActiveDays);
        Assert.Equal(8, recap.TotalSessions);
        Assert.Equal(4, recap.LongestDailyStreakDays);
    }

    [Fact]
    public void GetAnnualRecap_MonthlyActivityHas12Buckets_IdentifiesPeakMonth_AndFavoriteWeekday()
    {
        using var scope = new TempDbScope();
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Cadence Game",
            ExePath = @"C:\Games\cadence.exe",
            ExeName = "cadence.exe",
            CreatedAtUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)
        });

        scope.Db.AddManualSession(gameId, new DateTimeOffset(2026, 2, 7, 14, 0, 0, TimeSpan.Zero), 3600, utcNow: TestClockUtc);
        scope.Db.AddManualSession(gameId, new DateTimeOffset(2026, 8, 1, 14, 0, 0, TimeSpan.Zero), 7200, utcNow: TestClockUtc);
        scope.Db.AddManualSession(gameId, new DateTimeOffset(2026, 8, 3, 14, 0, 0, TimeSpan.Zero), 1800, utcNow: TestClockUtc);

        var recap = scope.Db.GetAnnualRecap(
            2026,
            includeHidden: false,
            utcNow: new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
            localTimeZone: UtcTz);

        Assert.Equal(12, recap.MonthlyActivity.Count);
        Assert.Equal("Jan", recap.MonthlyActivity[0].MonthLabel);
        Assert.Equal("Dec", recap.MonthlyActivity[11].MonthLabel);
        Assert.NotNull(recap.PeakMonth);
        Assert.Equal(8, recap.PeakMonth!.MonthIndex);
        Assert.Equal("August", recap.PeakMonth.MonthLabel);
        Assert.Equal(9000, recap.PeakMonth.TotalSeconds);
        Assert.True(recap.MonthlyActivity[7].IsPeak);
        Assert.Equal(1.0, recap.MonthlyActivity[7].RelativeBarRatio, precision: 6);
        Assert.Equal(0.4, recap.MonthlyActivity[1].RelativeBarRatio, precision: 6);
        Assert.Equal("Saturday", recap.FavoriteDayOfWeek);
        Assert.NotNull(recap.LongestSession);
        Assert.Equal(7200, recap.LongestSession!.DurationSeconds);
        Assert.Equal("Cadence Game", recap.LongestSession.GameDisplayName);
    }

    [Fact]
    public void GetAnnualRecap_TopGamesCappedAtFive_SortedDescending_WithAccurateShareAndBarRatio()
    {
        using var scope = new TempDbScope();
        var durations = new[] { 1000L, 5000L, 3000L, 7000L, 2000L, 4000L, 6000L };
        for (int i = 0; i < durations.Length; i++)
        {
            var gameId = scope.Db.InsertGame(new Game
            {
                DisplayName = $"Game {i + 1}",
                ExePath = $@"C:\Games\game{i + 1}.exe",
                ExeName = $"game{i + 1}.exe",
                CreatedAtUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)
            });
            scope.Db.AddManualSession(gameId, new DateTimeOffset(2026, 5, i + 1, 12, 0, 0, TimeSpan.Zero), durations[i], utcNow: TestClockUtc);
        }

        var recap = scope.Db.GetAnnualRecap(
            2026,
            includeHidden: false,
            utcNow: new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero),
            localTimeZone: UtcTz);

        Assert.Equal(7, recap.PlayedGamesCount);
        Assert.Equal(28000, recap.TotalSeconds);
        Assert.Equal(5, recap.TopGames.Count);
        Assert.Equal([7000L, 6000L, 5000L, 4000L, 3000L], recap.TopGames.Select(static x => x.TotalSeconds).ToArray());
        Assert.Equal(1.0, recap.TopGames[0].BarRatio, precision: 6);
        Assert.Equal(25.0, recap.TopGames[0].SharePercent, precision: 6);
        Assert.Equal(3000.0 / 7000.0, recap.TopGames[4].BarRatio, precision: 6);
    }

    [Fact]
    public void GetAnnualRecap_CompletedGamesFilteredByYear_IncludesRating_SortedNewestFirst()
    {
        using var scope = new TempDbScope();
        var oldId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Old Finish",
            ExePath = @"C:\Games\old.exe",
            ExeName = "old.exe",
            Status = GameStatus.Completed,
            CompletedAtUtc = new DateTimeOffset(2025, 11, 20, 0, 0, 0, TimeSpan.Zero),
            PersonalRating = 8,
            CreatedAtUtc = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero)
        });
        var earlyId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Early 2026",
            ExePath = @"C:\Games\early.exe",
            ExeName = "early.exe",
            Status = GameStatus.Completed,
            CompletedAtUtc = new DateTimeOffset(2026, 2, 15, 10, 0, 0, TimeSpan.Zero),
            PersonalRating = 9,
            CreatedAtUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)
        });
        _ = scope.Db.InsertGame(new Game
        {
            DisplayName = "Late 2026",
            ExePath = @"C:\Games\late.exe",
            ExeName = "late.exe",
            Status = GameStatus.Completed,
            CompletedAtUtc = new DateTimeOffset(2026, 10, 5, 22, 0, 0, TimeSpan.Zero),
            PersonalRating = 10,
            CreatedAtUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)
        });
        _ = scope.Db.InsertGame(new Game
        {
            DisplayName = "Still Playing",
            ExePath = @"C:\Games\playing.exe",
            ExeName = "playing.exe",
            Status = GameStatus.Playing,
            CompletedAtUtc = new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero),
            CreatedAtUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)
        });

        scope.Db.AddManualSession(oldId, new DateTimeOffset(2025, 11, 19, 12, 0, 0, TimeSpan.Zero), 1800, utcNow: TestClockUtc);
        scope.Db.AddManualSession(earlyId, new DateTimeOffset(2026, 2, 10, 12, 0, 0, TimeSpan.Zero), 5400, utcNow: TestClockUtc);

        var recap = scope.Db.GetAnnualRecap(
            2026,
            includeHidden: false,
            utcNow: new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
            localTimeZone: UtcTz);

        Assert.Equal(2, recap.CompletedGames.Count);
        Assert.Equal("Late 2026", recap.CompletedGames[0].DisplayName);
        Assert.Equal(10, recap.CompletedGames[0].PersonalRating);
        Assert.Equal(0, recap.CompletedGames[0].YearPlaytimeSeconds);
        Assert.Equal("Early 2026", recap.CompletedGames[1].DisplayName);
        Assert.Equal(9, recap.CompletedGames[1].PersonalRating);
        Assert.Equal(5400, recap.CompletedGames[1].YearPlaytimeSeconds);
    }

    [Fact]
    public void GetAnnualRecap_RespectsIncludeHiddenFlag_ForBothSessionsAndCompletedGames()
    {
        using var scope = new TempDbScope();
        var visibleId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Visible Game",
            ExePath = @"C:\Games\visible.exe",
            ExeName = "visible.exe",
            Status = GameStatus.Completed,
            CompletedAtUtc = new DateTimeOffset(2026, 4, 1, 12, 0, 0, TimeSpan.Zero),
            CreatedAtUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)
        });
        var hiddenId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Hidden Game",
            ExePath = @"C:\Games\hidden.exe",
            ExeName = "hidden.exe",
            IsHidden = true,
            Status = GameStatus.Completed,
            CompletedAtUtc = new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero),
            PersonalRating = 7,
            CreatedAtUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)
        });

        scope.Db.AddManualSession(visibleId, new DateTimeOffset(2026, 4, 1, 10, 0, 0, TimeSpan.Zero), 1200, utcNow: TestClockUtc);
        scope.Db.AddManualSession(hiddenId, new DateTimeOffset(2026, 5, 1, 10, 0, 0, TimeSpan.Zero), 3600, utcNow: TestClockUtc);

        var withoutHidden = scope.Db.GetAnnualRecap(
            2026,
            includeHidden: false,
            utcNow: new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero),
            localTimeZone: UtcTz);

        Assert.Equal(1200, withoutHidden.TotalSeconds);
        Assert.Equal(1, withoutHidden.PlayedGamesCount);
        Assert.Single(withoutHidden.CompletedGames);
        Assert.Equal("Visible Game", withoutHidden.CompletedGames[0].DisplayName);

        var withHidden = scope.Db.GetAnnualRecap(
            2026,
            includeHidden: true,
            utcNow: new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero),
            localTimeZone: UtcTz);

        Assert.Equal(4800, withHidden.TotalSeconds);
        Assert.Equal(2, withHidden.PlayedGamesCount);
        Assert.Equal(2, withHidden.CompletedGames.Count);
    }

    [Fact]
    public void GetAnnualRecap_IncludesOpenSessionInCurrentYear_AndExcludesOpenSessionInPastYear()
    {
        using var scope = new TempDbScope();
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Live Game",
            ExePath = @"C:\Games\live.exe",
            ExeName = "live.exe",
            CreatedAtUtc = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero)
        });

        scope.Db.AddManualSession(gameId, new DateTimeOffset(2025, 6, 1, 12, 0, 0, TimeSpan.Zero), 1800, utcNow: TestClockUtc);
        var openStart = new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero);
        scope.Db.InsertOpenSession(gameId, openStart);

        var nowIn2026 = openStart.AddMinutes(45);
        var recap2026 = scope.Db.GetAnnualRecap(2026, includeHidden: false, utcNow: nowIn2026, localTimeZone: UtcTz);
        Assert.Equal(2700, recap2026.TotalSeconds);
        Assert.Equal(1, recap2026.TotalSessions);

        var nowIn2027 = new DateTimeOffset(2027, 2, 1, 0, 0, 0, TimeSpan.Zero);
        var recap2026From2027 = scope.Db.GetAnnualRecap(2026, includeHidden: false, utcNow: nowIn2027, localTimeZone: UtcTz);
        Assert.Equal(0, recap2026From2027.TotalSeconds);
        Assert.Equal(0, recap2026From2027.TotalSessions);

        var recap2025 = scope.Db.GetAnnualRecap(2025, includeHidden: false, utcNow: nowIn2026, localTimeZone: UtcTz);
        Assert.Equal(1800, recap2025.TotalSeconds);
        Assert.Equal(1, recap2025.TotalSessions);
    }

    [Fact]
    public void GetAnnualRecap_EmptyYearReturnsValidZeroedReport_WithoutNaN()
    {
        using var scope = new TempDbScope();
        var recap = scope.Db.GetAnnualRecap(
            2020,
            includeHidden: false,
            utcNow: new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero),
            localTimeZone: UtcTz);

        Assert.Equal(2020, recap.Year);
        Assert.Equal(0, recap.TotalSeconds);
        Assert.Equal(0, recap.TotalSessions);
        Assert.Equal(0, recap.ActiveDays);
        Assert.Equal(0, recap.PlayedGamesCount);
        Assert.Equal(0, recap.LongestDailyStreakDays);
        Assert.Null(recap.PeakMonth);
        Assert.Null(recap.FavoriteDayOfWeek);
        Assert.Null(recap.LongestSession);
        Assert.Equal(12, recap.MonthlyActivity.Count);
        Assert.All(recap.MonthlyActivity, bucket =>
        {
            Assert.Equal(0, bucket.TotalSeconds);
            Assert.Equal(0, bucket.SessionCount);
            Assert.False(double.IsNaN(bucket.RelativeBarRatio));
            Assert.Equal(0.0, bucket.RelativeBarRatio);
            Assert.False(bucket.IsPeak);
        });
        Assert.Empty(recap.TopGames);
        Assert.Empty(recap.CompletedGames);
    }

    [Fact]
    public void GetAvailableRecapYears_CombinesSessionAndCompletionYears_SortedDescending_WithCurrentYear()
    {
        using var scope = new TempDbScope();
        var histId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Historic",
            ExePath = @"C:\Games\hist.exe",
            ExeName = "hist.exe",
            Status = GameStatus.Completed,
            CompletedAtUtc = new DateTimeOffset(2023, 8, 1, 0, 0, 0, TimeSpan.Zero),
            CreatedAtUtc = new DateTimeOffset(2023, 1, 1, 0, 0, 0, TimeSpan.Zero)
        });
        var hiddenId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Hidden Historic",
            ExePath = @"C:\Games\hidhist.exe",
            ExeName = "hidhist.exe",
            IsHidden = true,
            CreatedAtUtc = new DateTimeOffset(2022, 1, 1, 0, 0, 0, TimeSpan.Zero)
        });

        scope.Db.AddManualSession(histId, new DateTimeOffset(2024, 5, 1, 12, 0, 0, TimeSpan.Zero), 1200, utcNow: TestClockUtc);
        scope.Db.AddManualSession(hiddenId, new DateTimeOffset(2022, 5, 1, 12, 0, 0, TimeSpan.Zero), 1200, utcNow: TestClockUtc);

        var now = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);
        var visibleYears = scope.Db.GetAvailableRecapYears(includeHidden: false, utcNow: now, localTimeZone: UtcTz);
        Assert.Equal([2026, 2024, 2023], visibleYears);

        var allYears = scope.Db.GetAvailableRecapYears(includeHidden: true, utcNow: now, localTimeZone: UtcTz);
        Assert.Equal([2026, 2024, 2023, 2022], allYears);
    }
}
