using System.Collections.Concurrent;
using BOCCHI.Common.Data.Zones.Graph.Factory;
using Ocelot.Services.Logger;
using Ocelot.Services.Pathfinding;

namespace BOCCHI.Common.Data.Zones.Graph;

public static class ZoneGraphs
{
    private static readonly ConcurrentDictionary<ZoneId, Task<ZoneGraph>> Graphs = new();

    public static Task<ZoneGraph> GetGraph(IZone zone, IPathfinder pathfinder, ILogger logger) =>
        Graphs.GetOrAdd(zone.ZoneId, _ => new GraphFactory().BuildAsync(
            new GraphConfig(pathfinder, logger)
            {
                TeleportCost = NavigationConstants.AethernetHopCost,
            },
            zone));
}
