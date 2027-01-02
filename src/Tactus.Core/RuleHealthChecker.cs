namespace Tactus.Core;

public enum RuleHealthStatus
{
    Healthy,
    PartialMissing,
    AllMissing
}

public enum MissingExecutableVisualState
{
    Healthy,
    ArchivedStandby,
    BrokenWarning
}

public sealed record RuleHealthReport(
    RuleHealthStatus Status,
    int CheckedPathCount,
    int MissingPathCount,
    IReadOnlyList<string> MissingPaths)
{
    public static readonly RuleHealthReport EmptyHealthy = new(RuleHealthStatus.Healthy, 0, 0, []);
    public bool IsBroken => Status != RuleHealthStatus.Healthy;
}

public static class RuleHealthChecker
{
    public static MissingExecutableVisualState ResolveMissingExecutableVisualState(
        GameStatus status,
        bool isRulePathBroken,
        bool isTrackingPaused)
    {
        if (!isRulePathBroken)
            return MissingExecutableVisualState.Healthy;

        if (status == GameStatus.Completed)
            return MissingExecutableVisualState.ArchivedStandby;

        return isTrackingPaused
            ? MissingExecutableVisualState.Healthy
            : MissingExecutableVisualState.BrokenWarning;
    }

    public static string FormatStreakDays(int days) => days switch
    {
        <= 0 => "—",
        1 => "1 day",
        _ => $"{days} days"
    };

    public static bool DoesInstallFolderExist(
        string? exePath,
        Func<string, bool>? directoryExists = null)
    {
        if (string.IsNullOrWhiteSpace(exePath))
            return false;

        var checkDir = directoryExists ?? Directory.Exists;
        try
        {
            var trimmed = exePath.Trim();
            if (checkDir(trimmed))
                return true;

            var dir = Path.GetDirectoryName(trimmed);
            return !string.IsNullOrWhiteSpace(dir) && checkDir(dir);
        }
        catch
        {
            return false;
        }
    }
    public static RuleHealthReport EvaluateGameRuleHealth(
        IEnumerable<GameRule> rules,
        Func<string, bool>? fileExists = null,
        Func<string, bool>? directoryExists = null)
    {
        ArgumentNullException.ThrowIfNull(rules);

        var checkFile = fileExists ?? File.Exists;
        var checkDir = directoryExists ?? Directory.Exists;

        int checkedCount = 0;
        List<string>? missingPaths = null;

        foreach (var rule in rules)
        {
            if (rule.MatchMode == RuleMatchMode.Folder)
            {
                if (string.IsNullOrWhiteSpace(rule.ExePath))
                    continue;

                checkedCount++;
                if (!checkDir(rule.ExePath))
                {
                    missingPaths ??= [];
                    missingPaths.Add(rule.ExePath);
                }

                continue;
            }

            if (rule.MatchMode == RuleMatchMode.TitleRegex || !string.IsNullOrWhiteSpace(rule.TitleRegex))
                continue;

            if (string.IsNullOrWhiteSpace(rule.ExePath) || !Path.IsPathRooted(rule.ExePath))
                continue;

            checkedCount++;
            if (!checkFile(rule.ExePath))
            {
                missingPaths ??= [];
                missingPaths.Add(rule.ExePath);
            }
        }

        if (missingPaths is null || missingPaths.Count == 0)
            return new RuleHealthReport(RuleHealthStatus.Healthy, checkedCount, 0, []);

        var status = missingPaths.Count >= checkedCount
            ? RuleHealthStatus.AllMissing
            : RuleHealthStatus.PartialMissing;

        return new RuleHealthReport(status, checkedCount, missingPaths.Count, missingPaths);
    }

    public static string? ResolveLaunchExecutablePath(
        IEnumerable<GameRule> rules,
        Func<string, bool>? fileExists = null)
    {
        ArgumentNullException.ThrowIfNull(rules);

        var checkFile = fileExists ?? File.Exists;
        foreach (var rule in rules)
        {
            if (rule.MatchMode != RuleMatchMode.Executable)
                continue;

            if (!string.IsNullOrWhiteSpace(rule.TitleRegex))
                continue;

            if (string.IsNullOrWhiteSpace(rule.ExePath) || !Path.IsPathRooted(rule.ExePath))
                continue;

            if (checkFile(rule.ExePath))
                return rule.ExePath;
        }

        return null;
    }
}
