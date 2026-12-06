using System.Numerics;
using BOCCHI.Common.Data.Aethernet;
using BOCCHI.Common.Data.Paths;
using BOCCHI.Common.Data.Zones;
using BOCCHI.Common.Data.Zones.Graph;
using BOCCHI.Common.Data.Zones.Implementations.SouthHorn;
using BOCCHI.Common.Services;
using BOCCHI.Common.Services.Paths;
using Dalamud.Plugin.Services;
using Ocelot.Chain;
using Ocelot.Ipc.Lifestream;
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

    private static ZoneNavigator Navigator()
    {
        SouthHorn zone = new(StandIn.For<IObjectTable>());
        IPathfinder? pathfinder = null!;
        pathfinder = StandIn.For<IPathfinder>(p => p.Answers(
            "Pathfind",
            args =>
            {
                PathfinderConfig config = (PathfinderConfig)args[0]!;
                Vector3 from = config.From ?? Vector3.Zero;
                Vector3 to = config.To();
                return Task.FromResult(new Path([from, to], config, pathfinder));
            }));
        return new ZoneNavigator(
            StandIn.For<IZoneProvider>(z => z.Answers("GetZone", zone)),
            StandIn.For<IObjectTable>(),
            pathfinder,
            StandIn.For<IVNavmeshIpc>(),
            StandIn.For<ILifestreamIpc>(),
            StandIn.For<IChainManager>(),
            StandIn.For<IPathStepExecutor>(),
            new QuietLog<ZoneNavigator>());
    }
}
