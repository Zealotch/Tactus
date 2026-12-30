using Tactus.Core;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class V08UxPolishTests
{
    [Fact]
    public void AddTag_AppendsCleanlyToEmptyAndExistingLists_TrimmingWhitespace()
    {
        var first = LibraryFilter.AddTag("", "  RPG  ");
        Assert.Equal("RPG", first);

        var second = LibraryFilter.AddTag(first, "  Soulslike ");
        Assert.Equal("RPG, Soulslike", second);

        var multi = LibraryFilter.AddTag("Action", " Co-op ,  Indie ");
        Assert.Equal("Action, Co-op, Indie", multi);
    }

    [Fact]
    public void AddTag_PreventsCaseInsensitiveDuplicates_AndIgnoresEmptyOrCommaOnlyInput()
    {
        Assert.Equal("RPG", LibraryFilter.AddTag("RPG", "rpg"));
        Assert.Equal("RPG, Action", LibraryFilter.AddTag("RPG, Action", "  aCtIoN "));
        Assert.Equal("RPG", LibraryFilter.AddTag("RPG", "   "));
        Assert.Equal("RPG", LibraryFilter.AddTag("RPG", ",,, , ,"));
        Assert.Equal(string.Empty, LibraryFilter.AddTag("", " , , "));
    }

    [Fact]
    public void RemoveTag_RemovesCaseInsensitively_PreservingRemainingOrder()
    {
        var result = LibraryFilter.RemoveTag("RPG, Action, Indie, Story", "action");
        Assert.Equal("RPG, Indie, Story", result);

        var unchanged = LibraryFilter.RemoveTag("RPG, Indie", "Horror");
        Assert.Equal("RPG, Indie", unchanged);

        var emptied = LibraryFilter.RemoveTag("RPG", "rpg");
        Assert.Equal(string.Empty, emptied);
    }

    [Fact]
    public void GetSuggestedTags_RanksByLibraryFrequencyDescending_AndExcludesCurrentGameTags()
    {
        var libraryTags = new[]
        {
            "RPG, Open World, Action",
            "rpg, Story, Action",
            "Action, Racing",
            "Story, Indie",
            "RPG, Indie"
        };

        var suggestions = LibraryFilter.GetSuggestedTags(libraryTags, currentGameTags: "action, story", maxCount: 8);

        Assert.Equal(["RPG", "Indie", "Open World", "Racing"], suggestions);
    }

    [Fact]
    public void GetSuggestedTags_RespectsMaxCount_AndHandlesEmptyLibrarySafely()
    {
        Assert.Empty(LibraryFilter.GetSuggestedTags([], currentGameTags: "RPG", maxCount: 8));
        Assert.Empty(LibraryFilter.GetSuggestedTags(["RPG, Action"], currentGameTags: "", maxCount: 0));

        var library = new[] { "A, B, C, D, E, F", "C, D, E", "E" };
        var limited = LibraryFilter.GetSuggestedTags(library, currentGameTags: "", maxCount: 3);

        Assert.Equal(3, limited.Count);
        Assert.Equal(["E", "C", "D"], limited);
    }

    [Fact]
    public void TagHelpers_RoundTripAddParseRemove_ProducesConsistentCleanChips()
    {
        var csv = string.Empty;
        csv = LibraryFilter.AddTag(csv, "  Retro  ");
        csv = LibraryFilter.AddTag(csv, "Sports");
        csv = LibraryFilter.AddTag(csv, "retro");
        csv = LibraryFilter.AddTag(csv, "Multiplayer,  Local Co-op ");

        var parsed = LibraryFilter.ParseTags(csv);
        Assert.Equal(["Retro", "Sports", "Multiplayer", "Local Co-op"], parsed);

        csv = LibraryFilter.RemoveTag(csv, "SPORTS");
        var afterRemove = LibraryFilter.ParseTags(csv);
        Assert.Equal(["Retro", "Multiplayer", "Local Co-op"], afterRemove);
        Assert.DoesNotContain(afterRemove, static t => t.Contains(',') || t != t.Trim());
    }
}
