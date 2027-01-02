namespace Tactus.Core;

public readonly record struct OffsetAdjustmentResult(
    bool IsValid,
    long NewManualOffsetSeconds,
    string? ErrorMessage);

public static class PlaytimeOffsetCalculator
{
    public const long MaxHours = 1_000_000;

    public static OffsetAdjustmentResult ComputeSetTotal(long recordedSeconds, long targetHours, long targetMinutes)
    {
        if (recordedSeconds < 0)
            recordedSeconds = 0;

        if (targetHours < 0 || targetHours > MaxHours || targetMinutes < 0 || targetMinutes > 59)
            return new OffsetAdjustmentResult(false, 0, "Enter 0–1,000,000 hours and 0–59 minutes.");

        long targetTotalSeconds;
        try
        {
            targetTotalSeconds = checked((targetHours * 3600L) + (targetMinutes * 60L));
        }
        catch (OverflowException)
        {
            return new OffsetAdjustmentResult(false, 0, "Target playtime value is too large.");
        }

        if (targetTotalSeconds < recordedSeconds)
        {
            return new OffsetAdjustmentResult(
                false,
                0,
                "Target total cannot be lower than recorded time. Trim or delete sessions in the Ledger to reduce recorded time.");
        }

        return new OffsetAdjustmentResult(true, targetTotalSeconds - recordedSeconds, null);
    }

    public static OffsetAdjustmentResult ComputeAddPrior(long currentManualOffsetSeconds, long addHours, long addMinutes)
    {
        var safeCurrent = Math.Max(0L, currentManualOffsetSeconds);
        if (addHours < 0 || addHours > MaxHours || addMinutes < 0 || addMinutes > 59)
            return new OffsetAdjustmentResult(false, safeCurrent, "Enter 0–1,000,000 hours and 0–59 minutes.");

        try
        {
            var delta = checked((addHours * 3600L) + (addMinutes * 60L));
            var next = checked(safeCurrent + delta);
            return new OffsetAdjustmentResult(true, next, null);
        }
        catch (OverflowException)
        {
            return new OffsetAdjustmentResult(false, safeCurrent, "Prior playtime total is too large.");
        }
    }

    public static bool ShouldNavigateToOverviewAfterHide(
        bool isCurrentlyOpenInDossier,
        bool isNowHidden,
        bool showHiddenChecked,
        bool triggeredFromSidebarContextMenu) =>
        triggeredFromSidebarContextMenu && isCurrentlyOpenInDossier && isNowHidden && !showHiddenChecked;
}
