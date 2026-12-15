using BOCCHI.Automator.Data;
using BOCCHI.Buff.Services;
using BOCCHI.Common.Data.StateMemory;
using BOCCHI.Common.Services;
using BOCCHI.Treasure.Services;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;

namespace BOCCHI.Automator.Services.InstanceRotation;

public interface IInstanceRotationReadiness
{
    bool CanSuspend(AutomatorState state);

    string? GetBlockReason(AutomatorState state);
}

public sealed class InstanceRotationReadiness(
    IAutomatorMemory memory,
    InstanceRotationRequest request,
    ICondition conditions,
    IObjectTable objects,
    Func<ITreasureHunter> hunterFactory,
    IBuffRunner buffRunner,
    IFateContext fates,
    ICriticalEncounterContext criticalEncounters
) : IInstanceRotationReadiness
{
    private static readonly ConditionFlag[] BlockingConditions =
    [
        ConditionFlag.InCombat,
        ConditionFlag.Casting,
        ConditionFlag.BetweenAreas,
        ConditionFlag.BetweenAreas51,
        ConditionFlag.Occupied,
        ConditionFlag.OccupiedInEvent,
        ConditionFlag.OccupiedInQuestEvent,
        ConditionFlag.OccupiedInCutSceneEvent,
        ConditionFlag.WatchingCutscene,
        ConditionFlag.WatchingCutscene78,
        ConditionFlag.LoggingOut,
    ];

    public bool CanSuspend(AutomatorState state) => GetBlockReason(state) == null;

    public string? GetBlockReason(AutomatorState state)
    {
        if (state != AutomatorState.Idle)
        {
            return $"state {state}";
        }

        if (Has<GoalMemory>()) return "active goal";
        if (Has<GoalPathStepMemory>()) return "active goal path";
        if (IllegalModeActivityWork.HasPendingJobRestore(memory)) return "job restore pending";
        if (Has<ApplyingBuffsMemory>()) return "applying buffs";
        if (Has<PendingTriageMemory>() || Has<TriagingMemory>()) return "triage";
        if (Has<PotChestFarmMemory>() || Has<PendingPotChestFarmMemory>()) return "pot chest farm";
        if (Has<WaitingForCriticalEncounterMemory>()) return "waiting for CE";
        if (Has<WaitingForPotFateMemory>()) return "waiting for pot FATE";
        if (Has<WaitingForForkedTowerMemory>()) return "waiting for Forked Tower";
        if (Has<CommittedCriticalEncounterMemory>()) return "committed to CE";
        if (Has<CommittedFateMemory>()) return "committed to FATE";
        if (Has<ReturningStateMemory>()) return "return pending";
        if (Has<NavigationInterruptedMemory>()) return "navigation interrupted";
        if (Has<SuspendTravelForActivityMemory>()) return "travel suspended for activity";
        if (InstanceRotationDrain.HuntBlocks(hunterFactory(), request.IsPending)) return "treasure hunt active";
        if (buffRunner.IsRunning) return "buff runner active";
        if (fates.IsInFate()) return "in FATE";
        if (criticalEncounters.IsRegisteredOrInCriticalEncounter()) return "registered in or inside CE";

        ConditionFlag blocking = BlockingConditions.FirstOrDefault(flag => conditions[flag]);
        if (blocking != default)
        {
            return $"condition {blocking}";
        }

        if (objects.LocalPlayer is not { IsDead: false } player)
        {
            return "player unavailable or dead";
        }

        if (player.IsCasting)
        {
            return "player casting";
        }

        if (memory.TryRemember<AutomaticTreasureSurveyMemory>(out AutomaticTreasureSurveyMemory? survey)
            && (survey.IsBusy || survey.PendingMapHunt))
        {
            return "treasure survey pending";
        }

        return null;
    }

    private bool Has<T>() where T : class => memory.TryRemember<T>(out _);
}
