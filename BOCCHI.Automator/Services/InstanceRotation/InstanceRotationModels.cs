namespace BOCCHI.Automator.Services.InstanceRotation;

public enum InstanceRotationState
{
    Idle,
    Monitoring,
    AwaitingQuiescence,
    Leaving,
    Cooldown,
    Entering,
    AwaitingReady,
    Failed,
}

public enum InstanceRotationTrigger
{
    None,
    StayTimeElapsed,
    PopulationLow,
}

public enum InstanceRotationAction
{
    None,
    Suspend,
    Leave,
    Enter,
    Resume,
    Cancel,
}

public readonly record struct InstancePopulationSample(int Count, long Sequence, uint? NewestJoinElapsedSeconds = null);

public readonly record struct InstanceRotationFrame(
    bool IllegalModeActive,
    bool InOccultCrescent,
    uint TerritoryId,
    bool BetweenAreas,
    bool CanSuspend,
    bool ReadyToResume,
    bool EntryReady,
    TimeSpan? DutyTimeRemaining,
    InstancePopulationSample? Population,
    string? SuspendBlockReason = null);

public readonly record struct InstanceRotationSettings(
    bool Enabled,
    TimeSpan StayDuration,
    bool RotateWhenPopulationLow,
    int MinimumPopulation,
    bool RequireInstanceLocked = true,
    TimeSpan? LockQuietThreshold = null);

public static class InstanceLockRules
{
    public static readonly TimeSpan DefaultLockQuietThreshold = TimeSpan.FromMinutes(10);

    public static bool? IsLocked(InstancePopulationSample? population, TimeSpan? quietThreshold)
    {
        if (population?.NewestJoinElapsedSeconds is not { } newestAge)
        {
            return null;
        }

        TimeSpan threshold = quietThreshold is { } value && value > TimeSpan.Zero
            ? value
            : DefaultLockQuietThreshold;
        return newestAge >= (uint)Math.Min(threshold.TotalSeconds, uint.MaxValue);
    }
}

public static class InstanceRotationTiming
{
    public static readonly TimeSpan OccultCrescentDuration = TimeSpan.FromMinutes(180);

    public static bool HasStayDurationElapsed(TimeSpan? remaining, TimeSpan stayDuration) =>
        remaining is { } value
        && value > TimeSpan.Zero
        && value <= OccultCrescentDuration
        && OccultCrescentDuration - value >= stayDuration;
}
