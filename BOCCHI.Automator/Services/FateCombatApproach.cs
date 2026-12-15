using BOCCHI.Common.Data.Fates;
using BOCCHI.Common.Data.Zones;
using BOCCHI.Common.Services;
using Dalamud.Game.ClientState.Objects.Types;
using Ocelot.Extensions;
using System.Numerics;

namespace BOCCHI.Automator.Services;

public readonly record struct FateCombatApproach(
    float DistanceToCenter,
    float NearestTargetGap,
    uint? TargetBaseId,
    Vector3? ApproachPosition)
{
    public bool HasTarget => TargetBaseId.HasValue;

    public bool ShouldHandoff =>
        HasTarget
            ? NearestTargetGap <= NavigationConstants.FateCombatHandoffRange
            : DistanceToCenter <= NavigationConstants.EventArrivalRadius;

    public string Decision =>
        ShouldHandoff
            ? "engage"
            : HasTarget
                ? "approach-target"
                : ApproachPosition != null
                    ? "approach-center"
                    : "wait";

    public static FateCombatApproach Evaluate(IFateContext context, IFateRepository fates, IGameObject player, FateId id)
    {
        IBattleNpc? nearest = null;
        float nearestGap = float.MaxValue;
        foreach (IBattleNpc target in context.GetTargetsFor(id))
        {
            if (!target.IsTargetable || target.IsDead)
            {
                continue;
            }

            float gap = player.Position.Distance2D(target.Position) - target.HitboxRadius;
            if (gap < nearestGap)
            {
                nearest = target;
                nearestGap = gap;
            }
        }

        Fate? live = fates.Snapshot().FirstOrDefault(f => f.Id.Value == id.Value);
        float toCenter = live != null ? player.Position.Distance2D(live.Position) : float.MaxValue;
        return new FateCombatApproach(
            toCenter,
            nearestGap,
            nearest?.BaseId,
            nearest?.Position ?? live?.Position);
    }
}
