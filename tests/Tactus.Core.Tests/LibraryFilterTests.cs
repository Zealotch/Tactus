using Tactus.Core;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class LibraryFilterTests
{
    [Fact]
    public void ParseTagsAndExtractDistinctTags_TrimSkipEmptyAndDeduplicateCaseInsensitively()
    {
        var parsed = LibraryFilter.ParseTags("  RPG , , Action, rpg ,  Co-op  , ACTION ");
        Assert.Equal(["RPG", "Action", "Co-op"], parsed);

        Assert.Empty(LibraryFilter.ParseTags(null));
        Assert.Empty(LibraryFilter.ParseTags(" , ,  "));

        var distinct = LibraryFilter.ExtractDistinctTags([
            "Indie, Roguelike, rpg",
            null,
            "RPG, Action, , indie",
            "  Strategy "
        ]);

        Assert.Equal(["Action", "Indie", "Roguelike", "rpg", "Strategy"], distinct);
    }

    [Fact]
    public void Matches_StatusFilterOnlyAllowsMatchingGameStatus()
    {
        var criteria = new LibraryFilterCriteria(StatusFilter: GameStatus.Completed);

        Assert.True(LibraryFilter.Matches("Hades", "Supergiant", "Roguelike", GameStatus.Completed, false, criteria));
        Assert.False(LibraryFilter.Matches("Hades", "Supergiant", "Roguelike", GameStatus.Playing, false, criteria));
        Assert.False(LibraryFilter.Matches("Hades", "Supergiant", "Roguelike", GameStatus.None, false, criteria));
    }

    [Fact]
    public void Matches_TagFilterMatchesExactTagCaseInsensitivelyWithoutPartialFalsePositives()
    {
        var criteria = new LibraryFilterCriteria(TagFilter: "RPG");

        Assert.True(LibraryFilter.Matches("Elden Ring", "FromSoftware", "Souls, rpg, Open World", GameStatus.Playing, false, criteria));
        Assert.False(LibraryFilter.Matches("Persona 5", "Atlus", "JRPG, Turn-Based", GameStatus.Playing, false, criteria));
        Assert.False(LibraryFilter.Matches("RPG Maker", "Gotcha", "", GameStatus.None, false, criteria));
    }

    [Fact]
    public void Matches_TagPrefixSearchMatchesOnlyTagsAndIgnoresDisplayNameOrDeveloper()
    {
        var criteria = new LibraryFilterCriteria(SearchQuery: "tag:rpg");

        Assert.True(LibraryFilter.Matches("Persona 5", "Atlus", "JRPG, Story", GameStatus.Playing, false, criteria));
        Assert.True(LibraryFilter.Matches("Witcher 3", "CDPR", "RPG", GameStatus.Completed, false, criteria));
        Assert.False(LibraryFilter.Matches("RPG Chronicles", "RPG Studio", "Action, Adventure", GameStatus.Playing, false, criteria));
    }

    [Fact]
    public void Matches_CombinesSearchStatusTagAndIncludeHiddenAccurately()
    {
        var baseCriteria = new LibraryFilterCriteria(
            SearchQuery: "from",
            StatusFilter: GameStatus.Playing,
            TagFilter: "Souls",
            IncludeHidden: false);

        Assert.True(LibraryFilter.Matches("Elden Ring", "FromSoftware", "RPG, Souls", GameStatus.Playing, false, baseCriteria));
        Assert.False(LibraryFilter.Matches("Elden Ring", "FromSoftware", "RPG, Souls", GameStatus.Playing, true, baseCriteria));
        Assert.False(LibraryFilter.Matches("Elden Ring", "FromSoftware", "RPG, Souls", GameStatus.Completed, false, baseCriteria));
        Assert.False(LibraryFilter.Matches("Elden Ring", "FromSoftware", "RPG", GameStatus.Playing, false, baseCriteria));

        var includeHiddenCriteria = baseCriteria with { IncludeHidden = true };
        Assert.True(LibraryFilter.Matches("Elden Ring", "FromSoftware", "RPG, Souls", GameStatus.Playing, true, includeHiddenCriteria));
    }

    [Fact]
    public void Matches_PlainTextSearchMatchesDisplayNameDeveloperAndTags()
    {
        Assert.True(LibraryFilter.Matches(
            "Hollow Knight",
            "Team Cherry",
            "Metroidvania, Indie",
            GameStatus.Completed,
            false,
            new LibraryFilterCriteria(SearchQuery: "knight")));

        Assert.True(LibraryFilter.Matches(
            "Hollow Knight",
            "Team Cherry",
            "Metroidvania, Indie",
            GameStatus.Completed,
            false,
            new LibraryFilterCriteria(SearchQuery: "cherry")));

        Assert.True(LibraryFilter.Matches(
            "Hollow Knight",
            "Team Cherry",
            "Metroidvania, Indie",
            GameStatus.Completed,
            false,
            new LibraryFilterCriteria(SearchQuery: "metroid")));

        Assert.False(LibraryFilter.Matches(
            "Hollow Knight",
            "Team Cherry",
            "Metroidvania, Indie",
            GameStatus.Completed,
            false,
            new LibraryFilterCriteria(SearchQuery: "racing")));
    }
}
