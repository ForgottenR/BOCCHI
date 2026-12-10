using BOCCHI.Common.Data.Aethernet;
using BOCCHI.Common.Data.Paths;
using BOCCHI.Common.Data.Zones;
using BOCCHI.Common.Data.Zones.Graph;
using BOCCHI.Common.Data.Zones.Graph.Traversal;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using Ocelot.Chain;
using Ocelot.Extensions;
using Ocelot.Ipc.Lifestream;
using Ocelot.Ipc.MappingTheRealm;
using Ocelot.Ipc.VNavmesh;
using Ocelot.Services.Logger;
using Ocelot.Services.Pathfinding;
using System.Numerics;

namespace BOCCHI.Common.Services.Paths;

public class ZoneNavigator(
    IZoneProvider zones,
    IObjectTable objects,
    IPathfinder pathfinder,
    IVNavmeshIpc vnav,
    ILifestreamIpc lifestream,
    IChainManager manager,
    IPathStepExecutor executor,
    ILogger<ZoneNavigator> logger
) : IZoneNavigator
{
    private int activeRoutes;

    public bool IsAvailable => vnav.IsAvailable() && lifestream.IsAvailable;

    public bool HasPartialPaths => true;

    public bool IsPathing() => activeRoutes > 0 || pathfinder.GetState() != PathfindingState.Idle;

    public MappingTheRealmMovement GetMovement() => MappingTheRealmMovement.Default;

    public virtual async Task<List<PathStep>> Plan(Vector3 from, Vector3 destination, bool allowReturn, bool allowAethernet = true)
    {
        if (allowAethernet || allowReturn)
        {
            OccultCrescentHelper.SnapshotAethernetUnlocks();
        }

        IZone zone = zones.GetZone();
        ZoneGraph graph = await ZoneGraphs.GetGraph(zone, pathfinder, logger);
        await ZoneGraphs.PrepareGoal(graph, zone, destination, pathfinder, logger);
        Node goal = new()
        {
            Type = NodeType.PotChest,
            Position = destination,
        };
        GraphTraverser traverser = new(graph, pathfinder, logger);
        if (allowAethernet)
        {
            traverser.AddCalculator(new WalkTeleportWalkCalculator());
        }

        traverser.AddCalculator(new DirectWalkCalculator());
        if (allowReturn && from.Distance2D(destination) > NavigationConstants.MaxDirectWalkDistance)
        {
            traverser.AddCalculator(new ReturnTeleportWalkCalculator());
        }

        List<PathStep> steps = await traverser.FindPath(from, goal);
        logger.Debug("Zone route: {Steps}", string.Join(" -> ", steps.Select(step => step.Describe())));
        return steps;
    }

    public async Task PathTo(uint territory, Vector3 position, CancellationToken token, MovementOptions? options = null)
    {
        if (objects.LocalPlayer is not { } player || player.Position.Distance2D(position) <= 2f)
        {
            return;
        }

        List<PathStep> steps = await Plan(
            player.Position,
            position,
            options?.UseAetherytes != false,
            options?.UseAethernet != false);
        if (steps.Count == 0)
        {
            throw new InvalidOperationException("No Zone route");
        }

        await Execute(steps, token);
    }

    public async Task<Vector3> PathToAllowPartial(uint territory, Vector3 position, CancellationToken token, MovementOptions? options = null)
    {
        try
        {
            await PathTo(territory, position, token, options);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.Debug("Zone navigation stopped short: {Reason}", ex.Message);
        }

        return objects.LocalPlayer?.Position ?? position;
    }

    public async Task PathToArea(uint territory, Vector3 center, float radius, bool includeHeight, CancellationToken token, MovementOptions? options = null)
    {
        if (objects.LocalPlayer is { } player)
        {
            float distance = includeHeight
                ? Vector3.Distance(player.Position, center)
                : player.Position.Distance2D(center);
            if (distance <= radius)
            {
                return;
            }
        }

        Vector3 target = MappingTheRealmRoute.AreaTarget(center, vnav, pathfinder);
        await PathTo(territory, target, token, options);
    }

    public async Task PathToInteractable(uint territory, Vector3 position, uint baseId, float range, CancellationToken token, MovementOptions? options = null)
    {
        if (objects.LocalPlayer is not { } player)
        {
            return;
        }

        List<PathStep> steps = await Plan(
            player.Position,
            position,
            options?.UseAetherytes != false,
            options?.UseAethernet != false);
        if (steps.Count == 0)
        {
            throw new InvalidOperationException("No Zone route");
        }

        for (int correction = 0; ; correction++)
        {
            if (range > 0f && steps[^1].PathStepData is Pathfind(var destination, float arrivalRange) && arrivalRange > range)
            {
                steps[^1] = PathStep.Pathfind(destination, range);
            }

            await Execute(steps, token);
            if (range <= 0f || objects.LocalPlayer is not { } currentPlayer)
            {
                return;
            }

            IGameObject? target = objects
                .Where(o => o.BaseId == baseId && o.IsTargetable)
                .OrderBy(o => Vector3.DistanceSquared(o.Position, position))
                .FirstOrDefault();
            string candidates = string.Join(" | ", objects
                .Where(o => o.BaseId == baseId)
                .Select(o => $"{o.GameObjectId:X8}/{o.ObjectKind}/targetable={o.IsTargetable}/pos={o.Position:f2}/d2={currentPlayer.Position.Distance2D(o.Position):F2}"));
            logger.Debug("Interaction validation {BaseId}: player={Player:f2}, range={Range}, candidates={Candidates}",
                baseId, currentPlayer.Position, range, candidates);

            if (IsInteractionInRange(currentPlayer.Position, target, range))
            {
                return;
            }

            if (correction >= 2)
            {
                throw new InvalidOperationException($"Could not reach interaction range for {baseId}");
            }

            position = target?.Position ?? position;
            steps = await Plan(
                currentPlayer.Position,
                position,
                options?.UseAetherytes != false,
                options?.UseAethernet != false);
            if (steps.Count == 0)
            {
                throw new InvalidOperationException("No Zone route");
            }
        }
    }

    internal static bool IsInteractionInRange(Vector3 player, IGameObject? target, float range) =>
        target != null
        && player.Distance2D(target.Position) <= range
        && MathF.Abs(player.Y - target.Position.Y) <= 12f;

    private async Task Execute(List<PathStep> steps, CancellationToken token)
    {
        activeRoutes++;
        try
        {
            foreach (PathStep step in steps)
            {
                ChainResult result = await executor.Execute(step).WaitAsync(token);
                if (!result.IsSuccess)
                {
                    throw new InvalidOperationException(result.ErrorMessage ?? "Could not reach ground");
                }
            }
        }
        finally
        {
            activeRoutes--;
        }
    }

    public void Stop()
    {
        manager.CancelWhere(name => name.StartsWith("ZoneNavigator", StringComparison.OrdinalIgnoreCase));
        pathfinder.Stop();
        vnav.Stop();
        AethernetTeleport.AbortIfBusy(lifestream);
    }
}
