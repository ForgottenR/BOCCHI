using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Ocelot.Lifecycle;
using Ocelot.Services.Logger;

namespace BOCCHI.Automator.Services.InstanceRotation;

public readonly record struct InstanceEntryQueueSnapshot(bool InDutyQueue, bool WaitingForDutyFinder);

public enum InstanceEntryQueueEvent
{
    None,
    QueueChanged,
    QueueEndedWithoutEntry,
}

public sealed unsafe class InstanceEntryQueueDiagnostics(
    ICondition conditions,
    IAddonLifecycle addonLifecycle,
    ILogger<InstanceEntryQueueDiagnostics> logger
) : IOnStart, IOnStop
{
    private bool active;
    private uint targetTerritory;
    private DateTimeOffset? lastAttemptAt;
    private InstanceEntryQueueSnapshot? previous;

    public void OnStart() =>
        addonLifecycle.RegisterListener(AddonEvent.PostSetup, "ContentsFinderConfirm", OnConfirmation);

    public void OnStop()
    {
        addonLifecycle.UnregisterListener(OnConfirmation);
        active = false;
        previous = null;
        lastAttemptAt = null;
    }

    public void NoteAttempt(uint territoryId, string detail, DateTimeOffset now)
    {
        targetTerritory = territoryId;
        lastAttemptAt = now;
        previous = null;
        logger.Info("Instance entry command accepted for {Territory}: {Detail}", territoryId, detail);
    }

    public void Update(InstanceRotationState state, uint target, uint currentTerritory, DateTimeOffset now)
    {
        active = state == InstanceRotationState.Entering;
        if (!active)
        {
            previous = null;
            return;
        }

        targetTerritory = target;
        InstanceEntryQueueSnapshot current = new(
            conditions[ConditionFlag.InDutyQueue],
            conditions[ConditionFlag.WaitingForDutyFinder]);
        if (previous == null)
        {
            previous = current;
            return;
        }

        InstanceEntryQueueEvent transition = Classify(previous.Value, current, currentTerritory, targetTerritory);
        previous = current;
        if (transition == InstanceEntryQueueEvent.None)
        {
            return;
        }

        string elapsed = lastAttemptAt is { } at ? $"{(now - at).TotalSeconds:0.0}s" : "unknown";
        if (transition == InstanceEntryQueueEvent.QueueEndedWithoutEntry)
        {
            logger.Warning(
                "Instance entry queue ended without entering {Territory}: queue={Queue}, waiting={Waiting}, elapsed={Elapsed}",
                targetTerritory,
                current.InDutyQueue,
                current.WaitingForDutyFinder,
                elapsed);
            return;
        }

        logger.Info(
            "Instance entry queue state: queue={Queue}, waiting={Waiting}, territory={Current}, elapsed={Elapsed}",
            current.InDutyQueue,
            current.WaitingForDutyFinder,
            currentTerritory,
            elapsed);
    }

    public static InstanceEntryQueueEvent Classify(
        InstanceEntryQueueSnapshot previous,
        InstanceEntryQueueSnapshot current,
        uint currentTerritory,
        uint targetTerritory)
    {
        if (previous == current)
        {
            return InstanceEntryQueueEvent.None;
        }

        if (previous.WaitingForDutyFinder && !current.WaitingForDutyFinder && currentTerritory != targetTerritory)
        {
            return InstanceEntryQueueEvent.QueueEndedWithoutEntry;
        }

        return InstanceEntryQueueEvent.QueueChanged;
    }

    private void OnConfirmation(AddonEvent type, AddonArgs args)
    {
        if (!active)
        {
            return;
        }

        AtkUnitBase* addon = (AtkUnitBase*)args.Addon.Address;
        if (addon == null)
        {
            return;
        }

        uint confirmationType = ((AtkValue*)((byte*)addon->AtkValues + 7 * sizeof(AtkValue)))->UInt;
        logger.Info("Instance entry confirmation shown for {Territory}: type={Type}", targetTerritory, confirmationType);
    }
}
