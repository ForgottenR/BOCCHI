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

public readonly record struct InstancePopulationSample(int Count, long Sequence);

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
    int MinimumPopulation);

public static class InstanceRotationTiming
{
    public static readonly TimeSpan OccultCrescentDuration = TimeSpan.FromMinutes(180);

    public static bool HasStayDurationElapsed(TimeSpan? remaining, TimeSpan stayDuration) =>
        remaining is { } value
        && value > TimeSpan.Zero
        && value <= OccultCrescentDuration
        && OccultCrescentDuration - value >= stayDuration;
}
