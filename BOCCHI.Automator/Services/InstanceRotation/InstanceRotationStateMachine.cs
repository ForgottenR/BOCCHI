namespace BOCCHI.Automator.Services.InstanceRotation;

public sealed class InstanceRotationStateMachine
{
    public static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(45);
    public static readonly TimeSpan ReentryCooldown = TimeSpan.Zero;
    public static readonly TimeSpan EntryTimeout = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan ReadyTimeout = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan ReadySettleTime = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan PopulationRotationInitialBackoff = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan PopulationRotationMaxBackoff = TimeSpan.FromMinutes(60);

    private DateTimeOffset deadline;
    private DateTimeOffset nextAttemptAt;
    private DateTimeOffset? readySince;
    private long lastPopulationSequence;
    private int consecutiveLowSamples;
    private TimeSpan populationRotationBackoff = PopulationRotationInitialBackoff;

    public InstanceRotationState State { get; private set; } = InstanceRotationState.Idle;

    public InstanceRotationTrigger Trigger { get; private set; } = InstanceRotationTrigger.None;

    public uint TargetTerritory { get; private set; }

    public string? FailureReason { get; private set; }

    public int LeaveAttempts { get; private set; }

    public int EntryAttempts { get; private set; }

    public DateTimeOffset? PopulationRotationAllowedAt { get; private set; }

    public InstanceRotationAction Update(
        DateTimeOffset now,
        InstanceRotationFrame frame,
        InstanceRotationSettings settings)
    {
        if (!settings.Enabled || !frame.IllegalModeActive)
        {
            bool inTransition = State is InstanceRotationState.Leaving
                or InstanceRotationState.Cooldown
                or InstanceRotationState.Entering
                or InstanceRotationState.AwaitingReady;
            bool cancel = !settings.Enabled && frame.IllegalModeActive && inTransition;
            Reset();
            return cancel ? InstanceRotationAction.Cancel : InstanceRotationAction.None;
        }

        if (State == InstanceRotationState.Failed)
        {
            return InstanceRotationAction.None;
        }

        if (State == InstanceRotationState.Idle && frame.InOccultCrescent)
        {
            BeginMonitoring(frame.TerritoryId);
        }

        switch (State)
        {
            case InstanceRotationState.Monitoring:
                return UpdateMonitoring(now, frame, settings);
            case InstanceRotationState.AwaitingQuiescence:
                return UpdateAwaitingQuiescence(now, frame);
            case InstanceRotationState.Leaving:
                return UpdateLeaving(now, frame);
            case InstanceRotationState.Cooldown:
                return UpdateCooldown(now, frame);
            case InstanceRotationState.Entering:
                return UpdateEntering(now, frame);
            case InstanceRotationState.AwaitingReady:
                return UpdateAwaitingReady(now, frame);
            default:
                return InstanceRotationAction.None;
        }
    }

    public InstanceRotationAction Fail(string reason)
    {
        State = InstanceRotationState.Failed;
        FailureReason = reason;
        readySince = null;
        return InstanceRotationAction.Cancel;
    }

    public void Reset()
    {
        State = InstanceRotationState.Idle;
        Trigger = InstanceRotationTrigger.None;
        TargetTerritory = 0;
        FailureReason = null;
        LeaveAttempts = 0;
        EntryAttempts = 0;
        readySince = null;
        lastPopulationSequence = 0;
        consecutiveLowSamples = 0;
        populationRotationBackoff = PopulationRotationInitialBackoff;
        PopulationRotationAllowedAt = null;
    }

    private InstanceRotationAction UpdateMonitoring(
        DateTimeOffset now,
        InstanceRotationFrame frame,
        InstanceRotationSettings settings)
    {
        if (!frame.InOccultCrescent)
        {
            Reset();
            return InstanceRotationAction.None;
        }

        if (frame.TerritoryId != TargetTerritory)
        {
            BeginMonitoring(frame.TerritoryId);
        }

        if (settings.RotateWhenPopulationLow && frame.Population is { } population)
        {
            bool? locked = InstanceLockRules.IsLocked(population, settings.LockQuietThreshold);
            bool lockSatisfied = !settings.RequireInstanceLocked || locked == true;

            if (population.Sequence != lastPopulationSequence)
            {
                lastPopulationSequence = population.Sequence;
                if (population.Count >= settings.MinimumPopulation || (settings.RequireInstanceLocked && locked == false))
                {
                    populationRotationBackoff = PopulationRotationInitialBackoff;
                    PopulationRotationAllowedAt = null;
                }

                consecutiveLowSamples = lockSatisfied && population.Count < settings.MinimumPopulation
                    ? consecutiveLowSamples + 1
                    : 0;
            }
        }
        else
        {
            consecutiveLowSamples = 0;
        }

        bool timeElapsed = InstanceRotationTiming.HasStayDurationElapsed(frame.DutyTimeRemaining, settings.StayDuration);
        bool populationLow = settings.RotateWhenPopulationLow
            && consecutiveLowSamples >= 2
            && (PopulationRotationAllowedAt == null || now >= PopulationRotationAllowedAt.Value);
        if (!timeElapsed && !populationLow)
        {
            return InstanceRotationAction.None;
        }

        Trigger = timeElapsed ? InstanceRotationTrigger.StayTimeElapsed : InstanceRotationTrigger.PopulationLow;
        State = InstanceRotationState.AwaitingQuiescence;
        return InstanceRotationAction.None;
    }

    private InstanceRotationAction UpdateAwaitingQuiescence(DateTimeOffset now, InstanceRotationFrame frame)
    {
        if (!frame.InOccultCrescent)
        {
            BeginEntering(now);
            return InstanceRotationAction.Suspend;
        }

        if (frame.TerritoryId != TargetTerritory)
        {
            return Fail("unexpected_occult_territory");
        }

        if (!frame.CanSuspend)
        {
            return InstanceRotationAction.None;
        }

        State = InstanceRotationState.Leaving;
        LeaveAttempts = 0;
        nextAttemptAt = now;
        deadline = now + ExitTimeout;
        return InstanceRotationAction.Suspend;
    }

    private InstanceRotationAction UpdateLeaving(DateTimeOffset now, InstanceRotationFrame frame)
    {
        if (!frame.InOccultCrescent)
        {
            State = InstanceRotationState.Cooldown;
            deadline = now + ReentryCooldown;
            return InstanceRotationAction.None;
        }

        if (frame.TerritoryId != TargetTerritory)
        {
            return Fail("unexpected_occult_territory");
        }

        if (LeaveAttempts >= 3 && now >= deadline)
        {
            return Fail("exit_timeout");
        }

        if (now < nextAttemptAt)
        {
            return InstanceRotationAction.None;
        }

        LeaveAttempts++;
        nextAttemptAt = now + ExitTimeout;
        deadline = nextAttemptAt;
        return InstanceRotationAction.Leave;
    }

    private InstanceRotationAction UpdateCooldown(DateTimeOffset now, InstanceRotationFrame frame)
    {
        if (frame.InOccultCrescent)
        {
            return frame.TerritoryId == TargetTerritory
                ? Fail("unexpected_reentry")
                : Fail("unexpected_occult_territory");
        }

        if (now < deadline)
        {
            return InstanceRotationAction.None;
        }

        BeginEntering(now);
        return InstanceRotationAction.None;
    }

    private void BeginEntering(DateTimeOffset now)
    {
        State = InstanceRotationState.Entering;
        EntryAttempts = 0;
        nextAttemptAt = now;
        deadline = now + EntryTimeout;
    }

    private InstanceRotationAction UpdateEntering(DateTimeOffset now, InstanceRotationFrame frame)
    {
        if (frame.InOccultCrescent)
        {
            if (frame.TerritoryId != TargetTerritory)
            {
                return Fail("unexpected_occult_territory");
            }

            State = InstanceRotationState.AwaitingReady;
            readySince = null;
            deadline = now + ReadyTimeout;
            return InstanceRotationAction.None;
        }

        if ((EntryAttempts >= 3 && now >= deadline) || (now >= deadline && !frame.EntryReady))
        {
            return Fail("entry_timeout");
        }

        if (frame.BetweenAreas || now < nextAttemptAt || !frame.EntryReady)
        {
            return InstanceRotationAction.None;
        }

        EntryAttempts++;
        nextAttemptAt = now + EntryTimeout;
        deadline = nextAttemptAt;
        return InstanceRotationAction.Enter;
    }

    private InstanceRotationAction UpdateAwaitingReady(DateTimeOffset now, InstanceRotationFrame frame)
    {
        if (frame.InOccultCrescent && frame.TerritoryId != TargetTerritory)
        {
            return Fail("unexpected_occult_territory");
        }

        if (now >= deadline)
        {
            return Fail("ready_timeout");
        }

        if (!frame.InOccultCrescent || frame.TerritoryId != TargetTerritory
            || frame.BetweenAreas || !frame.ReadyToResume)
        {
            readySince = null;
            return InstanceRotationAction.None;
        }

        readySince ??= now;
        if (now - readySince.Value < ReadySettleTime)
        {
            return InstanceRotationAction.None;
        }

        if (Trigger == InstanceRotationTrigger.PopulationLow)
        {
            PopulationRotationAllowedAt = now + populationRotationBackoff;
            populationRotationBackoff = TimeSpan.FromTicks(Math.Min(
                populationRotationBackoff.Ticks * 2,
                PopulationRotationMaxBackoff.Ticks));
        }

        BeginMonitoring(TargetTerritory);
        return InstanceRotationAction.Resume;
    }

    private void BeginMonitoring(uint territoryId)
    {
        State = InstanceRotationState.Monitoring;
        Trigger = InstanceRotationTrigger.None;
        TargetTerritory = territoryId;
        FailureReason = null;
        LeaveAttempts = 0;
        EntryAttempts = 0;
        readySince = null;
        lastPopulationSequence = 0;
        consecutiveLowSamples = 0;
    }
}
