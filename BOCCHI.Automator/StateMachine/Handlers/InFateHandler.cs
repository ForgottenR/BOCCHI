using BOCCHI.Common.Services.Paths;
using BOCCHI.Automator.Data;
using BOCCHI.Automator.Services;
using BOCCHI.Common.Config;
using BOCCHI.Common.Data.Fates;
using BOCCHI.Common.Data.Goals;
using BOCCHI.Common.Data.StateMemory;
using BOCCHI.Common.Data.Zones;
using BOCCHI.Common.Services;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using ECommons.Throttlers;
using Ocelot.Extensions;
using Ocelot.Ipc.MappingTheRealm;
using Ocelot.Pathfinding.Extensions;
using Ocelot.Services.Logger;
using Ocelot.Services.Pathfinding;
using Ocelot.Services.PlayerState;
using Ocelot.States.Score;

namespace BOCCHI.Automator.StateMachine.Handlers;

public class InFateHandler
(
    IAutomatorMemory memory,
    IFateContext context,
    IObjectTable objects,
    ICondition conditions,
    IPathfinder pathfinder,
    MappingTheRealmTrips trips,
    AutoRotationController autoRotation,
    IPlayer playerState,
    AutomatorConfig config,
    IFateRepository fates,
    ILogger<InFateHandler> logger
) : ScoreStateHandler<AutomatorState, StatePriority>(AutomatorState.InFate)
{
    private readonly MappingTheRealmTrip engage = trips.Create("Fate::Engage");

    public override StatePriority GetScore()
    {
        if (!memory.TryRemember<GoalMemory>(out GoalMemory goal) || goal.Goal.GoalType is not FateGoal fateGoal)
        {
            return StatePriority.Never;
        }

        if (memory.TryRemember<CommittedFateMemory>(out CommittedFateMemory committed)
            && committed.IsFor(fateGoal.id)
            && fates.HasFate(fateGoal.id)
            && IsStillInFateFight(fateGoal.id))
        {
            return StatePriority.VeryHigh;
        }

        if (context.GetFateId() != fateGoal.id)
        {
            return StatePriority.Never;
        }

        if (memory.TryRemember<SuspendTravelForActivityMemory>(out SuspendTravelForActivityMemory _))
        {
            return StatePriority.VeryHigh;
        }

        if (config.CombatAutorotation.UsesCombatAutomation()
            && !context.IsInCombatWith(fateGoal.id)
            && objects.LocalPlayer is { } player
            && !FateCombatApproach.Evaluate(context, fates, player, fateGoal.id).ShouldHandoff)
        {
            return memory.TryRemember<GoalPathStepMemory>(out GoalPathStepMemory _)
                ? StatePriority.Never
                : StatePriority.VeryHigh;
        }

        return StatePriority.VeryHigh;
    }

    public override void Enter()
    {
        base.Enter();
        memory.TryAdd(new SuspendTravelForActivityMemory());
        memory.TryAdd<PendingFateCombatApproachMemory>();
        memory.Forget<GoalPathStepMemory>();
        pathfinder.Stop();
        engage.Cancel();
        memory.Forget<CommittedFateMemory>();
        FateId? entered = context.GetFateId();
        if (entered == null
            && memory.TryRemember<GoalMemory>(out GoalMemory goal)
            && goal.Goal.GoalType is FateGoal fateGoal)
        {
            entered = fateGoal.id;
        }

        if (entered is { } fateId)
        {
            memory.TryAdd(new CommittedFateMemory(fateId));
        }

        logger.Info("Entered FATE {Id} — travel suspended", entered?.Value.ToString() ?? "?");
    }

    public override void Exit(AutomatorState next)
    {
        // Clear this first, or combat stays on while you are dead.
        if (next == AutomatorState.Dead)
        {
            memory.Forget<SuspendTravelForActivityMemory>();
            memory.Forget<PendingFateCombatApproachMemory>();
            autoRotation.DisableAi();
            logger.Info("Died in FATE — keeping commitment for raise");
            base.Exit(next);
            return;
        }

        memory.Forget<SuspendTravelForActivityMemory>();
        memory.Forget<PendingFateCombatApproachMemory>();
        memory.Forget<CommittedFateMemory>();
        autoRotation.DisableAi();
        logger.Info("Left FATE — travel resumed");
        base.Exit(next);
    }

    public override void Handle()
    {
        if (objects.LocalPlayer is not { } player)
        {
            return;
        }

        FateId? liveId = context.GetFateId()
            ?? (memory.TryRemember<GoalMemory>(out GoalMemory handleGoal)
                && handleGoal.Goal.GoalType is FateGoal handleFate
                    ? handleFate.id
                    : null);
        if (config.CombatAutorotation.UsesCombatAutomation())
        {
            if (liveId is not { } automatedFateId)
            {
                engage.Cancel();
                return;
            }

            FateCombatApproach combatApproach = FateCombatApproach.Evaluate(context, fates, player, automatedFateId);
            bool shouldEngage = context.IsInCombatWith(automatedFateId) || combatApproach.ShouldHandoff;
            LogCombatApproach(automatedFateId, combatApproach, shouldEngage);
            DismountAssist.TryDismount(conditions);
            if (shouldEngage)
            {
                if (!pathfinder.IsIdle())
                {
                    pathfinder.Stop();
                }

                engage.Cancel();
                memory.Forget<PendingFateCombatApproachMemory>();
                autoRotation.EnableForFate();
                return;
            }

            if (combatApproach.ApproachPosition is not { } destination)
            {
                engage.Cancel();
                return;
            }

            if (engage.IsRunning && engage.Target.Distance2D(destination) < 3f)
            {
                return;
            }

            engage.Go(destination, NavigationConstants.EventArrivalRadius, MovementOptions.OnFoot);
            return;
        }

        List<IBattleNpc> fateTargets = liveId is { } id
            ? context.GetTargetsFor(id).ToList()
            : [];
        InitialCombatApproachMemory<FateId> approach = GetApproachMemory(liveId);
        if (CombatActivityHandler.HandleTargets(
                player,
                playerState,
                fateTargets,
                conditions,
                engage,
                "InFate",
                approach.IsPending,
                stopPathfinderInCombat: true))
        {
            approach.Complete();
        }
    }

    private InitialCombatApproachMemory<FateId> GetApproachMemory(FateId? fateId)
    {
        if (!memory.TryRemember(out InitialCombatApproachMemory<FateId> approach))
        {
            approach = new();
            memory.TryAdd(approach);
        }

        approach.Track(fateId);
        return approach;
    }

    private bool IsStillInFateFight(FateId id)
    {
        if (context.GetFateId() == id || context.IsInCombatWith(id))
        {
            return true;
        }

        if (objects.LocalPlayer is not { } player)
        {
            return false;
        }

        float nearest = float.MaxValue;
        foreach (IBattleNpc target in context.GetTargetsFor(id))
        {
            nearest = MathF.Min(nearest, player.Position.Distance2D(target.Position) - target.HitboxRadius);
        }

        Fate? live = fates.Snapshot().FirstOrDefault(f => f.Id.Value == id.Value);
        float toCenter = live != null ? player.Position.Distance2D(live.Position) : float.MaxValue;
        float radius = live?.Radius ?? 0f;
        return NavigationConstants.IsWithinFateCommitment(toCenter, radius, nearest);
    }

    private void LogCombatApproach(FateId id, FateCombatApproach approach, bool shouldEngage)
    {
        if (!EzThrottler.Throttle($"InFate::Approach::{id.Value}", 3000))
        {
            return;
        }

        logger.Debug(
            "FATE {Id} approach: toCenter={ToCenter}, nearestGap={NearestGap}, target={Target}, routeActive={RouteActive}, decision={Decision}",
            id.Value,
            FormatDistance(approach.DistanceToCenter),
            FormatDistance(approach.NearestTargetGap),
            approach.TargetBaseId?.ToString() ?? "-",
            memory.TryRemember<GoalPathStepMemory>(out GoalPathStepMemory _) || engage.IsRunning,
            shouldEngage ? "engage" : approach.Decision);
    }

    private static string FormatDistance(float value) => float.IsFinite(value) ? value.ToString("F1") : "?";
}
