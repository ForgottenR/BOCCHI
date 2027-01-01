using System.Numerics;
using BOCCHI.Automator.Services.Paths;
using BOCCHI.Common.Data.Aethernet;
using BOCCHI.Common.Data.Paths;
using BOCCHI.Common.Data.Zones;
using BOCCHI.Common.Data.KnowledgeCrystals;
using BOCCHI.Common.Data.Zones.Graph;
using BOCCHI.Common.Data.Zones.Graph.Factory;
using BOCCHI.Common.Data.Zones.Graph.Traversal;
using BOCCHI.Common.Data.Zones.Implementations.SouthHorn;
using BOCCHI.Common.Services;
using BOCCHI.Common.Services.Paths;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using BOCCHI.Common.Config;
using Ocelot.Chain;
using Ocelot.Chain.Thread;
using Ocelot.Extensions;
using Ocelot.Ipc.Lifestream;
using Ocelot.Ipc.MappingTheRealm;
using Ocelot.Ipc.VNavmesh;
using Ocelot.Services.Pathfinding;
using Xunit;
using Path = Ocelot.Services.Pathfinding.Path;

namespace BOCCHI.Tests;

public class ZoneNavigationTests
{
    [Fact]
    public async Task DirectNavigationUsesOnlyTheLocalWalkStep()
    {
        ZoneNavigator navigator = Navigator();

        List<PathStep> steps = await navigator.Plan(
            new Vector3(-100f, 70f, 0f),
            new Vector3(100f, 70f, 100f),
            allowReturn: false,
            allowAethernet: false);

        Pathfind step = Assert.IsType<Pathfind>(Assert.Single(steps).PathStepData);
        Assert.Equal(5f, step.range);
    }

    [Fact]
    public async Task ActivityRouteUsesRealShardWalkingCostsInsteadOfStraightLineDistance()
    {
        SouthHorn zone = new(StandIn.For<IObjectTable>());
        Vector3 destination = zone.GetNormalFateData().Single(fate => fate.Id == 1967).Position;
        AethernetData north = zone.GetAethernetShards().Single(shard => shard.Id == 4928);
        IPathfinder? pathfinder = null!;
        pathfinder = StandIn.For<IPathfinder>(p => p.Answers(
            "Pathfind",
            args =>
            {
                PathfinderConfig config = (PathfinderConfig)args[0]!;
                Vector3 from = config.From ?? Vector3.Zero;
                Vector3 to = config.To();
                List<Vector3> nodes = [from];
                if (from == north.GetInteractPosition() && to == destination)
                {
                    nodes.Add(new Vector3(to.X, from.Y, from.Z));
                }

                nodes.Add(to);
                return Task.FromResult(new Path(nodes, config));
            }));
        ZoneGraph graph = await new GraphFactory().BuildAsync(
            new GraphConfig(pathfinder, new QuietLog<GraphConfig>()),
            zone);
        Node activity = graph.GetActivityNodes().Single(node =>
            node.Metadata is ActivityNodeMetadata { Id: 1967 });
        Vector3 offsetDestination = activity.Position + new Vector3(2f, 0f, -3f);
        Node goal = await ZoneGraphs.PrepareGoal(
            graph,
            zone,
            offsetDestination,
            pathfinder,
            new QuietLog<GraphConfig>());

        Assert.Equal(activity.Id, goal.Id);
        Assert.Equal(offsetDestination, goal.Position);

        List<PathStep> steps = await WithUnlockedAethernet(async () =>
        {
            GraphTraverser traverser = new(graph, pathfinder, new QuietLog<GraphTraverser>());
            traverser.AddCalculator(new WalkTeleportWalkCalculator());
            return await traverser.FindPath(zone.GetStartingPosition(), goal);
        });

        Teleport teleport = Assert.IsType<Teleport>(Assert.Single(steps, step => step.Kind == PathStepKind.Teleport).PathStepData);
        Assert.Equal(4929u, teleport.placeNameId);
    }

    [Fact]
    public async Task NearShardRouteRejectsAnOffMeshApproachEndpoint()
    {
        SouthHorn zone = new(StandIn.For<IObjectTable>());
        AethernetData north = zone.GetAethernetShards().Single(shard => shard.Id == 4928);
        Vector3 from = new(-187.25f, 2.57f, -607.70f);
        Vector3 standOff = north.GetCampStandOffPosition(from);
        Vector3 stoppedShort = new(-172.43f, 6.02f, -602.61f);
        IPathfinder pathfinder = PathfinderWithRejectedEndpoint(standOff, stoppedShort);
        ZoneGraph graph = await new GraphFactory().BuildAsync(
            new GraphConfig(pathfinder, new QuietLog<GraphConfig>()),
            zone);
        Vector3 destination = zone.GetCriticalEncounterData().Single(activity => activity.Id == 37).Position;
        Node goal = await ZoneGraphs.PrepareGoal(
            graph,
            zone,
            destination,
            pathfinder,
            new QuietLog<GraphConfig>());

        List<PathStep> steps = await WithUnlockedAethernet(async () =>
        {
            GraphTraverser traverser = new(graph, pathfinder, new QuietLog<GraphTraverser>());
            traverser.AddCalculator(new WalkTeleportWalkCalculator());
            return await traverser.FindPath(from, goal);
        });

        Pathfind approach = Assert.IsType<Pathfind>(steps[0].PathStepData);
        Assert.Equal(north.GetInteractPosition(), approach.destination);
        Teleport teleport = Assert.IsType<Teleport>(Assert.Single(steps, step => step.Kind == PathStepKind.Teleport).PathStepData);
        Assert.Equal(4947u, teleport.placeNameId);
    }

    [Fact]
    public async Task InteractableTravelValidatesTheActualChestNotTheFloorProjection()
    {
        SouthHorn zone = new(StandIn.For<IObjectTable>());
        Vector3 playerPosition = new(302.1374f, 55.999996f, 643.58014f);
        Vector3 chestPosition = new(294.8805f, 56.076904f, 640.2228f);
        Vector3 projected = new(303.2f, 56f, 644.98f);
        IPlayerCharacter player = StandIn.For<IPlayerCharacter>(p => p.Answers("Position", _ => playerPosition));
        IGameObject chest = StandIn.For<IGameObject>(o => o
            .Answers("BaseId", 1825u)
            .Answers("Position", chestPosition)
            .Answers("IsTargetable", true));
        List<IGameObject> objectList = [chest];
        IObjectTable objects = StandIn.For<IObjectTable>(o => o
            .Answers("LocalPlayer", player)
            .Answers("GetEnumerator", _ => objectList.GetEnumerator()));
        IPathfinder? pathfinder = null!;
        pathfinder = StandIn.For<IPathfinder>(p => p
            .Answers("Pathfind", args =>
            {
                PathfinderConfig config = (PathfinderConfig)args[0]!;
                Vector3 from = config.From ?? playerPosition;
                Vector3 to = config.To();
                return Task.FromResult(new Path(to == chestPosition ? [from, projected] : [from, to], config));
            })
            .Answers("FollowPath", args =>
            {
                playerPosition = ((Path)args[0]!).Nodes[^1];
                return null;
            }));
        ZoneNavigator navigator = new(
            StandIn.For<IZoneProvider>(z => z.Answers("GetZone", zone)),
            objects,
            pathfinder,
            StandIn.For<IVNavmeshIpc>(),
            StandIn.For<ILifestreamIpc>(),
            StandIn.For<IChainManager>(),
            new MainThreadDispatcher(),
            StandIn.For<IPathStepExecutor>(),
            new QuietLog<ZoneNavigator>());

        await navigator.PathToInteractable(
            1252,
            chestPosition,
            1825,
            2f,
            CancellationToken.None,
            new MovementOptions { UseAetherytes = false, UseAethernet = false });

        Assert.True(playerPosition.Distance2D(chestPosition) <= 2f);
        Assert.NotEqual(projected, playerPosition);
        Assert.Contains("FollowPath", ((StandIn)pathfinder).Calls);
    }

    [Fact]
    public async Task OnFootOptionsReachThePathStepExecutor()
    {
        MovementOptions? received = null;
        IPathStepExecutor executor = StandIn.For<IPathStepExecutor>(e => e.Answers("Execute", args =>
        {
            received = args.Length > 1 ? args[1] as MovementOptions : null;
            return Task.FromResult(ChainResult.Success());
        }));
        ZoneNavigator navigator = Navigator(executor);

        await navigator.PathTo(
            1252,
            new Vector3(100f, 70f, 100f),
            CancellationToken.None,
            MovementOptions.OnFoot with { UseAetherytes = false, UseAethernet = false });

        Assert.NotNull(received);
        Assert.False(received.UseMount);
    }

    [Fact]
    public void OnFootDisablesTheMountCallback()
    {
        SouthHorn zone = new(StandIn.For<IObjectTable>());
        PathStepExecutor executor = new(
            StandIn.For<IChainFactory>(),
            StandIn.For<IChainManager>(),
            StandIn.For<IObjectTable>(),
            StandIn.For<ICondition>(),
            StandIn.For<IZoneProvider>(z => z.Answers("GetZone", zone)),
            StandIn.For<IGameGui>(),
            StandIn.For<IPathfinder>(),
            StandIn.For<IVNavmeshIpc>(),
            new AutomatorConfig(),
            StandIn.For<IManualMovementDetector>(),
            StandIn.For<IMainThread>(),
            new QuietLog<PathStepExecutor>());
        Pathfind travel = new(new Vector3(294.88f, 56.08f, 640.22f), 2f);

        PathfinderConfig onFoot = executor.BuildPathfindConfig(travel, MovementOptions.OnFoot);
        PathfinderConfig defaultMovement = executor.BuildPathfindConfig(travel, null);

        Assert.Null(onFoot.WhileMoving);
        Assert.NotNull(defaultMovement.WhileMoving);
        Assert.Equal(2f, onFoot.DistanceThreshold);
        Assert.Equal(0f, onFoot.RetryDistanceThreshold);
    }

    [Fact]
    public async Task CancellationDuringPlanningDoesNotStartTheRoute()
    {
        using CancellationTokenSource cancellation = new();
        IPathfinder? pathfinder = null!;
        pathfinder = StandIn.For<IPathfinder>(p => p.Answers("Pathfind", args =>
        {
            cancellation.Cancel();
            PathfinderConfig config = (PathfinderConfig)args[0]!;
            return Task.FromResult(new Path([config.From ?? Vector3.Zero, config.To()], config));
        }));
        IPathStepExecutor executor = StandIn.For<IPathStepExecutor>();
        ZoneNavigator navigator = Navigator(executor, pathfinder);

        await Assert.ThrowsAsync<OperationCanceledException>(() => navigator.PathTo(
            1252,
            new Vector3(100f, 70f, 100f),
            cancellation.Token,
            MovementOptions.OnFoot with { UseAetherytes = false, UseAethernet = false }));

        Assert.DoesNotContain("Execute", ((StandIn)executor).Calls);
    }

    [Fact]
    public async Task ArbitraryGoalDoesNotReuseAnActivityIdentity()
    {
        SouthHorn zone = new(StandIn.For<IObjectTable>());
        ZoneGraph graph = new();
        graph.AddNode(new()
        {
            Type = NodeType.NormalFate,
            Position = Vector3.Zero,
        });
        Vector3 destination = new(2000f, 70f, 2000f);

        Node goal = await ZoneGraphs.PrepareGoal(
            graph,
            zone,
            destination,
            StandIn.For<IPathfinder>(),
            new QuietLog<GraphConfig>());

        Assert.Equal(NodeType.PotChest, goal.Type);
        Assert.Equal(destination, goal.Position);
        Assert.IsType<BlankNodeMetadata>(goal.Metadata);
        Assert.False(graph.Nodes.ContainsKey(goal.Id));
    }

    [Fact]
    public void TeleportStepsDescribeTheirExplicitDestination()
    {
        PathStep step = PathStep.Teleport(4930);

        Assert.Equal(PathStepKind.Teleport, step.Kind);
        Assert.Equal("Teleport to aethernet 4930", step.Describe());
    }

    [Fact]
    public void ProblematicShardsUseTheirValidatedInteractionHeights()
    {
        SouthHorn zone = new(StandIn.For<IObjectTable>());
        AethernetData eldergrowth = zone.GetAethernetShards().Single(a => a.Id == 4930);
        AethernetData stonemarsh = zone.GetAethernetShards().Single(a => a.Id == 4947);

        Assert.Equal(103f, eldergrowth.GetInteractPosition().Y);
        Assert.Equal(97.2f, stonemarsh.GetInteractPosition().Y, precision: 1);
    }

    [Fact]
    public void BuffZoneUsesItsAuthoredPositionInsteadOfSnappingAway()
    {
        SouthHorn zone = new(StandIn.For<IObjectTable>());
        Vector3 center = zone.GetBuffZone()!.Value.Center;

        Assert.False(PathStepExecutor.ShouldSnapToFloorForDestination(zone, center));
        Assert.True(PathStepExecutor.ShouldSnapToFloorForDestination(zone, new Vector3(100f, 70f, 100f)));
    }

    [Fact]
    public void MissingInteractionTargetDoesNotCountAsSuccess()
    {
        Vector3 player = new(843f, 73f, -706f);
        Vector3 crystal = new(835.99f, 75.12f, -709.39f);

        Assert.False(ZoneNavigator.IsInteractionInRange(player, null, 3.75f));
        Assert.False(ZoneNavigator.IsInteractionInRange(player, crystal, 3.75f));
        Assert.True(ZoneNavigator.IsInteractionInRange(crystal, crystal, 3.75f));
    }

    [Fact]
    public void LongTripsCanMountFromCampButShortBuffWalksCannot()
    {
        Vector3 playerPosition = new(839.23f, 72.75f, -706.88f);
        IPlayerCharacter player = StandIn.For<IPlayerCharacter>(p => p.Answers("Position", playerPosition));
        IObjectTable objects = StandIn.For<IObjectTable>(o => o.Answers("LocalPlayer", player));
        ICondition conditions = StandIn.For<ICondition>();

        Assert.False(MountWait.ShouldSkip(conditions, objects, new Vector3(617.09f, 66.55f, -703.88f)));
        Assert.True(MountWait.ShouldSkip(conditions, objects, new Vector3(835.99f, 75.12f, -709.39f)));
    }

    [Fact]
    public async Task InteractionReadsStayOnTheMainThreadAfterAsyncPlanning()
    {
        MainThreadDispatcher mainThread = new();
        SouthHorn zone = new(StandIn.For<IObjectTable>());
        Vector3 crystalPosition = new(835.9902f, 75.12211f, -709.3925f);
        Vector3 playerPosition = new(834.87915f, 72.99999f, -699.59607f);
        IPlayerCharacter player = StandIn.For<IPlayerCharacter>(p => p.Answers("Position", _ => playerPosition));
        IGameObject crystal = StandIn.For<IGameObject>(o => o
            .Answers("BaseId", KnowledgeCrystalData.BaseId)
            .Answers("Position", crystalPosition)
            .Answers("IsTargetable", false));
        List<IGameObject> objectList = [crystal];
        IObjectTable objects = StandIn.For<IObjectTable>(o => o
            .Answers("LocalPlayer", _ => mainThread.IsMainThread
                ? player
                : throw new InvalidOperationException("Not on main thread!"))
            .Answers("GetEnumerator", _ => mainThread.IsMainThread
                ? objectList.GetEnumerator()
                : throw new InvalidOperationException("Not on main thread!")));
        IPathfinder? pathfinder = null!;
        pathfinder = StandIn.For<IPathfinder>(p => p
            .Answers("Pathfind", args =>
            {
                PathfinderConfig config = (PathfinderConfig)args[0]!;
                return YieldPath(config, pathfinder, config.From ?? playerPosition, config.To());
            })
            .Answers("FollowPath", args =>
            {
                playerPosition = ((Path)args[0]!).Nodes[^1];
                return null;
            }));
        ZoneNavigator navigator = new(
            StandIn.For<IZoneProvider>(z => z.Answers("GetZone", zone)),
            objects,
            pathfinder,
            StandIn.For<IVNavmeshIpc>(),
            StandIn.For<ILifestreamIpc>(),
            StandIn.For<IChainManager>(),
            mainThread,
            StandIn.For<IPathStepExecutor>(),
            new QuietLog<ZoneNavigator>());

        await navigator.PathToInteractable(
            1252,
            crystalPosition,
            KnowledgeCrystalData.BaseId,
            3.75f,
            CancellationToken.None,
            new MovementOptions { UseAetherytes = false, UseAethernet = false });

        Assert.True(playerPosition.Distance2D(crystalPosition) <= 3.75f);
        Assert.True(mainThread.DispatchCount > 0);
    }

    [Fact]
    public async Task AreaNavigationKeepsTheRequestedArrivalRadius()
    {
        Pathfind? executed = null;
        IPathStepExecutor executor = StandIn.For<IPathStepExecutor>(e => e.Answers("Execute", args =>
        {
            if (args[0] is PathStep { PathStepData: Pathfind travel })
            {
                executed = travel;
            }

            return Task.FromResult(ChainResult.Success());
        }));
        IPathfinder? pathfinder = null!;
        pathfinder = StandIn.For<IPathfinder>(p => p
            .Answers("Pathfind", args =>
            {
                PathfinderConfig config = (PathfinderConfig)args[0]!;
                return Task.FromResult(new Path([config.From ?? Vector3.Zero, config.To()], config));
            })
            .Answers("SnapToMesh", args => args[0]));
        ZoneNavigator navigator = Navigator(executor, pathfinder);

        await navigator.PathToArea(
            1252,
            new Vector3(100f, 70f, 100f),
            4.5f,
            includeHeight: true,
            CancellationToken.None,
            new MovementOptions { UseAetherytes = false, UseAethernet = false });

        Assert.NotNull(executed);
        Assert.Equal(4.5f, executed.range);
    }

    private static async Task<Path> YieldPath(PathfinderConfig config, IPathfinder owner, Vector3 from, Vector3 to)
    {
        await Task.Yield();
        return new Path([from, to], config);
    }

    private static IPathfinder PathfinderWithRejectedEndpoint(Vector3 rejectedTarget, Vector3 endpoint)
    {
        IPathfinder? pathfinder = null!;
        pathfinder = StandIn.For<IPathfinder>(p => p.Answers(
            "Pathfind",
            args =>
            {
                PathfinderConfig config = (PathfinderConfig)args[0]!;
                Vector3 from = config.From ?? Vector3.Zero;
                Vector3 to = config.To();
                return Task.FromResult(new Path(to == rejectedTarget ? [from, endpoint] : [from, to], config));
            }));
        return pathfinder;
    }

    private static async Task<T> WithUnlockedAethernet<T>(Func<Task<T>> action)
    {
        IFramework? previousFramework = ECommons.DalamudServices.Svc.Framework;
        try
        {
            IFramework framework = StandIn.For<IFramework>(f => f.Answers("IsInFrameworkUpdateThread", false));
            typeof(ECommons.DalamudServices.Svc)
                .GetProperty(nameof(ECommons.DalamudServices.Svc.Framework))!
                .SetValue(null, framework);
            return await action();
        }
        finally
        {
            typeof(ECommons.DalamudServices.Svc)
                .GetProperty(nameof(ECommons.DalamudServices.Svc.Framework))!
                .SetValue(null, previousFramework);
        }
    }

    private static ZoneNavigator Navigator(IPathStepExecutor? executor = null, IPathfinder? pathfinder = null)
    {
        SouthHorn zone = new(StandIn.For<IObjectTable>());
        pathfinder ??= StandIn.For<IPathfinder>(p => p.Answers(
            "Pathfind",
            args =>
            {
                PathfinderConfig config = (PathfinderConfig)args[0]!;
                Vector3 from = config.From ?? Vector3.Zero;
                Vector3 to = config.To();
                return Task.FromResult(new Path([from, to], config));
            }));
        return new ZoneNavigator(
            StandIn.For<IZoneProvider>(z => z.Answers("GetZone", zone)),
            StandIn.For<IObjectTable>(o => o.Answers("LocalPlayer", StandIn.For<IPlayerCharacter>())),
            pathfinder,
            StandIn.For<IVNavmeshIpc>(v => v.Answers("TryFindPointOnMesh", args =>
            {
                args[^1] = args[0];
                return false;
            })),
            StandIn.For<ILifestreamIpc>(),
            StandIn.For<IChainManager>(),
            new MainThreadDispatcher(),
            executor ?? StandIn.For<IPathStepExecutor>(),
            new QuietLog<ZoneNavigator>());
    }

    private sealed class MainThreadDispatcher : IMainThread
    {
        private int active;

        public bool IsMainThread => active > 0;

        public int DispatchCount { get; private set; }

        public void Post(Action action) => action();

        public Task SwitchAsync(CancellationToken ct = default) => Task.CompletedTask;

        public async Task<T> InvokeAsync<T>(Func<Task<T>> func, CancellationToken ct = default)
        {
            DispatchCount++;
            active++;
            try
            {
                return await func();
            }
            finally
            {
                active--;
            }
        }

        public async Task InvokeAsync(Func<Task> func, CancellationToken ct = default)
        {
            DispatchCount++;
            active++;
            try
            {
                await func();
            }
            finally
            {
                active--;
            }
        }
    }
}
