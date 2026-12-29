using Xunit;

namespace Tactus.Core.Tests;

public sealed class LocalMetadataExtractorTests
{
    [Fact]
    public void Extract_PrefersGogManifestInGameOrParentFolder()
    {
        var fs = new FakeMetadataFileSystem();
        var exePath = @"C:\GOG Games\Hollow Knight\bin\x64\hollow_knight.exe";

        fs.AddFile(
            @"C:\GOG Games\Hollow Knight\goggame-1308320804.info",
            """
            {
              "gameId": "1308320804",
              "name": "Hollow Knight",
              "developer": "Team Cherry"
            }
            """);
        fs.SetExeMetadata(exePath, "UnityPlayer", "Unity Technologies");

        var extractor = new LocalMetadataExtractor(fs);
        var result = extractor.Extract(exePath);

        Assert.Equal("Hollow Knight", result.DisplayName);
        Assert.Equal("Team Cherry", result.Developer);
    }

    [Fact]
    public void Extract_SkipsGenericFoldersLikeBinariesWin64_AndFiltersGenericPeMetadata()
    {
        var fs = new FakeMetadataFileSystem();
        var exePath = @"C:\Games\Clair Obscur Expedition 33\Engine\Binaries\Win64\Sandfall-Win64-Shipping.exe";
        fs.SetExeMetadata(exePath, "BootstrapPackagedGame", "UnrealEngine");

        var extractor = new LocalMetadataExtractor(fs);
        var result = extractor.Extract(exePath);

        Assert.Equal("Clair Obscur Expedition 33", result.DisplayName);
        Assert.Null(result.Developer);
    }

    [Fact]
    public void Extract_UsesNonGenericPeVersionInfo_WhenNoSpecificGameFolder_AndFallsBackToCleanedExeName()
    {
        var fs = new FakeMetadataFileSystem();

        var peExePath = @"C:\Games\Celeste.exe";
        fs.SetExeMetadata(peExePath, "Celeste", "Maddy Makes Games");

        var fallbackExePath = @"C:\Games\bin\Win64\dark_souls_iii-Win64-Shipping.exe";
        fs.SetExeMetadata(fallbackExePath, "Unreal Engine", "Microsoft Corporation");

        var extractor = new LocalMetadataExtractor(fs);

        var peResult = extractor.Extract(peExePath);
        Assert.Equal("Celeste", peResult.DisplayName);
        Assert.Equal("Maddy Makes Games", peResult.Developer);

        var fallbackResult = extractor.Extract(fallbackExePath);
        Assert.Equal("dark souls iii", fallbackResult.DisplayName);
        Assert.Null(fallbackResult.Developer);
    }
}
