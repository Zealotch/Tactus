using System.Globalization;

namespace Tactus.Core;

public enum MeteorologicalSeason
{
    Winter,
    Spring,
    Summer,
    Fall
}

public sealed record SeasonRange(
    MeteorologicalSeason Season,
    int Year,
    DateOnly StartDateLocal,
    DateOnly EndDateLocal)
{
    public string SeasonName => Season.ToString();

    public string Label => $"{SeasonName} {Year.ToString(CultureInfo.InvariantCulture)}";

    public string DateSpanLabel => StartDateLocal.Year == EndDateLocal.Year
        ? $"{StartDateLocal.ToString("MMM d", CultureInfo.InvariantCulture)} – {EndDateLocal.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)}"
        : $"{StartDateLocal.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)} – {EndDateLocal.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)}";

    public string FileSlug => $"{SeasonName.ToLowerInvariant()}-{Year.ToString(CultureInfo.InvariantCulture)}";
}

public static class SeasonRangeHelper
{
    public static SeasonRange GetSeasonRange(MeteorologicalSeason season, int year)
    {
        if (year < 2 || year > 9999)
            throw new ArgumentOutOfRangeException(nameof(year), "Year must be between 2 and 9999.");

        return season switch
        {
            MeteorologicalSeason.Winter => new SeasonRange(
                MeteorologicalSeason.Winter,
                year,
                new DateOnly(year - 1, 12, 1),
                new DateOnly(year, 2, DateTime.DaysInMonth(year, 2))),
            MeteorologicalSeason.Spring => new SeasonRange(
                MeteorologicalSeason.Spring,
                year,
                new DateOnly(year, 3, 1),
                new DateOnly(year, 5, 31)),
            MeteorologicalSeason.Summer => new SeasonRange(
                MeteorologicalSeason.Summer,
                year,
                new DateOnly(year, 6, 1),
                new DateOnly(year, 8, 31)),
            MeteorologicalSeason.Fall => new SeasonRange(
                MeteorologicalSeason.Fall,
                year,
                new DateOnly(year, 9, 1),
                new DateOnly(year, 11, 30)),
            _ => throw new ArgumentOutOfRangeException(nameof(season), season, "Unsupported season.")
        };
    }

    public static (MeteorologicalSeason Season, int Year) GetCurrentSeason(DateOnly localDate)
    {
        return localDate.Month switch
        {
            12 => (MeteorologicalSeason.Winter, localDate.Year + 1),
            1 or 2 => (MeteorologicalSeason.Winter, localDate.Year),
            3 or 4 or 5 => (MeteorologicalSeason.Spring, localDate.Year),
            6 or 7 or 8 => (MeteorologicalSeason.Summer, localDate.Year),
            _ => (MeteorologicalSeason.Fall, localDate.Year)
        };
    }

    public static SeasonRange GetCurrentSeasonRange(DateOnly localDate)
    {
        var (season, year) = GetCurrentSeason(localDate);
        return GetSeasonRange(season, year);
    }
}
