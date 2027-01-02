using System.Globalization;

namespace Tactus.Core;

public sealed record RatingTierGameEntry(
    long GameId,
    string DisplayName,
    string? Developer,
    string? IconCachePath,
    long TotalSeconds,
    GameStatus Status,
    double? PersonalRating,
    bool IsHidden);

public sealed record RatingTierShelf(
    double? Score,
    string BadgeLabel,
    string AccentHex,
    bool IsUnrated,
    bool IsPinnacleTier,
    long TotalPlaytimeSeconds,
    double SharePercent,
    IReadOnlyList<RatingTierGameEntry> Games);

public static class RatingTiersBuilder
{
    public const string PinnacleGoldHex = "#F5C451";
    public const string BurnishedCopperHex = "#D4844A";
    public const string MutedSageTealHex = "#4FA389";
    public const string SteelSlateBlueHex = "#6488B2";
    public const string MatteZincHex = "#6E717C";

    public static string ResolveTierAccentHex(double? score)
    {
        var normalized = DossierDisplayHelpers.NormalizeRating(score);
        if (!normalized.HasValue)
            return MatteZincHex;

        return normalized.Value switch
        {
            >= 9.999 => PinnacleGoldHex,
            >= 9.0 => BurnishedCopperHex,
            >= 8.0 => MutedSageTealHex,
            >= 7.0 => SteelSlateBlueHex,
            _ => MatteZincHex
        };
    }

    public static string FormatSharePercent(double sharePercent)
    {
        if (sharePercent <= 0.0 || double.IsNaN(sharePercent) || double.IsInfinity(sharePercent))
            return "0%";

        if (sharePercent < 0.1)
            return "<0.1%";

        return $"{sharePercent.ToString("0.0", CultureInfo.InvariantCulture)}%";
    }

    public static IReadOnlyList<RatingTierShelf> BuildShelves(
        IEnumerable<GameSummary> summaries,
        bool includeHidden)
    {
        ArgumentNullException.ThrowIfNull(summaries);

        var ratedGroups = new Dictionary<double, List<RatingTierGameEntry>>();
        var unrated = new List<RatingTierGameEntry>();
        long totalVisibleLibrarySeconds = 0;

        foreach (var summary in summaries)
        {
            var game = summary.Game;
            if (!includeHidden && game.IsHidden)
                continue;

            var totalSeconds = Math.Max(0L, summary.TotalSeconds);
            totalVisibleLibrarySeconds += totalSeconds;

            var normalizedRating = DossierDisplayHelpers.NormalizeRating(game.PersonalRating);
            var entry = new RatingTierGameEntry(
                GameId: game.Id,
                DisplayName: game.DisplayName,
                Developer: game.Developer,
                IconCachePath: game.IconCachePath,
                TotalSeconds: totalSeconds,
                Status: game.Status,
                PersonalRating: normalizedRating,
                IsHidden: game.IsHidden);

            if (normalizedRating.HasValue)
            {
                if (!ratedGroups.TryGetValue(normalizedRating.Value, out var bucket))
                {
                    bucket = [];
                    ratedGroups[normalizedRating.Value] = bucket;
                }

                bucket.Add(entry);
            }
            else
            {
                unrated.Add(entry);
            }
        }

        var shelves = new List<RatingTierShelf>(ratedGroups.Count + (unrated.Count > 0 ? 1 : 0));

        foreach (var score in ratedGroups.Keys.OrderByDescending(static k => k))
        {
            var bucket = ratedGroups[score];
            bucket.Sort(CompareTierEntries);
            long shelfSeconds = 0;
            foreach (var g in bucket)
                shelfSeconds += g.TotalSeconds;

            var sharePercent = totalVisibleLibrarySeconds > 0 && shelfSeconds > 0
                ? (double)shelfSeconds * 100.0 / totalVisibleLibrarySeconds
                : 0.0;

            shelves.Add(new RatingTierShelf(
                Score: score,
                BadgeLabel: DossierDisplayHelpers.FormatRating(score),
                AccentHex: ResolveTierAccentHex(score),
                IsUnrated: false,
                IsPinnacleTier: Math.Abs(score - DossierDisplayHelpers.MaxRating) < 0.001,
                TotalPlaytimeSeconds: shelfSeconds,
                SharePercent: sharePercent,
                Games: bucket));
        }

        if (unrated.Count > 0)
        {
            unrated.Sort(CompareTierEntries);
            long unratedSeconds = 0;
            foreach (var g in unrated)
                unratedSeconds += g.TotalSeconds;

            var unratedShare = totalVisibleLibrarySeconds > 0 && unratedSeconds > 0
                ? (double)unratedSeconds * 100.0 / totalVisibleLibrarySeconds
                : 0.0;

            shelves.Add(new RatingTierShelf(
                Score: null,
                BadgeLabel: "Unrated",
                AccentHex: MatteZincHex,
                IsUnrated: true,
                IsPinnacleTier: false,
                TotalPlaytimeSeconds: unratedSeconds,
                SharePercent: unratedShare,
                Games: unrated));
        }

        return shelves;
    }

    private static int CompareTierEntries(RatingTierGameEntry a, RatingTierGameEntry b)
    {
        var cmp = b.TotalSeconds.CompareTo(a.TotalSeconds);
        return cmp != 0 ? cmp : StringComparer.OrdinalIgnoreCase.Compare(a.DisplayName, b.DisplayName);
    }
}
