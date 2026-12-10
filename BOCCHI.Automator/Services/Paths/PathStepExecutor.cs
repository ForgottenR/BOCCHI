using BOCCHI.Common.Data.Aethernet;
using BOCCHI.Common.Data.Paths;
using BOCCHI.Common.Data.Zones;
using BOCCHI.Common.Services.Paths;
using Dalamud.Plugin.Services;
using Ocelot.Chain;
using Ocelot.Ipc.MappingTheRealm;
using Ocelot.Chain.Extensions;
using Ocelot.Chain.Recipes;
using Ocelot.Extensions;
using Ocelot.Ipc.VNavmesh;
using Ocelot.Services.Pathfinding;
using System.Numerics;

namespace BOCCHI.Automator.Services.Paths;

public class PathStepExecutor(
    IChainFactory chains,
    IChainManager manager,
    IObjectTable objects,
    ICondition conditions,
    IZoneProvider zones,
    IGameGui gui,
    IPathfinder pathfinder,
    IVNavmeshIpc vnav
) : IPathStepExecutor
{
    public Task<ChainResult> Execute(IPathStep step)
    {
        IChain chain = step.PathStepData switch
        {
            Pathfind travel => BuildPathfindChain(travel),

            Teleport(var id) => chains.Create($"ZoneNavigator.Teleport({id})")
                .Then<AethernetTeleportChain, uint>(id),

            Return _ => ReturnToBaseCamp.Append(
                chains.Create($"{PathStepSoftStop.Prefix}Return"),
                zones,
                conditions,
                gui,
                pathfinder,
                vnav),

            var _ => throw new ArgumentOutOfRangeException()
        };

        return manager.Manage(chain);
    }

    internal static bool ShouldSnapToFloorForDestination(IZone zone, Vector3 destination) =>
        !zone.EnumerateAetherytes().Any(a => destination.Distance2D(a.Position) <= a.GetIdleOuterRadius() + 3f)
        && (zone.GetBuffZone() is not { } buff || !buff.IsWithinCastRadius2D(destination));

    private IChain BuildPathfindChain(Pathfind travel)
    {
        var (destination, range) = travel;
        float arrivalRange = travel.RetryRange is { } retry && retry > range ? retry : range > 0f ? range : 2f;

        return chains.Create($"ZoneNavigator.Pathfind({destination:f2}, {arrivalRange:f2})")
            .Then<PathfindToChain, PathfinderConfig>(new(destination)
            {
                DistanceThreshold = arrivalRange,
                ShouldSnapToFloor = ShouldSnapToFloorForDestination(zones.GetZone(), destination),
                WhileMoving = () => MountWait.TryCastIfNeeded(
                    conditions,
                    objects,
                    destination,
                    preferredMountId: 0,
                    inBaseCamp: zones.GetZone().IsInBasecamp()),
            });
    }
}
