using BOCCHI.Common.Config;
using BOCCHI.Common.Data.Goals;
using BOCCHI.Common.Data.StateMemory;
using BOCCHI.Common.Services;
using BOCCHI.MobFarmer.Services;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using ECommons.GameFunctions;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using Ocelot.Lifecycle;
using Ocelot.Rotation.Services;
using Ocelot.Services.Logger;
using System.Numerics;

namespace BOCCHI.Services;

public sealed class NativeAiTargetingService(
    ICombatRotationSession session,
    AutomatorConfig config,
    IFateContext fates,
    ICriticalEncounterContext criticalEncounters,
    IMobScanner mobs,
    IObjectTable objects,
    ITargetManager targets,
    IAutomatorMemory memory,
    ILogger<NativeAiTargetingService> logger
) : IOnUpdate
{
    private static readonly TimeSpan TargetInterval = TimeSpan.FromMilliseconds(500);

    private DateTime nextTargetAt;

    private DateTime nextDiagnosticAt;

    public int Order => 6;

    public void Update()
    {
        if (DateTime.UtcNow >= nextDiagnosticAt)
        {
            nextDiagnosticAt = DateTime.UtcNow + TimeSpan.FromSeconds(2);
            LogDiagnostics();
        }

        if (!config.UsesBmrNativeAi
            || !config.NativeAiForceCentralEnemy
            || session.ActiveRecipe.CombatAi != CombatAiKind.BmrNative
            || session.CurrentActivity is not { } activity
            || DateTime.UtcNow < nextTargetAt)
        {
            return;
        }

        nextTargetAt = DateTime.UtcNow + TargetInterval;
        IEnumerable<IBattleNpc> source = GetTargets(activity);
        IBattleNpc[] valid = [.. source.Where(npc => npc is { IsDead: false, IsTargetable: true })];
        NativeTargetCandidate[] candidates =
        [
            .. valid.Select(npc => new NativeTargetCandidate(
                npc.BaseId,
                npc.Position,
                IsDangerous(npc.BaseId))),
        ];
        int index = NativeTargetSelector.Choose(candidates);
        if (index >= 0)
        {
            targets.Target = valid[index];
        }
    }

    internal static bool IsDangerous(uint baseId) => baseId is 18146 or 18123;

    private IEnumerable<IBattleNpc> GetTargets(CombatActivity activity)
    {
        IEnumerable<IBattleNpc> current = activity switch
        {
            CombatActivity.Fate => fates.GetTargets(),
            CombatActivity.CriticalEncounter => criticalEncounters.GetTargets(),
            CombatActivity.MobFarm => mobs.InCombat,
            _ => [],
        };
        if (current.Any())
        {
            return current;
        }

        if (!memory.TryRemember<GoalMemory>(out GoalMemory goal))
        {
            return [];
        }

        return goal.Goal.GoalType switch
        {
            FateGoal(var id) => fates.GetTargetsFor(id),
            CriticalEncounterGoal(var id) => criticalEncounters.GetTargetsFor(id),
            _ => [],
        };
    }

    private void LogDiagnostics()
    {
        if (!session.ActiveRecipe.IsActive || objects.LocalPlayer is not { } player)
        {
            return;
        }

        int ceTargets = criticalEncounters.GetTargets().Count();
        string nearby = string.Join(" | ", objects.OfType<IBattleNpc>()
            .Where(npc => !npc.IsDead && npc.IsHostile())
            .OrderBy(npc => Vector3.DistanceSquared(npc.Position, player.Position))
            .Take(12)
            .Select(npc =>
            {
                unsafe
                {
                    BattleChara* battle = (BattleChara*)npc.Address;
                    return $"{npc.Name}/{npc.NameId}/event={battle->EventId.EntryId}/{npc.SubKind}/targetable={npc.IsTargetable}/id={npc.GameObjectId:X}";
                }
            }));
        string activity = session.CurrentActivity?.ToString() ?? "null";
        string ceId = criticalEncounters.GetCriticalEncounterId() is { } currentCe ? currentCe.Value.ToString() : "null";
        string fateId = fates.GetFateId() is { } currentFate ? currentFate.Value.ToString() : "null";
        logger.Debug(
            "Native targeting: activity={Activity} ce={CeId} ceTargets={CeTargets} fate={FateId} target={Target} nearby=[{Nearby}]",
            activity,
            ceId,
            ceTargets,
            fateId,
            targets.Target?.GameObjectId ?? 0,
            nearby);
    }
}

internal readonly record struct NativeTargetCandidate(uint BaseId, Vector3 Position, bool IsDangerous = false);

internal static class NativeTargetSelector
{
    public static int Choose(IReadOnlyList<NativeTargetCandidate> candidates)
    {
        if (candidates.Count == 0)
        {
            return -1;
        }

        for (int i = 0; i < candidates.Count; i++)
        {
            if (candidates[i].IsDangerous)
            {
                return i;
            }
        }

        Vector3 center = Vector3.Zero;
        foreach (NativeTargetCandidate candidate in candidates)
        {
            center += candidate.Position;
        }

        center /= candidates.Count;
        int best = 0;
        float bestDistance = float.MaxValue;
        for (int i = 0; i < candidates.Count; i++)
        {
            float distance = Vector3.DistanceSquared(candidates[i].Position, center);
            if (distance < bestDistance)
            {
                best = i;
                bestDistance = distance;
            }
        }

        return best;
    }
}
