using Ocelot.Extensions;
using Ocelot.Services.Logger;
using Ocelot.Services.Pathfinding;
using System.Numerics;
using Path = Ocelot.Services.Pathfinding.Path;

namespace BOCCHI.Common.Data.Zones.Graph;

public class GraphConfig(IPathfinder pathfinder, ILogger logger)
{
#if DEBUG
    public static readonly List<List<Vector3>> DebugPathLines = [];
#endif

    public float TeleportCost { get; init; } = NavigationConstants.AethernetHopCost;

    public async Task<float> GetWalkingCost(Vector3 from, Vector3 to)
    {
        logger.Debug($"Calculating walking cost (from = {from:f2}, to = {to:f2})");
        Path result = await pathfinder.Pathfind(new(to)
        {
            From = from,
            AllowFlying = false
        });

#if DEBUG
        DebugPathLines.Add(result.Nodes.ToList());
#endif

        return result.CostOrUnreachable();
    }

    public async Task<float> GetWalkingCost(Node from, Node to) => await GetWalkingCost(from.Position, to.Position);
}

/// <summary>
///     vnav reports <c>Distance 0</c> for a path it could not build (fewer than two nodes).
///     Treat that as unreachable so traversal does not prefer a failed path as free.
/// </summary>
public static class PathReachability
{
    public static bool IsReachable(this Path path) => path.Nodes.Count >= 2;

    public static bool HasEndpointWithin(this Path path, Vector3 target, float tolerance) =>
        path.IsReachable()
        && path.Nodes[^1].Distance2D(target) <= tolerance
        && MathF.Abs(path.Nodes[^1].Y - target.Y) <= tolerance;

    /// <summary>Path cost, or <see cref="float.PositiveInfinity"/> when vnav could not reach it.</summary>
    public static float CostOrUnreachable(this Path path) =>
        path.IsReachable() ? path.Distance : float.PositiveInfinity;
}
