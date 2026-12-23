using System.Collections.Concurrent;
using System.Numerics;
using BOCCHI.Common.Data.Zones.Graph.Factory;
using Ocelot.Extensions;
using Ocelot.Services.Logger;
using Ocelot.Services.Pathfinding;
using Path = System.IO.Path;

namespace BOCCHI.Common.Data.Zones.Graph;

public static class ZoneGraphs
{
    private const int GraphSchemaVersion = 8;

    private static readonly ConcurrentDictionary<ZoneId, Task<ZoneGraph>> Graphs = new();
    private static readonly ConcurrentDictionary<ZoneId, SemaphoreSlim> ConnectionGates = new();

    private static string? cacheDirectory;

    public static void Initialize(string pluginConfigDirectory) =>
        cacheDirectory = Path.Combine(pluginConfigDirectory, "zone_graphs");

    public static Task<ZoneGraph> GetGraph(IZone zone, IPathfinder pathfinder, ILogger logger) =>
        Graphs.GetOrAdd(zone.ZoneId, _ => LoadOrBuild(zone, pathfinder, logger));

    public static async Task<Node> PrepareGoal(ZoneGraph graph, IZone zone, Vector3 destination, IPathfinder pathfinder, ILogger logger)
    {
        Node? activity = graph.GetActivityNodes()
            .Where(node => node.Position.Distance2D(destination) <= NavigationConstants.EventArrivalRadius)
            .MinBy(node => Vector3.DistanceSquared(node.Position, destination));
        if (activity == null)
        {
            return new()
            {
                Type = NodeType.PotChest,
                Position = destination,
            };
        }

        Node goal = new()
        {
            Id = activity.Id,
            Type = NodeType.PotChest,
            Position = destination,
            Metadata = activity.Metadata,
        };
        if (graph.GetInboundTeleports(activity).Count > 0)
        {
            return goal;
        }

        SemaphoreSlim gate = ConnectionGates.GetOrAdd(zone.ZoneId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            if (graph.GetInboundTeleports(activity).Count > 0)
            {
                return goal;
            }

            GraphConfig config = new(pathfinder, logger)
            {
                TeleportCost = NavigationConstants.AethernetHopCost,
            };
            await graph.ConnectToNearestTeleports([activity], config);
            await graph.ConnectToBaseCamp([activity], config);
            await Save(graph, zone, logger);
        }
        finally
        {
            gate.Release();
        }

        return goal;
    }

    private static async Task<ZoneGraph> LoadOrBuild(IZone zone, IPathfinder pathfinder, ILogger logger)
    {
        ZoneGraph? cached = await TryLoad(zone, logger);
        if (cached != null)
        {
            return cached;
        }

        GraphConfig config = new(pathfinder, logger)
        {
            TeleportCost = NavigationConstants.AethernetHopCost,
        };
        ZoneGraph built = await new GraphFactory().BuildAsync(config, zone);
        built.ClearCriticalEncounterCombatRadii();
        return built;
    }

    private static async Task<ZoneGraph?> TryLoad(IZone zone, ILogger logger)
    {
        string? path = CachePath(zone);
        if (path == null || !File.Exists(path))
        {
            return null;
        }

        try
        {
            ZoneGraph? graph = ZoneGraph.FromJson(await File.ReadAllTextAsync(path));
            if (graph == null || !graph.CoversZoneActivities(zone))
            {
                logger.Warning("Zone graph cache is incomplete for {Zone}; rebuilding it", zone.ZoneId);
                return null;
            }

            graph.ClearCriticalEncounterCombatRadii();
            logger.Debug("Loaded zone graph from {Path}", path);
            return graph;
        }
        catch (Exception ex)
        {
            logger.Warning(ex, "Failed to load zone graph {Path}; rebuilding it", path);
            return null;
        }
    }

    private static async Task Save(ZoneGraph graph, IZone zone, ILogger logger)
    {
        string? path = CachePath(zone);
        if (path == null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temporary = path + ".tmp";
            await File.WriteAllTextAsync(temporary, graph.ToJson());
            File.Move(temporary, path, true);
        }
        catch (Exception ex)
        {
            logger.Warning(ex, "Failed to save zone graph {Path}", path);
        }
    }

    private static string? CachePath(IZone zone) =>
        cacheDirectory == null ? null : Path.Combine(cacheDirectory, $"{(ushort)zone.ZoneId}.v{GraphSchemaVersion}.json");
}
