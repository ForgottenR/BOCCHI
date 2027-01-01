using BOCCHI.Common.Config;
using BOCCHI.Common.Data.Aethernet;
using BOCCHI.Common.Data.Paths;
using BOCCHI.Common.Data.Zones;
using BOCCHI.Common.Services.Paths;
using Dalamud.Plugin.Services;
using Ocelot.Chain;
using Ocelot.Ipc.MappingTheRealm;
using Ocelot.Chain.Extensions;
using Ocelot.Chain.Recipes;
using Ocelot.Chain.Thread;
using Ocelot.Extensions;
using Ocelot.Ipc.VNavmesh;
using Ocelot.Services.Logger;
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
    IVNavmeshIpc vnav,
    AutomatorConfig automatorConfig,
    IManualMovementDetector manualMovement,
    IMainThread mainThread,
    ILogger<PathStepExecutor> logger
) : IPathStepExecutor
{
    public Task<ChainResult> Execute(IPathStep step, MovementOptions? options = null)
    {
        IChain chain = step.PathStepData switch
        {
            Pathfind travel => BuildPathfindChain(travel, options),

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

    private IChain BuildPathfindChain(Pathfind travel, MovementOptions? options)
    {
        PathfinderConfig config = BuildPathfindConfig(travel, options);
        string name = $"ZoneNavigator.Pathfind({config.To():f2}, {config.DistanceThreshold:f2})";
        if (!automatorConfig.PausePathfindingOnManualMovement)
        {
            return chains.Create(name)
                .Then<PathfindToChain, PathfinderConfig>(config);
        }

        IChain pass = chains.Create($"{name}::Pass")
            .Then<PathfindToChain, PathfinderConfig>(config);

        return chains.Create(name)
            .Then(new ManualYieldPathfindStep(pass, manualMovement, pathfinder, vnav, mainThread, logger));
    }

    internal PathfinderConfig BuildPathfindConfig(Pathfind travel, MovementOptions? options)
    {
        var (destination, range) = travel;

        return new(destination)
        {
            DistanceThreshold = range > 0f ? range : 2f,
            RetryDistanceThreshold = travel.RetryRange ?? 0f,
            ShouldSnapToFloor = ShouldSnapToFloorForDestination(zones.GetZone(), destination),
            WhileMoving = options?.UseMount == false
                ? null
                : () => MountWait.TryCastIfNeeded(
                    conditions,
                    objects,
                    destination,
                    autoMountEnabled: options?.UseMount ?? true,
                    preferredMountId: options?.MountId ?? 0),
        };
    }
}
