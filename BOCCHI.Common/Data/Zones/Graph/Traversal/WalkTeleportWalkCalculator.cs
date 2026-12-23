using BOCCHI.Common.Data.Aethernet;
using BOCCHI.Common.Data.Paths;
using Ocelot.Extensions;
using Ocelot.Services.Pathfinding;
using System.Numerics;
using Path = Ocelot.Services.Pathfinding.Path;

namespace BOCCHI.Common.Data.Zones.Graph.Traversal;

public class WalkTeleportWalkCalculator : IGraphCandidateCalculator
{
    /// <summary>Graph snap radius (45y; camp pad ~20–25y was too tight).</summary>
    private const float GraphSnapRadius = 45f;

    public string Key() => "WalkTeleportWalk";

    public async Task<TraversalCandidate?> CalculateAsync(ZoneGraph graph, Vector3 start, Node goal, IPathfinder pathfinder)
    {
        IReadOnlyList<(Node Teleport, float Cost)> inbounds = graph.GetUsableInboundTeleports(goal);
        if (inbounds.Count == 0 || inbounds[0].Teleport.Metadata is not TeleportNodeMetadata inboundMeta)
        {
            return null;
        }

        Node inbound = inbounds[0].Teleport;
        float walkToGoalFromInbound = inbounds[0].Cost;

        (Node Departure, float WalkCost, Vector3 Approach)? resolved = await ResolveDeparture(graph, start, pathfinder);
        if (resolved == null)
        {
            return null;
        }

        Node departure = resolved.Value.Departure;
        float walkToDepartureCost = resolved.Value.WalkCost;
        Vector3 approach = resolved.Value.Approach;

        // Same inbound shard = no Lifestream hop on that pad. Short: walk straight.
        // Long: prefer teleporting to a *different* inbound shard (#172 Lost on the Wind),
        // otherwise walk via the pad (never a fake cross-map Pathfind that skips TP).
        if (IsSameAetheryte(departure, inbound, inboundMeta))
        {
            float direct = start.Distance2D(goal.Position);
            if (direct <= NavigationConstants.MaxDirectWalkDistance)
            {
                return BuildWalkOnly(start, goal, walkToDepartureCost + walkToGoalFromInbound);
            }

            if (TryBuildTeleportViaAlternateInbound(
                    graph,
                    start,
                    goal,
                    departure,
                    walkToDepartureCost,
                    approach,
                    out TraversalCandidate? viaOther)
                && viaOther != null)
            {
                return viaOther;
            }

            return BuildViaShardWalk(
                start,
                goal,
                departure,
                walkToDepartureCost + walkToGoalFromInbound,
                approach);
        }

        // Field → base camp via shard loses to Return; leave to ReturnTeleportWalk.
        if (inbound.Type == NodeType.BaseCampAetheryte && departure.Type != NodeType.BaseCampAetheryte)
        {
            return null;
        }

        return new(
            walkToDepartureCost + NavigationConstants.AethernetHopCost + walkToGoalFromInbound,
            BuildTeleportSteps(departure, inboundMeta.AetheryteId, goal, inbound, start, approach));
    }

    private static async Task<(Node Departure, float WalkCost, Vector3 Approach)?> ResolveDeparture(
        ZoneGraph graph,
        Vector3 start,
        IPathfinder pathfinder)
    {
        Node? departure = null;
        Node? baseCamp = graph.GetBaseCampAetheryteNode();
        if (baseCamp != null && start.Distance2D(baseCamp.Position) <= NavigationConstants.CampRadius)
        {
            departure = baseCamp;
        }
        else if (graph.TryGetNode(start, GraphSnapRadius, out Node node) && node.IsTeleport())
        {
            departure = node;
        }
        else
        {
            departure = graph.GetNearestTeleport(start);
        }

        if (departure == null)
        {
            return null;
        }

        Vector3 approach = departure.GetCampStandOffPosition(start);
        if (start.Distance2D(departure.Position) <= DefaultLifestreamReadyRadius())
        {
            return (departure, 0f, approach);
        }

        Path? path = await AethernetNavigation.FindWalkableApproachPath(
            start,
            approach,
            departure.GetInteractPosition(),
            pathfinder);
        if (path == null)
        {
            return null;
        }

        return (departure, path.Distance, path.Nodes[^1]);
    }

    private static bool IsSameAetheryte(Node departure, Node inbound, TeleportNodeMetadata inboundMeta)
    {
        if (departure.Id == inbound.Id)
        {
            return true;
        }

        return departure.Metadata is TeleportNodeMetadata departureMeta
               && departureMeta.AetheryteId == inboundMeta.AetheryteId;
    }

    private static bool TryBuildTeleportViaAlternateInbound(
        ZoneGraph graph,
        Vector3 start,
        Node goal,
        Node departure,
        float walkToDepartureCost,
        Vector3 approach,
        out TraversalCandidate? candidate)
    {
        candidate = null;
        TraversalCandidate? best = null;

        foreach ((Node altInbound, float walkFromAlt) in graph.GetUsableInboundTeleports(goal))
        {
            if (altInbound.Metadata is not TeleportNodeMetadata altMeta)
            {
                continue;
            }

            if (IsSameAetheryte(departure, altInbound, altMeta))
            {
                continue;
            }

            // Field → base camp via shard is Return's job.
            if (altInbound.Type == NodeType.BaseCampAetheryte && departure.Type != NodeType.BaseCampAetheryte)
            {
                continue;
            }

            float cost = walkToDepartureCost + NavigationConstants.AethernetHopCost + walkFromAlt;
            TraversalCandidate option = new(
                cost,
                BuildTeleportSteps(departure, altMeta.AetheryteId, goal, altInbound, start, approach));
            if (best == null || option.TotalCost < best.TotalCost)
            {
                best = option;
            }
        }

        candidate = best;
        return best != null;
    }

    private static TraversalCandidate BuildWalkOnly(Vector3 start, Node goal, float cost) =>
        new(
            cost,
            [
                PathStep.Pathfind(
                    NavigationApproach.ResolveActivityApproach(goal, start),
                    NavigationConstants.EventArrivalRadius)
            ]);

    /// <summary>Same shard but far: walk to the pad, then to the activity (no Lifestream hop).</summary>
    private static TraversalCandidate BuildViaShardWalk(
        Vector3 start,
        Node goal,
        Node departure,
        float cost,
        Vector3 approach)
    {
        List<PathStep> steps = [];
        Vector3 standOff = approach;
        float ready = DefaultLifestreamReadyRadius();
        if (start.Distance2D(departure.Position) > ready
            && start.Distance2D(standOff) > AethernetNavigation.PathfindArrivalRadius + 0.5f)
        {
            steps.Add(PathStep.Pathfind(standOff, AethernetNavigation.PathfindArrivalRadius));
        }

        Vector3 fromPad = departure.GetInteractPosition();
        steps.Add(PathStep.Pathfind(
            NavigationApproach.ResolveActivityApproach(goal, fromPad),
            NavigationConstants.EventArrivalRadius));
        return new(cost, steps);
    }

    /// <summary>Pathfind to departure aetheryte, Teleport, then Pathfind to the goal.</summary>
    private static List<PathStep> BuildTeleportSteps(
        Node departure,
        uint aetheryteId,
        Node goal,
        Node inbound,
        Vector3 start,
        Vector3 approach)
    {
        List<PathStep> steps = [];

        // Skip Pathfind only when already inside Lifestream (magenta); stand-off is on that ring.
        float ready = DefaultLifestreamReadyRadius();
        if (start.Distance2D(departure.Position) > ready)
        {
            Vector3 standOff = approach;
            if (start.Distance2D(standOff) > AethernetNavigation.PathfindArrivalRadius + 0.5f)
            {
                steps.Add(PathStep.Pathfind(standOff, AethernetNavigation.PathfindArrivalRadius));
            }
        }

        steps.Add(PathStep.Teleport(aetheryteId));
        steps.Add(PathStep.Pathfind(
            NavigationApproach.ResolveActivityApproach(goal, inbound.Position),
            NavigationConstants.EventArrivalRadius));
        return steps;
    }

    private static float DefaultLifestreamReadyRadius() =>
        MathF.Max(2f, AethernetData.DefaultDeadRadius) + AethernetNavigation.PathfindArrivalRadius;
}
