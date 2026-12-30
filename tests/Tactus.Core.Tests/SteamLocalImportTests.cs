using Tactus.Core;
using Tactus.Core.Steam;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class SteamLocalImportTests : IDisposable
{
    private readonly string _tempRoot;

    public SteamLocalImportTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "tactus-steam-tests-" + Guid.NewGuid().ToString("N"));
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

    private TactusDb CreateDb(string name = "tactus.db")
    {
        var db = new TactusDb(Path.Combine(_tempRoot, name));
        db.Initialize();
        return db;
    }

    [Fact]
    public void ValveVdfParser_ParsesNestedBlocksEscapesCommentsAndCaseInsensitiveKeys()
    {
        const string sample = """
            // Top-level comment
            "UserLocalConfigStore"
            {
                "friends" // inline comment
                {
                    "PersonaName"   "Pilot \"Zero\"\tAlpha"
                }
                "Software"
                {
                    "Valve"
                    {
                        "Steam"
                        {
                            "Path"  "D:\\Games\\SteamLibrary"
                            "Notes" "Line1\nLine2"
                            "apps"
                            {
                                "1145360"
                                {
                                    "Playtime"  "5112"
                                }
                            }
                        }
                    }
                }
            }
            """;

        var result = ValveVdfParser.Parse(sample);

        Assert.False(result.HasErrors);
        Assert.Null(result.ErrorMessage);

        var store = result.Root.GetChild("userlocalconfigstore");
        Assert.NotNull(store);
        Assert.Equal("Pilot \"Zero\"\tAlpha", store!.GetStringByPath("FRIENDS", "personaname"));
        Assert.Equal(@"D:\Games\SteamLibrary", store.GetStringByPath("software", "valve", "steam", "path"));
        Assert.Equal("Line1\nLine2", store.GetStringByPath("Software", "Valve", "Steam", "Notes"));
        Assert.Equal("5112", store.GetStringByPath("Software", "Valve", "Steam", "apps", "1145360", "playtime"));
    }

    [Fact]
    public void ValveVdfParser_HandlesCorruptedAndTruncatedInputSafely()
    {
        const string truncated = """
            "AppState"
            {
                "appid" "1245620"
                "name" "Elden Ring
                "broken" {
                    "orphanKey"
            """;

        var result = ValveVdfParser.Parse(truncated);

        Assert.True(result.HasErrors);
        Assert.NotNull(result.ErrorMessage);
        Assert.Equal("1245620", result.Root.GetStringByPath("AppState", "appid"));

        var strayBraces = ValveVdfParser.Parse("} { \"key\" \"val\"");
        Assert.True(strayBraces.HasErrors);
        Assert.NotNull(strayBraces.Root);
    }

    [Fact]
    public void DiscoverAccounts_ReadsMultipleAccountsPersonaFallbackAndPlaytimeMinutes()
    {
        var steamRoot = Path.Combine(_tempRoot, "SteamAccounts");
        var acct1Config = Path.Combine(steamRoot, "userdata", "111222", "config");
        var acct2Config = Path.Combine(steamRoot, "userdata", "333444", "config");
        Directory.CreateDirectory(acct1Config);
        Directory.CreateDirectory(acct2Config);

        File.WriteAllText(Path.Combine(acct1Config, "localconfig.vdf"), """
            "UserLocalConfigStore"
            {
                "friends"
                {
                    "PersonaName" "ChronoUser"
                }
                "Software"
                {
                    "Valve"
                    {
                        "Steam"
                        {
                            "apps"
                            {
                                "1145360"
                                {
                                    "Playtime" "125"
                                }
                                "620"
                                {
                                    "Playtime" "0"
                                }
                            }
                        }
                    }
                }
            }
            """);

        File.WriteAllText(Path.Combine(acct2Config, "localconfig.vdf"), """
            "UserLocalConfigStore"
            {
                "Software"
                {
                    "Valve"
                    {
                        "Steam"
                        {
                            "apps"
                            {
                                "1145360"
                                {
                                    "Playtime" "45"
                                }
                                "400"
                                {
                                    "Playtime" "300"
                                }
                            }
                        }
                    }
                }
            }
            """);

        var accounts = SteamLocalImportService.DiscoverAccounts(steamRoot);

        Assert.Equal(2, accounts.Count);

        var acct2 = Assert.Single(accounts, a => a.AccountId == "333444");
        Assert.Equal("333444", acct2.PersonaName);
        Assert.Equal(45, acct2.PlaytimeMinutesByAppId["1145360"]);
        Assert.Equal(300, acct2.PlaytimeMinutesByAppId["400"]);

        var acct1 = Assert.Single(accounts, a => a.AccountId == "111222");
        Assert.Equal("ChronoUser", acct1.PersonaName);
        Assert.Equal(125, acct1.PlaytimeMinutesByAppId["1145360"]);
        Assert.False(acct1.PlaytimeMinutesByAppId.ContainsKey("620"));
    }

    [Fact]
    public void ScanInstalledGames_ReadsMultipleLibrariesFiltersRedistributablesAndDetectsExecutables()
    {
        var steamRoot = Path.Combine(_tempRoot, "SteamMain");
        var extraLib = Path.Combine(_tempRoot, "SteamLibraryD");
        Directory.CreateDirectory(Path.Combine(steamRoot, "steamapps", "common", "Steamworks Shared"));
        Directory.CreateDirectory(Path.Combine(steamRoot, "steamapps", "common", "Proton Experimental"));
        var hadesDir = Path.Combine(steamRoot, "steamapps", "common", "Hades");
        Directory.CreateDirectory(Path.Combine(hadesDir, "x64"));
        File.WriteAllBytes(Path.Combine(hadesDir, "x64", "Hades.exe"), new byte[64]);
        File.WriteAllBytes(Path.Combine(hadesDir, "UnityCrashHandler64.exe"), new byte[64]);

        var eldenDir = Path.Combine(extraLib, "steamapps", "common", "ELDEN RING");
        Directory.CreateDirectory(Path.Combine(eldenDir, "Game"));
        File.WriteAllBytes(Path.Combine(eldenDir, "Game", "eldenring.exe"), new byte[128]);
        File.WriteAllBytes(Path.Combine(eldenDir, "Game", "EasyAntiCheat_Setup.exe"), new byte[32]);

        var escapedRoot = steamRoot.Replace("\\", "\\\\");
        var escapedExtra = extraLib.Replace("\\", "\\\\");
        File.WriteAllText(Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf"), $$"""
            "libraryfolders"
            {
                "0"
                {
                    "path" "{{escapedRoot}}"
                }
                "1"
                {
                    "path" "{{escapedExtra}}"
                }
            }
            """);

        WriteManifest(steamRoot, "228980", "Steamworks Common Redistributables", "Steamworks Shared", 500000);
        WriteManifest(steamRoot, "1493710", "Proton Experimental", "Proton Experimental", 900000);
        WriteManifest(steamRoot, "1145360", "Hades", "Hades", 11_000_000_000);
        WriteManifest(extraLib, "1245620", "ELDEN RING", "ELDEN RING", 60_000_000_000);

        var account = new SteamAccountInfo
        {
            AccountId = "999",
            PersonaName = "Tester",
            LocalConfigPath = Path.Combine(steamRoot, "userdata", "999", "config", "localconfig.vdf"),
            PlaytimeMinutesByAppId = new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["1145360"] = 120,
                ["1245620"] = 5112
            }
        };

        using var db = CreateDb("scan.db");
        var candidates = SteamLocalImportService.ScanInstalledGames(steamRoot, account, db);

        Assert.Equal(2, candidates.Count);
        Assert.DoesNotContain(candidates, c => c.AppId == "228980");
        Assert.DoesNotContain(candidates, c => c.AppId == "1493710");

        var hades = Assert.Single(candidates, c => c.AppId == "1145360");
        Assert.False(hades.UseFolderRuleFallback);
        Assert.Equal(Path.Combine(hadesDir, "x64", "Hades.exe"), hades.DetectedExePath);
        Assert.Equal(Path.Combine("x64", "Hades.exe"), hades.RelativeExePath);
        Assert.Equal(7200, hades.SteamPlaytimeSeconds);
        Assert.Equal(11_000_000_000, hades.SizeOnDiskBytes);

        var elden = Assert.Single(candidates, c => c.AppId == "1245620");
        Assert.False(elden.UseFolderRuleFallback);
        Assert.Equal(Path.Combine(eldenDir, "Game", "eldenring.exe"), elden.DetectedExePath);
        Assert.Equal(5112 * 60L, elden.SteamPlaytimeSeconds);
    }

    [Fact]
    public void ScanInstalledGames_DetectsExistingGamesByExeFolderOrNameAndReportsRecordedSeconds()
    {
        var steamRoot = Path.Combine(_tempRoot, "SteamDup");
        var gameByExeDir = Path.Combine(steamRoot, "steamapps", "common", "Hollow Knight");
        var gameByFolderDir = Path.Combine(steamRoot, "steamapps", "common", "Celeste");
        var gameByNameDir = Path.Combine(steamRoot, "steamapps", "common", "Stardew Valley");
        Directory.CreateDirectory(gameByExeDir);
        Directory.CreateDirectory(gameByFolderDir);
        Directory.CreateDirectory(gameByNameDir);

        var hkExe = Path.Combine(gameByExeDir, "hollow_knight.exe");
        var stardewExe = Path.Combine(gameByNameDir, "Stardew Valley.exe");
        File.WriteAllBytes(hkExe, new byte[64]);
        File.WriteAllBytes(stardewExe, new byte[64]);

        WriteManifest(steamRoot, "367520", "Hollow Knight", "Hollow Knight", 9_000_000);
        WriteManifest(steamRoot, "504230", "Celeste", "Celeste", 1_500_000);
        WriteManifest(steamRoot, "413150", "Stardew Valley", "Stardew Valley", 800_000);

        using var db = CreateDb("dup.db");
        var hkId = db.InsertGame(new Game
        {
            DisplayName = "HK Custom Title",
            ExePath = hkExe,
            ExeName = "hollow_knight.exe",
            ManualOffsetSeconds = 600
        });
        db.AddManualSession(hkId, DateTimeOffset.UtcNow.AddHours(-2), 1800);

        var celesteId = db.InsertGame(new Game
        {
            DisplayName = "Celeste Folder Rule",
            ExePath = gameByFolderDir,
            ExeName = "celeste",
            MatchMode = RuleMatchMode.Folder
        });

        var stardewId = db.InsertGame(new Game
        {
            DisplayName = "stardew valley",
            ExePath = @"C:\OtherDrive\Stardew\Stardew Valley.exe",
            ExeName = "Stardew Valley.exe"
        });

        var candidates = SteamLocalImportService.ScanInstalledGames(steamRoot, account: null, db);

        Assert.Equal(3, candidates.Count);

        var hk = Assert.Single(candidates, c => c.AppId == "367520");
        Assert.True(hk.AlreadyInTactus);
        Assert.Equal(hkId, hk.ExistingGameId);
        Assert.Equal(1800, hk.ExistingRecordedSeconds);
        Assert.Equal(600, hk.ExistingManualOffsetSeconds);

        var celeste = Assert.Single(candidates, c => c.AppId == "504230");
        Assert.True(celeste.AlreadyInTactus);
        Assert.Equal(celesteId, celeste.ExistingGameId);
        Assert.True(celeste.UseFolderRuleFallback);

        var stardew = Assert.Single(candidates, c => c.AppId == "413150");
        Assert.True(stardew.AlreadyInTactus);
        Assert.Equal(stardewId, stardew.ExistingGameId);
    }

    [Fact]
    public void ImportSelectedGames_InsertsNewGamesWithOffsetTagSizeAndFolderFallback()
    {
        var steamRoot = Path.Combine(_tempRoot, "SteamImport");
        var exeGameDir = Path.Combine(steamRoot, "steamapps", "common", "Disco Elysium");
        var folderOnlyDir = Path.Combine(steamRoot, "steamapps", "common", "NoExeBundle");
        Directory.CreateDirectory(exeGameDir);
        Directory.CreateDirectory(folderOnlyDir);
        var exePath = Path.Combine(exeGameDir, "disco.exe");
        File.WriteAllBytes(exePath, new byte[64]);

        WriteManifest(steamRoot, "632470", "Disco Elysium", "Disco Elysium", 20_000_000_000);
        WriteManifest(steamRoot, "999001", "NoExeBundle", "NoExeBundle", 500_000_000);

        var account = new SteamAccountInfo
        {
            AccountId = "777",
            PersonaName = "Player",
            LocalConfigPath = Path.Combine(steamRoot, "userdata", "777", "config", "localconfig.vdf"),
            PlaytimeMinutesByAppId = new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["632470"] = 240,
                ["999001"] = 90
            }
        };

        using var db = CreateDb("import.db");
        var scanned = SteamLocalImportService.ScanInstalledGames(steamRoot, account, db);
        Assert.Equal(2, scanned.Count);

        var discoCandidate = Assert.Single(scanned, c => c.AppId == "632470");
        var folderCandidate = Assert.Single(scanned, c => c.AppId == "999001");
        Assert.False(discoCandidate.UseFolderRuleFallback);
        Assert.True(folderCandidate.UseFolderRuleFallback);

        var res1 = SteamLocalImportService.ImportSelectedGames(
            db,
            [new SteamGameImportRequest { Candidate = discoCandidate }],
            importPlaytimeAsOffset: true,
            addSteamTag: true);

        Assert.Equal(1, res1.ImportedCount);
        Assert.Equal(0, res1.UpdatedCount);
        Assert.Single(res1.ImportedExecutables);

        var res2 = SteamLocalImportService.ImportSelectedGames(
            db,
            [new SteamGameImportRequest { Candidate = folderCandidate }],
            importPlaytimeAsOffset: false,
            addSteamTag: false);

        Assert.Equal(1, res2.ImportedCount);
        Assert.Empty(res2.ImportedExecutables);

        var games = db.GetAllGames(includeHidden: true);
        Assert.Equal(2, games.Count);

        var disco = Assert.Single(games, g => g.DisplayName == "Disco Elysium");
        Assert.Equal(RuleMatchMode.Executable, disco.MatchMode);
        Assert.Equal(240 * 60L, disco.ManualOffsetSeconds);
        Assert.Equal("Steam", disco.TagsCsv);
        Assert.Equal(20_000_000_000, disco.InstallSizeBytes);
        Assert.NotNull(disco.InstallSizeUpdatedAtUtc);

        var bundle = Assert.Single(games, g => g.DisplayName == "NoExeBundle");
        Assert.Equal(RuleMatchMode.Folder, bundle.MatchMode);
        Assert.Equal(0, bundle.ManualOffsetSeconds);
        Assert.Equal(string.Empty, bundle.TagsCsv);
        Assert.Equal(PathNormalizer.NormalizeFolderPath(folderOnlyDir), bundle.ExePath);
    }

    [Fact]
    public void ImportSelectedGames_ReScanMarksImportedGamesAsAlreadyInTactusAndPreventsDuplicates()
    {
        var steamRoot = Path.Combine(_tempRoot, "SteamRescan");
        var gameDir = Path.Combine(steamRoot, "steamapps", "common", "Portal 2");
        Directory.CreateDirectory(gameDir);
        File.WriteAllBytes(Path.Combine(gameDir, "portal2.exe"), new byte[64]);
        WriteManifest(steamRoot, "620", "Portal 2", "Portal 2", 12_000_000_000);

        var account = new SteamAccountInfo
        {
            AccountId = "101",
            PersonaName = "Chell",
            LocalConfigPath = Path.Combine(steamRoot, "userdata", "101", "config", "localconfig.vdf"),
            PlaytimeMinutesByAppId = new Dictionary<string, int>(StringComparer.Ordinal) { ["620"] = 600 }
        };

        using var db = CreateDb("rescan.db");
        var firstScan = SteamLocalImportService.ScanInstalledGames(steamRoot, account, db);
        var portal = Assert.Single(firstScan);
        Assert.False(portal.AlreadyInTactus);

        var importRes = SteamLocalImportService.ImportSelectedGames(
            db,
            [new SteamGameImportRequest { Candidate = portal }],
            importPlaytimeAsOffset: true,
            addSteamTag: false);
        Assert.Equal(1, importRes.ImportedCount);

        var secondScan = SteamLocalImportService.ScanInstalledGames(steamRoot, account, db);
        var portalAfter = Assert.Single(secondScan);
        Assert.True(portalAfter.AlreadyInTactus);
        Assert.NotNull(portalAfter.ExistingGameId);
        Assert.Equal(600 * 60L, portalAfter.ExistingManualOffsetSeconds);

        var duplicateAttempt = SteamLocalImportService.ImportSelectedGames(
            db,
            [new SteamGameImportRequest { Candidate = portalAfter }],
            importPlaytimeAsOffset: true,
            addSteamTag: false);
        Assert.Equal(0, duplicateAttempt.ImportedCount);
        Assert.Equal(0, duplicateAttempt.UpdatedCount);
        Assert.Equal(1, duplicateAttempt.SkippedCount);
        Assert.Single(db.GetAllGames(includeHidden: true));
    }

    [Fact]
    public void ImportSelectedGames_UpdatesExistingOffsetWithoutCreatingDuplicate()
    {
        var steamRoot = Path.Combine(_tempRoot, "SteamUpdateOffset");
        var gameDir = Path.Combine(steamRoot, "steamapps", "common", "Terraria");
        Directory.CreateDirectory(gameDir);
        var exePath = Path.Combine(gameDir, "Terraria.exe");
        File.WriteAllBytes(exePath, new byte[64]);
        WriteManifest(steamRoot, "105600", "Terraria", "Terraria", 600_000_000);

        using var db = CreateDb("update-offset.db");
        var existingId = db.InsertGame(new Game
        {
            DisplayName = "Terraria",
            ExePath = exePath,
            ExeName = "Terraria.exe",
            ManualOffsetSeconds = 120
        });

        var account = new SteamAccountInfo
        {
            AccountId = "202",
            PersonaName = "Guide",
            LocalConfigPath = Path.Combine(steamRoot, "userdata", "202", "config", "localconfig.vdf"),
            PlaytimeMinutesByAppId = new Dictionary<string, int>(StringComparer.Ordinal) { ["105600"] = 900 }
        };

        var scanned = SteamLocalImportService.ScanInstalledGames(steamRoot, account, db);
        var terraria = Assert.Single(scanned);
        Assert.True(terraria.AlreadyInTactus);

        var res = SteamLocalImportService.ImportSelectedGames(
            db,
            [new SteamGameImportRequest { Candidate = terraria, UpdateExistingOffsetIfPresent = true }],
            importPlaytimeAsOffset: true,
            addSteamTag: false);

        Assert.Equal(0, res.ImportedCount);
        Assert.Equal(1, res.UpdatedCount);
        Assert.Single(db.GetAllGames(includeHidden: true));
        Assert.Equal(900 * 60L, db.GetGameById(existingId)!.ManualOffsetSeconds);
    }

    [Fact]
    public void ScanInstalledGames_PrioritizesUnrealShippingExecutableOverMatchingRootStub()
    {
        var steamRoot = Path.Combine(_tempRoot, "SteamUnrealWuwa");
        var gameDir = Path.Combine(steamRoot, "steamapps", "common", "Wuthering Waves");
        var win64Dir = Path.Combine(gameDir, "Wuthering Waves Game", "Client", "Binaries", "Win64");
        var prereqDir = Path.Combine(gameDir, "Engine", "Extras", "Redist");
        Directory.CreateDirectory(win64Dir);
        Directory.CreateDirectory(prereqDir);

        File.WriteAllBytes(Path.Combine(gameDir, "Wuthering Waves.exe"), new byte[128]);
        var shippingExe = Path.Combine(win64Dir, "Client-Win64-Shipping.exe");
        File.WriteAllBytes(shippingExe, new byte[64]);
        File.WriteAllBytes(Path.Combine(win64Dir, "CrashReportClient.exe"), new byte[64]);
        File.WriteAllBytes(Path.Combine(prereqDir, "UEPrereqSetup_x64.exe"), new byte[64]);

        WriteManifest(steamRoot, "3513350", "Wuthering Waves", "Wuthering Waves", 42_000_000_000);

        using var db = CreateDb("unreal-wuwa.db");
        var candidates = SteamLocalImportService.ScanInstalledGames(steamRoot, account: null, db);

        var wuwa = Assert.Single(candidates);
        Assert.False(wuwa.UseFolderRuleFallback);
        Assert.Equal(shippingExe, wuwa.DetectedExePath);
        Assert.Equal(Path.Combine("Wuthering Waves Game", "Client", "Binaries", "Win64", "Client-Win64-Shipping.exe"), wuwa.RelativeExePath);
    }

    [Fact]
    public void ScanInstalledGames_PrioritizesUnrealWin64ShippingOverRootWrapperAndWin32Shipping()
    {
        var steamRoot = Path.Combine(_tempRoot, "SteamUnrealMoto");
        var gameDir = Path.Combine(steamRoot, "steamapps", "common", "MotoGP 26");
        var win64Dir = Path.Combine(gameDir, "MotoGP26", "Binaries", "Win64");
        var win32Dir = Path.Combine(gameDir, "MotoGP26", "Binaries", "Win32");
        Directory.CreateDirectory(win64Dir);
        Directory.CreateDirectory(win32Dir);

        File.WriteAllBytes(Path.Combine(gameDir, "MotoGP 26.exe"), new byte[256]);
        File.WriteAllBytes(Path.Combine(gameDir, "MotoGP26Launcher.exe"), new byte[256]);
        File.WriteAllBytes(Path.Combine(gameDir, "Updater.exe"), new byte[128]);
        File.WriteAllBytes(Path.Combine(win32Dir, "MotoGP26-Win32-Shipping.exe"), new byte[128]);
        var win64Exe = Path.Combine(win64Dir, "MotoGP26-Win64-Shipping.exe");
        File.WriteAllBytes(win64Exe, new byte[128]);

        WriteManifest(steamRoot, "2999999", "MotoGP 26", "MotoGP 26", 35_000_000_000);

        using var db = CreateDb("unreal-moto.db");
        var candidates = SteamLocalImportService.ScanInstalledGames(steamRoot, account: null, db);

        var moto = Assert.Single(candidates);
        Assert.False(moto.UseFolderRuleFallback);
        Assert.Equal(win64Exe, moto.DetectedExePath);
        Assert.Equal(Path.Combine("MotoGP26", "Binaries", "Win64", "MotoGP26-Win64-Shipping.exe"), moto.RelativeExePath);
    }

    private static void WriteManifest(string libraryRoot, string appId, string name, string installDir, long sizeOnDisk)
    {
        var steamappsDir = Path.Combine(libraryRoot, "steamapps");
        Directory.CreateDirectory(steamappsDir);
        File.WriteAllText(Path.Combine(steamappsDir, $"appmanifest_{appId}.acf"), $$"""
            "AppState"
            {
                "appid"         "{{appId}}"
                "name"          "{{name}}"
                "installdir"    "{{installDir}}"
                "SizeOnDisk"    "{{sizeOnDisk}}"
            }
            """);
    }
}
