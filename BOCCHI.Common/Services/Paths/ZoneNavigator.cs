using BOCCHI.Common.Data.Aethernet;
using BOCCHI.Common.Data.Paths;
using BOCCHI.Common.Data.Zones;
using BOCCHI.Common.Data.Zones.Graph;
using BOCCHI.Common.Data.Zones.Graph.Traversal;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using Ocelot.Chain;
using Ocelot.Chain.Thread;
using Ocelot.Extensions;
using Ocelot.Ipc.Lifestream;
using Ocelot.Ipc.MappingTheRealm;
using Ocelot.Ipc.VNavmesh;
using Ocelot.Services.Logger;
using Ocelot.Services.Pathfinding;
using System.Numerics;
using Path = Ocelot.Services.Pathfinding.Path;

namespace BOCCHI.Common.Services.Paths;

public class ZoneNavigator(
    IZoneProvider zones,
    IObjectTable objects,
    IPathfinder pathfinder,
    IVNavmeshIpc vnav,
    ILifestreamIpc lifestream,
    IChainManager manager,
    IMainThread mainThread,
    IPathStepExecutor executor,
    ILogger<ZoneNavigator> logger
) : IZoneNavigator
{
    private int activeRoutes;

    private Task<T> OnMainThread<T>(Func<T> action) =>
        mainThread.InvokeAsync(() => Task.FromResult(action()));

    private Task OnMainThread(Action action) =>
        mainThread.InvokeAsync(() =>
        {
            action();
            return Task.CompletedTask;
        });

    private Task<Vector3?> GetPlayerPosition() =>
        OnMainThread(() => objects.LocalPlayer is { } player ? player.Position : (Vector3?)null);

    public bool IsAvailable => vnav.IsAvailable() && lifestream.IsAvailable;

    public bool HasPartialPaths => true;

    public bool IsPathing() => activeRoutes > 0 || pathfinder.GetState() != PathfindingState.Idle;

    public MappingTheRealmMovement GetMovement() => MappingTheRealmMovement.Default;

    public virtual async Task<List<PathStep>> Plan(Vector3 from, Vector3 destination, bool allowReturn, bool allowAethernet = true, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (allowAethernet || allowReturn)
        {
            await OnMainThread(OccultCrescentHelper.SnapshotAethernetUnlocks);
        }

        IZone zone = zones.GetZone();
        ZoneGraph graph = await ZoneGraphs.GetGraph(zone, pathfinder, logger);
        token.ThrowIfCancellationRequested();
        Node goal = await ZoneGraphs.PrepareGoal(graph, zone, destination, pathfinder, logger);
        token.ThrowIfCancellationRequested();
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
        token.ThrowIfCancellationRequested();
        logger.Debug("Zone route: {Steps}", string.Join(" -> ", steps.Select(step => step.Describe())));
        return steps;
    }

    public async Task PathTo(uint territory, Vector3 position, CancellationToken token, MovementOptions? options = null)
    {
        if (await GetPlayerPosition() is not { } from || from.Distance2D(position) <= 2f)
        {
            return;
        }

        List<PathStep> steps = await Plan(
            from,
            position,
            options?.UseAetherytes != false,
            options?.UseAethernet != false, token);
        if (steps.Count == 0)
        {
            throw new InvalidOperationException("No Zone route");
        }

        await Execute(steps, token, options);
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

        return await GetPlayerPosition() ?? position;
    }

    public async Task PathToArea(uint territory, Vector3 center, float radius, bool includeHeight, CancellationToken token, MovementOptions? options = null)
    {
        if (radius <= 0f)
        {
            await PathTo(territory, center, token, options);
            return;
        }

        if (await GetPlayerPosition() is { } from)
        {
            float distance = includeHeight
                ? Vector3.Distance(from, center)
                : from.Distance2D(center);
            if (distance <= radius)
            {
                return;
            }

            Vector3 target = await OnMainThread(() => MappingTheRealmRoute.AreaTarget(center, vnav, pathfinder));
            List<PathStep> steps = await Plan(
                from,
                target,
                options?.UseAetherytes != false,
                options?.UseAethernet != false, token);
            if (steps.Count == 0)
            {
                throw new InvalidOperationException("No Zone route");
            }

            if (steps[^1].PathStepData is Pathfind(var destination, _))
            {
                steps[^1] = PathStep.Pathfind(destination, radius);
            }

            await Execute(steps, token, options);
        }
    }

    public async Task PathToInteractable(uint territory, Vector3 position, uint baseId, float range, CancellationToken token, MovementOptions? options = null)
    {
        if (await GetPlayerPosition() is not { } from)
        {
            return;
        }

        List<PathStep> steps = await Plan(
            from,
            position,
            options?.UseAetherytes != false,
            options?.UseAethernet != false, token);
        if (steps.Count == 0)
        {
            throw new InvalidOperationException("No Zone route");
        }

        for (int correction = 0; ; correction++)
        {
            if (range > 0f && steps[^1].Kind == PathStepKind.Pathfind)
            {
                await Execute(steps[..^1], token, options);
                if (await TryWalkToInteraction(position, baseId, range, token))
                {
                    return;
                }
            }
            else
            {
                await Execute(steps, token, options);
            }

            if (range <= 0f
                || await ReadInteractionSnapshot(baseId, position) is not { } snapshot)
            {
                return;
            }

            (Vector3 currentPlayer, Vector3? target) = snapshot;
            string candidates = await DescribeInteractionCandidates(baseId, currentPlayer);
            logger.Debug("Interaction validation {BaseId}: player={Player:f2}, range={Range}, candidates={Candidates}",
                baseId, currentPlayer, range, candidates);

            if (IsInteractionInRange(currentPlayer, target, range))
            {
                return;
            }

            if (correction >= 2)
            {
                throw new InvalidOperationException($"Could not reach interaction range for {baseId}");
            }

            position = target ?? position;
            steps = await Plan(
                currentPlayer,
                position,
                options?.UseAetherytes != false,
                options?.UseAethernet != false, token);
            if (steps.Count == 0)
            {
                throw new InvalidOperationException("No Zone route");
            }
        }
    }

    private async Task<bool> TryWalkToInteraction(Vector3 position, uint baseId, float range, CancellationToken token)
    {
        if (await ReadInteractionSnapshot(baseId, position) is not { } initial)
        {
            return false;
        }

        (Vector3 from, Vector3? target) = initial;
        if (target == null)
        {
            return false;
        }

        if (IsInteractionInRange(from, target, range))
        {
            return true;
        }

        token.ThrowIfCancellationRequested();
        Path? path = await FindInteractionPath(from, target.Value, range, pathfinder);
        token.ThrowIfCancellationRequested();
        if (path == null)
        {
            logger.Debug("No walkable interaction approach for {BaseId} at {Position:f2}", baseId, target.Value);
            return false;
        }

        logger.Debug(
            "Interaction approach {BaseId}: from={From:f2}, via={Via:f2}, target={Target:f2}, distance={Distance:F1}",
            baseId,
            from,
            path.Nodes[^1],
            target.Value,
            path.Distance);

        await OnMainThread(() =>
        {
            pathfinder.Stop();
            vnav.Stop();
            pathfinder.FollowPath(path);
        });
        DateTime started = DateTime.UtcNow;
        DateTime deadline = started + TimeSpan.FromSeconds(45);
        try
        {
            while (DateTime.UtcNow < deadline)
            {
                token.ThrowIfCancellationRequested();
                if (await ReadInteractionSnapshot(baseId, target ?? position) is not { } current)
                {
                    return false;
                }

                (Vector3 currentPosition, target) = current;
                if (IsInteractionInRange(currentPosition, target, range))
                {
                    return true;
                }

                if (DateTime.UtcNow - started >= TimeSpan.FromMilliseconds(500)
                    && pathfinder.GetState() == PathfindingState.Idle
                    && !vnav.IsRunning()
                    && !vnav.IsPathfinding())
                {
                    return false;
                }

                await Task.Delay(100, token);
            }

            return false;
        }
        finally
        {
            await OnMainThread(() =>
            {
                pathfinder.Stop();
                vnav.Stop();
            });
        }
    }

    private Task<(Vector3 Player, Vector3? Target)?> ReadInteractionSnapshot(uint baseId, Vector3 position) =>
        OnMainThread(() =>
        {
            if (objects.LocalPlayer is not { } player)
            {
                return ((Vector3 Player, Vector3? Target)?)null;
            }

            Vector3? target = objects
                .Where(o => o.BaseId == baseId && !o.IsDead)
                .OrderBy(o => Vector3.DistanceSquared(o.Position, position))
                .Select(o => (Vector3?)o.Position)
                .FirstOrDefault();
            return (player.Position, target);
        });

    private Task<string> DescribeInteractionCandidates(uint baseId, Vector3 player) =>
        OnMainThread(() => string.Join(" | ", objects
            .Where(o => o.BaseId == baseId)
            .Select(o => $"{o.GameObjectId:X8}/{o.ObjectKind}/targetable={o.IsTargetable}/pos={o.Position:f2}/d2={player.Distance2D(o.Position):F2}")));

    internal static async Task<Path?> FindInteractionPath(
        Vector3 from,
        Vector3 target,
        float range,
        IPathfinder pathfinder)
    {
        const float endpointTolerance = 0.5f;
        Path? best = null;
        foreach (Vector3 candidate in InteractionCandidates(from, target, range))
        {
            Path path = await pathfinder.Pathfind(new(candidate)
            {
                From = from,
                AllowFlying = false,
            });
            if (path.HasEndpointWithin(candidate, endpointTolerance)
                && (best == null || path.Distance < best.Distance))
            {
                best = path;
            }
        }

        return best;
    }

    private static IEnumerable<Vector3> InteractionCandidates(Vector3 from, Vector3 target, float range)
    {
        yield return target;

        float radius = range - 0.5f;
        if (radius <= 0f)
        {
            yield break;
        }

        float angle = MathF.Atan2(from.Z - target.Z, from.X - target.X);
        for (var i = 0; i < 8; i++)
        {
            float theta = angle + i * MathF.PI / 4f;
            yield return target + new Vector3(MathF.Cos(theta) * radius, 0f, MathF.Sin(theta) * radius);
        }
    }

    internal static bool IsInteractionInRange(Vector3 player, Vector3? target, float range) =>
        target is { } position
        && player.Distance2D(position) <= range
        && MathF.Abs(player.Y - position.Y) <= 12f;

    private async Task Execute(List<PathStep> steps, CancellationToken token, MovementOptions? options = null)
    {
        token.ThrowIfCancellationRequested();
        activeRoutes++;
        try
        {
            foreach (PathStep step in steps)
            {
                ChainResult result = await executor.Execute(step, options).WaitAsync(token);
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
