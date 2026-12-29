using Microsoft.Data.Sqlite;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class RuleMatcherTests
{
    [Fact]
    public void EmulatorTitleRegex_PartialUniqueIndex_PriorityOverExePath_AndCatastrophicRegexTimeoutSafety()
    {
        using var scope = new TempDbScope();

        const string rpcs3Path = @"C:\Emulators\RPCS3\rpcs3.exe";

        var directFallbackId = scope.Db.InsertGame(new Game
        {
            DisplayName = "RPCS3 Direct",
            ExePath = rpcs3Path,
            ExeName = "RPCS3.EXE",
            TitleRegex = null
        });

        Assert.Throws<SqliteException>(() => scope.Db.InsertGame(new Game
        {
            DisplayName = "RPCS3 Duplicate Direct",
            ExePath = "c:/emulators/rpcs3/RPCS3.exe",
            ExeName = "rpcs3.exe",
            TitleRegex = null
        }));

        var evilRegexGameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Backtracking Test Rule",
            ExePath = rpcs3Path,
            ExeName = "rpcs3.exe",
            TitleRegex = @"^(a+)+$"
        });

        var persona5Id = scope.Db.InsertGame(new Game
        {
            DisplayName = "Persona 5",
            ExePath = rpcs3Path,
            ExeName = "rpcs3.exe",
            TitleRegex = @"Persona\s+5"
        });

        var demonsSoulsId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Demon's Souls",
            ExePath = rpcs3Path,
            ExeName = "rpcs3.exe",
            TitleRegex = @"Demon's\s+Souls|BLUS30443"
        });

        var directGameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Hades",
            ExePath = @"C:\Games\Hades\x64\Hades.exe",
            ExeName = "Hades.exe",
            TitleRegex = null
        });

        var matcher = new RuleMatcher(scope.Db);

        Assert.Contains("RPCS3.EXE", matcher.TrackedExeNames);
        Assert.Contains("HADES.EXE", matcher.TrackedExeNames);
        Assert.Contains("RPCS3.EXE", matcher.TitleRegexExeNames);
        Assert.DoesNotContain("hades.exe", matcher.TitleRegexExeNames);

        var matchedPersona = matcher.Match(
            "RPCS3.exe",
            rpcs3Path,
            ["FPS: 60 | RPCS3 v0.0.34 | persona 5 [NPEB02436]"]);
        Assert.Equal(persona5Id, matchedPersona);

        var matchedDemons = matcher.Match(
            "rpcs3.exe",
            rpcs3Path,
            ["RPCS3 - BLUS30443"]);
        Assert.Equal(demonsSoulsId, matchedDemons);

        var matchedFallback = matcher.Match(
            "rpcs3.exe",
            @"c:\emulators\rpcs3\RPCS3.EXE",
            ["RPCS3 Main Menu"]);
        Assert.Equal(directFallbackId, matchedFallback);

        var evilInput = new string('a', 60) + "!";
        var matchedAfterTimeout = matcher.Match(
            "rpcs3.exe",
            rpcs3Path,
            [evilInput, "RPCS3 - Persona 5"]);
        Assert.NotEqual(evilRegexGameId, matchedAfterTimeout);
        Assert.Equal(persona5Id, matchedAfterTimeout);

        var matchedDirect = matcher.Match("hades.exe", @"C:\Games\Hades\x64\Hades.exe", null);
        Assert.Equal(directGameId, matchedDirect);
    }

    [Fact]
    public void InvalidRegex_RejectedByDbAndIsolatedPerRuleInRuleMatcher()
    {
        using var scope = new TempDbScope();

        Assert.ThrowsAny<ArgumentException>(() => scope.Db.InsertGame(new Game
        {
            DisplayName = "Broken Regex Insert",
            ExePath = @"C:\Emulators\RPCS3\rpcs3.exe",
            ExeName = "rpcs3.exe",
            TitleRegex = "[unclosed"
        }));

        var validId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Valid Regex Game",
            ExePath = @"C:\Emulators\RPCS3\rpcs3.exe",
            ExeName = "rpcs3.exe",
            TitleRegex = @"Persona\s+5"
        });

        var existing = scope.Db.GetGameById(validId)!;
        Assert.ThrowsAny<ArgumentException>(() => scope.Db.UpdateGame(existing with
        {
            TitleRegex = "(unclosed"
        }));

        var directId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Hades",
            ExePath = @"C:\Games\Hades\Hades.exe",
            ExeName = "hades.exe"
        });

        var corruptRuleId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Will Be Corrupted Externally",
            ExePath = @"C:\Emulators\RPCS3\rpcs3.exe",
            ExeName = "rpcs3.exe",
            TitleRegex = @"Demon's\s+Souls"
        });

        using (var conn = scope.Db.OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "UPDATE Games SET TitleRegex = '[invalid(' WHERE Id = @id;";
            cmd.Parameters.AddWithValue("@id", corruptRuleId);
            cmd.ExecuteNonQuery();
        }

        var matcher = new RuleMatcher(scope.Db);

        Assert.Equal(validId, matcher.Match("rpcs3.exe", @"C:\Emulators\RPCS3\rpcs3.exe", ["RPCS3 | Persona 5"]));
        Assert.Equal(directId, matcher.Match("hades.exe", @"C:\Games\Hades\Hades.exe", null));
    }
}
