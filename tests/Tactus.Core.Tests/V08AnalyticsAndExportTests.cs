using System.Text;
using System.Text.Json;
using Tactus.Core;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class V08AnalyticsAndExportTests
{
    private static readonly TimeZoneInfo UtcTz = TimeZoneInfo.Utc;
    private static readonly DateTimeOffset FutureRefUtc = new(2027, 1, 15, 0, 0, 0, TimeSpan.Zero);

    private static long AddGame(
        TactusDb db,
        string displayName,
        string exeName,
        bool isHidden = false,
        GameStatus status = GameStatus.None,
        int? personalRating = null,
        DateTimeOffset? completedAtUtc = null,
        long manualOffsetSeconds = 0,
        string tagsCsv = "",
        string notes = "",
        string? developer = null) =>
        db.InsertGame(new Game
        {
            DisplayName = displayName,
            Developer = developer,
            ExePath = $@"D:\Games\{Path.GetFileNameWithoutExtension(exeName)}\{exeName}",
            ExeName = exeName,
            IsHidden = isHidden,
            Status = status,
            PersonalRating = personalRating,
            CompletedAtUtc = completedAtUtc,
            ManualOffsetSeconds = manualOffsetSeconds,
            TagsCsv = tagsCsv,
            Notes = notes,
            CreatedAtUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)
        });

    private static long AddSession(TactusDb db, long gameId, DateTimeOffset startedUtc, long durationSeconds, string? note = null) =>
        db.AddManualSession(gameId, startedUtc, durationSeconds, utcNow: FutureRefUtc, note: note);

    [Fact]
    public void GetMonthlyCalendar_Returns42MonSunCells_ChronologicalSessions_AndOpenSessionSupport()
    {
        using var scope = new TempDbScope();
        var g1 = AddGame(scope.Db, "Elden Ring", "eldenring.exe");
        var g2 = AddGame(scope.Db, "Hades II", "hades2.exe");

        AddSession(scope.Db, g1, new DateTimeOffset(2026, 12, 15, 20, 0, 0, TimeSpan.Zero), 3600, "Boss run");
        AddSession(scope.Db, g2, new DateTimeOffset(2026, 12, 15, 14, 0, 0, TimeSpan.Zero), 1800, "Afternoon run");
        AddSession(scope.Db, g1, new DateTimeOffset(2026, 11, 30, 18, 0, 0, TimeSpan.Zero), 900, "Prev month pad day");

        var openStart = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
        scope.Db.InsertOpenSession(g2, openStart);
        var utcNow = openStart.AddMinutes(40);

        var cal = scope.Db.GetMonthlyCalendar(2026, 12, includeHidden: false, utcNow: utcNow, localTimeZone: UtcTz);

        Assert.Equal(2026, cal.Year);
        Assert.Equal(12, cal.Month);
        Assert.Equal(42, cal.Days.Count);
        Assert.Equal(DayOfWeek.Monday, cal.Days[0].Date.DayOfWeek);
        Assert.Equal(DayOfWeek.Sunday, cal.Days[41].Date.DayOfWeek);

        Assert.Equal(3600 + 1800 + 2400, cal.TotalSeconds);
        Assert.Equal(3, cal.TotalSessions);
        Assert.Equal(2, cal.ActiveDays);

        var dec15 = cal.Days.Single(d => d.Date == new DateOnly(2026, 12, 15));
        Assert.True(dec15.IsCurrentMonth);
        Assert.Equal(5400, dec15.TotalSeconds);
        Assert.Equal(2, dec15.SessionCount);
        Assert.Equal(3, dec15.IntensityLevel);
        Assert.Equal(2, dec15.Sessions.Count);
        Assert.Equal("Hades II", dec15.Sessions[0].GameDisplayName);
        Assert.Equal("Afternoon run", dec15.Sessions[0].Note);
        Assert.Equal("Elden Ring", dec15.Sessions[1].GameDisplayName);

        var dec20 = cal.Days.Single(d => d.Date == new DateOnly(2026, 12, 20));
        Assert.True(dec20.IsToday);
        Assert.Equal(2400, dec20.TotalSeconds);
        Assert.Single(dec20.Sessions);
        Assert.True(dec20.Sessions[0].IsOpen);

        var nov30 = cal.Days.Single(d => d.Date == new DateOnly(2026, 11, 30));
        Assert.False(nov30.IsCurrentMonth);
        Assert.Equal(900, nov30.TotalSeconds);
    }

    [Fact]
    public void GetMonthlyCalendar_RespectsIncludeHiddenFlag()
    {
        using var scope = new TempDbScope();
        var visibleId = AddGame(scope.Db, "Visible", "visible.exe", isHidden: false);
        var hiddenId = AddGame(scope.Db, "Secret", "secret.exe", isHidden: true);

        AddSession(scope.Db, visibleId, new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero), 1200);
        AddSession(scope.Db, hiddenId, new DateTimeOffset(2026, 12, 10, 15, 0, 0, TimeSpan.Zero), 3600);

        var excluded = scope.Db.GetMonthlyCalendar(2026, 12, includeHidden: false, localTimeZone: UtcTz);
        var included = scope.Db.GetMonthlyCalendar(2026, 12, includeHidden: true, localTimeZone: UtcTz);

        Assert.Equal(1200, excluded.TotalSeconds);
        Assert.Equal(1, excluded.TotalSessions);
        Assert.Equal(4800, included.TotalSeconds);
        Assert.Equal(2, included.TotalSessions);
    }

    [Fact]
    public void GetTimeOfDayProfile_AlwaysReturns4FixedBuckets_AndComputesPeakAndShares()
    {
        using var scope = new TempDbScope();
        var g = AddGame(scope.Db, "Chrono", "chrono.exe");

        AddSession(scope.Db, g, new DateTimeOffset(2026, 6, 1, 8, 0, 0, TimeSpan.Zero), 1000);
        AddSession(scope.Db, g, new DateTimeOffset(2026, 6, 2, 14, 0, 0, TimeSpan.Zero), 2000);
        AddSession(scope.Db, g, new DateTimeOffset(2026, 6, 3, 21, 0, 0, TimeSpan.Zero), 5000);
        AddSession(scope.Db, g, new DateTimeOffset(2026, 6, 4, 2, 0, 0, TimeSpan.Zero), 2000);

        var profile = scope.Db.GetTimeOfDayProfile(
            new DateOnly(2026, 6, 1),
            new DateOnly(2026, 6, 30),
            includeHidden: false,
            localTimeZone: UtcTz);

        Assert.Equal(4, profile.Buckets.Count);
        Assert.Equal("Morning", profile.Buckets[0].Label);
        Assert.Equal("Afternoon", profile.Buckets[1].Label);
        Assert.Equal("Evening", profile.Buckets[2].Label);
        Assert.Equal("Late Night", profile.Buckets[3].Label);
        Assert.Equal("Evening", profile.PeakBucketLabel);
        Assert.Equal(10000, profile.TotalSeconds);
        Assert.Equal(50.0, profile.Buckets[2].SharePercent, 1);
        Assert.Equal(1.0, profile.Buckets[2].BarRatio, 3);
        Assert.Equal(0.2, profile.Buckets[0].BarRatio, 3);
    }

    [Fact]
    public void GetTimeOfDayProfile_ZeroSessions_HasNullPeakBucketLabel()
    {
        using var scope = new TempDbScope();
        var profile = scope.Db.GetTimeOfDayProfile(
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 1, 31),
            localTimeZone: UtcTz);

        Assert.Equal(4, profile.Buckets.Count);
        Assert.Null(profile.PeakBucketLabel);
        Assert.Equal(0, profile.TotalSeconds);
    }

    [Fact]
    public void GetPeriodRecap_PopulatesTimeOfDayProfileForPeriod()
    {
        using var scope = new TempDbScope();
        var g = AddGame(scope.Db, "Celeste", "celeste.exe");
        AddSession(scope.Db, g, new DateTimeOffset(2026, 5, 10, 23, 0, 0, TimeSpan.Zero), 3600);

        var recap = scope.Db.GetPeriodRecap(new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 31), localTimeZone: UtcTz);

        Assert.Equal(4, recap.TimeOfDay.Buckets.Count);
        Assert.Equal("Evening", recap.TimeOfDay.PeakBucketLabel);
        Assert.Equal(3600, recap.TimeOfDay.TotalSeconds);
    }

    [Fact]
    public void GetAnnualRecap_Archetypes_NightOwl_MarathonRunner_DeepDiver()
    {
        using var scope = new TempDbScope();
        var main = AddGame(scope.Db, "Baldur's Gate 3", "bg3.exe");
        var side1 = AddGame(scope.Db, "Vampire Survivors", "vs.exe");
        var side2 = AddGame(scope.Db, "Balatro", "balatro.exe");

        AddSession(scope.Db, main, new DateTimeOffset(2026, 3, 4, 1, 30, 0, TimeSpan.Zero), 7200);
        AddSession(scope.Db, main, new DateTimeOffset(2026, 3, 5, 2, 0, 0, TimeSpan.Zero), 7200);
        AddSession(scope.Db, main, new DateTimeOffset(2026, 3, 6, 1, 0, 0, TimeSpan.Zero), 7200);
        AddSession(scope.Db, main, new DateTimeOffset(2026, 3, 7, 2, 15, 0, TimeSpan.Zero), 11400);
        AddSession(scope.Db, side1, new DateTimeOffset(2026, 3, 8, 15, 0, 0, TimeSpan.Zero), 1200);
        AddSession(scope.Db, side2, new DateTimeOffset(2026, 3, 9, 15, 0, 0, TimeSpan.Zero), 1200);

        var report = scope.Db.GetAnnualRecap(2026, localTimeZone: UtcTz);
        var ids = report.Archetypes.Select(static a => a.Id).ToHashSet();

        Assert.Contains("night-owl", ids);
        Assert.Contains("marathon-runner", ids);
        Assert.Contains("deep-diver", ids);
        Assert.All(report.Archetypes, a => Assert.False(string.IsNullOrWhiteSpace(a.Reason)));
    }

    [Fact]
    public void GetAnnualRecap_Archetypes_WeekendWarrior_QuickHitSprinter_LibraryExplorer()
    {
        using var scope = new TempDbScope();
        var gameIds = Enumerable.Range(1, 8)
            .Select(i => AddGame(scope.Db, $"Game {i}", $"g{i}.exe"))
            .ToList();

        AddSession(scope.Db, gameIds[0], new DateTimeOffset(2026, 7, 4, 14, 0, 0, TimeSpan.Zero), 900);
        AddSession(scope.Db, gameIds[1], new DateTimeOffset(2026, 7, 5, 15, 0, 0, TimeSpan.Zero), 900);
        AddSession(scope.Db, gameIds[2], new DateTimeOffset(2026, 7, 11, 14, 0, 0, TimeSpan.Zero), 900);
        AddSession(scope.Db, gameIds[3], new DateTimeOffset(2026, 7, 12, 16, 0, 0, TimeSpan.Zero), 900);
        AddSession(scope.Db, gameIds[4], new DateTimeOffset(2026, 7, 18, 14, 0, 0, TimeSpan.Zero), 900);
        AddSession(scope.Db, gameIds[5], new DateTimeOffset(2026, 7, 19, 15, 0, 0, TimeSpan.Zero), 900);
        AddSession(scope.Db, gameIds[6], new DateTimeOffset(2026, 7, 6, 12, 0, 0, TimeSpan.Zero), 900);
        AddSession(scope.Db, gameIds[7], new DateTimeOffset(2026, 7, 7, 12, 0, 0, TimeSpan.Zero), 900);

        var report = scope.Db.GetAnnualRecap(2026, localTimeZone: UtcTz);
        var ids = report.Archetypes.Select(static a => a.Id).ToHashSet();

        Assert.Contains("weekend-warrior", ids);
        Assert.Contains("quick-hit-sprinter", ids);
        Assert.Contains("library-explorer", ids);
    }

    [Fact]
    public void GetAnnualRecap_ZeroSessions_ReturnsEmptyArchetypes()
    {
        using var scope = new TempDbScope();
        var report = scope.Db.GetAnnualRecap(2026, localTimeZone: UtcTz);

        Assert.Empty(report.Archetypes);
        Assert.Null(report.YearOverYear);
        Assert.Null(report.TimeOfDay.PeakBucketLabel);
    }

    [Fact]
    public void GetAnnualRecap_YearOverYear_NullWhenPreviousYearEmpty_AndComputesDeltaWhenPresent()
    {
        using var scope = new TempDbScope();
        var g2025 = AddGame(scope.Db, "Sekiro", "sekiro.exe");
        var g2026 = AddGame(scope.Db, "Armored Core VI", "ac6.exe");

        AddSession(scope.Db, g2026, new DateTimeOffset(2026, 4, 1, 20, 0, 0, TimeSpan.Zero), 6000);

        var withoutPrev = scope.Db.GetAnnualRecap(2026, localTimeZone: UtcTz);
        Assert.Null(withoutPrev.YearOverYear);

        AddSession(scope.Db, g2025, new DateTimeOffset(2025, 8, 12, 20, 0, 0, TimeSpan.Zero), 4000);

        var withPrev = scope.Db.GetAnnualRecap(2026, localTimeZone: UtcTz);
        Assert.NotNull(withPrev.YearOverYear);
        Assert.Equal(2025, withPrev.YearOverYear!.PreviousYear);
        Assert.Equal(4000, withPrev.YearOverYear.PreviousTotalSeconds);
        Assert.Equal(2000, withPrev.YearOverYear.DeltaSeconds);
        Assert.Equal(50.0, withPrev.YearOverYear.DeltaPercent, 1);
        Assert.Equal(1, withPrev.YearOverYear.PreviousTotalSessions);
        Assert.Equal("Sekiro", withPrev.YearOverYear.PreviousTopGameName);
    }

    [Fact]
    public void OpenDataExporter_ExportSessionsCsv_WritesUtf8Bom_AndEscapesRfc4180SpecialChars()
    {
        using var scope = new TempDbScope();
        var g = AddGame(scope.Db, "Hades, \"Edition\"", "hades.exe", status: GameStatus.Playing);

        AddSession(
            scope.Db,
            g,
            new DateTimeOffset(2026, 12, 20, 18, 30, 0, TimeSpan.Zero),
            3665,
            "Beat boss,\n\"no hit\" run");

        var csvPath = Path.Combine(Path.GetDirectoryName(scope.Db.DatabasePath)!, "sessions.csv");
        OpenDataExporter.ExportSessionsCsv(scope.Db, csvPath, includeHidden: true, localTimeZone: UtcTz);

        var bytes = File.ReadAllBytes(csvPath);
        Assert.True(bytes.Length >= 3);
        Assert.Equal(0xEF, bytes[0]);
        Assert.Equal(0xBB, bytes[1]);
        Assert.Equal(0xBF, bytes[2]);

        var text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        Assert.StartsWith("SessionId,GameName,StartedAtUtc,EndedAtUtc,StartedAtLocal,EndedAtLocal,DurationSeconds,DurationFormatted,Status,Note", text);
        Assert.Contains("\"Hades, \"\"Edition\"\"\"", text);
        Assert.Contains("1h 1m 5s", text);
        Assert.Contains("\"Beat boss,\n\"\"no hit\"\" run\"", text);
    }

    [Fact]
    public void OpenDataExporter_ExportFullArchiveJson_ValidAotJsonWithCompleteMetadata()
    {
        using var scope = new TempDbScope();
        var completedAt = new DateTimeOffset(2026, 11, 15, 19, 0, 0, TimeSpan.Zero);
        var g = AddGame(
            scope.Db,
            "Persona 5 Royal",
            "p5r.exe",
            developer: "Atlus",
            status: GameStatus.Completed,
            personalRating: 10,
            completedAtUtc: completedAt,
            manualOffsetSeconds: 7200,
            tagsCsv: "JRPG, Story",
            notes: "Masterpiece soundtrack");
        AddSession(scope.Db, g, new DateTimeOffset(2026, 11, 10, 20, 0, 0, TimeSpan.Zero), 5400, "Final palace");

        var jsonPath = Path.Combine(Path.GetDirectoryName(scope.Db.DatabasePath)!, "archive.json");
        OpenDataExporter.ExportFullArchiveJson(scope.Db, jsonPath, appVersion: "0.8.0-dev");

        using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
        var root = doc.RootElement;
        Assert.Equal("0.8.0-dev", root.GetProperty("appVersion").GetString());
        Assert.Equal(TactusDb.CurrentSchemaVersion, root.GetProperty("schemaVersion").GetInt32());

        var games = root.GetProperty("games");
        Assert.Equal(1, games.GetArrayLength());
        var gameEl = games[0];
        Assert.Equal("Persona 5 Royal", gameEl.GetProperty("displayName").GetString());
        Assert.Equal("Completed", gameEl.GetProperty("status").GetString());
        Assert.Equal(10, gameEl.GetProperty("personalRating").GetInt32());
        Assert.Equal(7200, gameEl.GetProperty("manualOffsetSeconds").GetInt64());
        Assert.Equal(2, gameEl.GetProperty("tags").GetArrayLength());
        Assert.Equal(1, gameEl.GetProperty("rules").GetArrayLength());

        var sessions = root.GetProperty("sessions");
        Assert.Equal(1, sessions.GetArrayLength());
        Assert.Equal("Final palace", sessions[0].GetProperty("note").GetString());
    }

    [Fact]
    public void OpenDataExporter_ExportPlayLogMarkdown_OrdersCompletedNewestFirst_AndRendersLibraryTable()
    {
        using var scope = new TempDbScope();
        var older = AddGame(
            scope.Db,
            "Hollow Knight",
            "hk.exe",
            status: GameStatus.Completed,
            personalRating: 9,
            completedAtUtc: new DateTimeOffset(2026, 3, 10, 12, 0, 0, TimeSpan.Zero),
            tagsCsv: "Metroidvania",
            notes: "Tight combat.\nGreat atmosphere.");
        var newer = AddGame(
            scope.Db,
            "Clair Obscur | Act III",
            "co.exe",
            status: GameStatus.Completed,
            personalRating: 10,
            completedAtUtc: new DateTimeOffset(2026, 10, 20, 12, 0, 0, TimeSpan.Zero),
            tagsCsv: "RPG, Turn-Based",
            notes: "Unforgettable ending.");
        var hidden = AddGame(
            scope.Db,
            "Hidden Gem",
            "hidden.exe",
            isHidden: true,
            status: GameStatus.Completed,
            completedAtUtc: new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));

        AddSession(scope.Db, older, new DateTimeOffset(2026, 3, 5, 19, 0, 0, TimeSpan.Zero), 7200);
        AddSession(scope.Db, newer, new DateTimeOffset(2026, 10, 18, 19, 0, 0, TimeSpan.Zero), 3600);
        AddSession(scope.Db, hidden, new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero), 1800);

        var mdPath = Path.Combine(Path.GetDirectoryName(scope.Db.DatabasePath)!, "play-log.md");
        OpenDataExporter.ExportPlayLogMarkdown(scope.Db, mdPath, includeHidden: false, localTimeZone: UtcTz);

        var md = File.ReadAllText(mdPath);
        Assert.Contains("# Tactus Play Log", md);
        Assert.Contains("## Completed Games", md);
        Assert.Contains("## Library Overview", md);
        Assert.DoesNotContain("Hidden Gem", md);

        var idxNewer = md.IndexOf("### Clair Obscur | Act III", StringComparison.Ordinal);
        var idxOlder = md.IndexOf("### Hollow Knight", StringComparison.Ordinal);
        Assert.True(idxNewer > 0 && idxOlder > idxNewer, "Completed games must be sorted newest first.");
        Assert.Contains("> Tight combat.", md);
        Assert.Contains("> Great atmosphere.", md);
        Assert.Contains("| Clair Obscur \\| Act III | Completed | 10/10 | 1h | 1 | RPG, Turn-Based |", md);
    }
}
