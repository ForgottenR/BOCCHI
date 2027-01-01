using BOCCHI.Automator.Services;
using BOCCHI.Automator.Services.Paths;
using BOCCHI.Common.Data.Fates;
using BOCCHI.Common.Data.Paths;
using BOCCHI.Common.Data.Zones;
using BOCCHI.Common.Data.Zones.Implementations.SouthHorn;
using BOCCHI.Common.Services;
using BOCCHI.Common.Services.Paths;
using Dalamud.Game.ClientState.Fates;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;
using Ocelot.Chain;
using Ocelot.Chain.Thread;
using Ocelot.Ipc.VNavmesh;
using Ocelot.Services.Pathfinding;
using System.Numerics;
using Xunit;

namespace BOCCHI.Tests;

public class FateCombatApproachTests
{
    private static readonly FateId Id = new(2075);

    [Theory]
    [InlineData(10f, 30f, false, "approach-target")]
    [InlineData(100f, 12f, true, "engage")]
    [InlineData(3f, 30f, false, "approach-target")]
    public void HandoffUsesTheActualTargetRatherThanOnlyTheFateCenter(
        float center,
        float targetGap,
        bool expectedHandoff,
        string expectedDecision)
    {
        FateCombatApproach approach = Evaluate(center, targetGap, hitbox: 3f);

        Assert.Equal(expectedHandoff, approach.ShouldHandoff);
        Assert.Equal(expectedDecision, approach.Decision);
        Assert.Equal(targetGap, approach.NearestTargetGap, 3);
    }

    [Fact]
    public void MissingTargetsOnlyHandoffAtTheAuthoredArrivalRadius()
    {
        Assert.True(Evaluate(NavigationConstants.EventArrivalRadius, targetGap: null).ShouldHandoff);
        Assert.False(Evaluate(NavigationConstants.EventArrivalRadius + 0.1f, targetGap: null).ShouldHandoff);
    }

    [Fact]
    public void NonTargetableEnemiesDoNotCountAsACombatTarget()
    {
        FateCombatApproach approach = Evaluate(4f, 2f, targetable: false);

        Assert.False(approach.HasTarget);
        Assert.True(approach.ShouldHandoff);
        Assert.Equal(4f, approach.ApproachPosition?.X);
    }

    [Fact]
    public void InitialAndRetryArrivalThresholdsStaySeparate()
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
            new BOCCHI.Common.Config.AutomatorConfig(),
            StandIn.For<IManualMovementDetector>(),
            StandIn.For<IMainThread>(),
            new QuietLog<PathStepExecutor>());
        Pathfind travel = new(Vector3.Zero, NavigationConstants.EventArrivalRadius)
        {
            RetryRange = NavigationConstants.FateRetryArrivalRadius,
        };

        PathfinderConfig config = executor.BuildPathfindConfig(travel, null);

        Assert.Equal(NavigationConstants.EventArrivalRadius, config.DistanceThreshold);
        Assert.Equal(NavigationConstants.FateRetryArrivalRadius, config.RetryDistanceThreshold);
    }

    private static FateCombatApproach Evaluate(float center, float? targetGap, float hitbox = 0f, bool targetable = true)
    {
        Vector3 playerPosition = Vector3.Zero;
        List<IBattleNpc> targets = targetGap is { } gap
            ? [Npc(gap + hitbox, hitbox, targetable)]
            : [];
        IFateContext context = StandIn.For<IFateContext>(c => c.Answers("GetTargetsFor", targets));
        Fate live = new(
            Id,
            StandIn.For<IFate>(f => f
                .Answers("FateId", Id.Value)
                .Answers("Name", new SeString())
                .Answers("Position", new Vector3(center, 0f, 0f))));
        IFateRepository repository = StandIn.For<IFateRepository>(r => r.Answers("Snapshot", new List<Fate> { live }));
        IGameObject player = StandIn.For<IGameObject>(p => p.Answers("Position", playerPosition));
        return FateCombatApproach.Evaluate(context, repository, player, Id);
    }

    private static IBattleNpc Npc(float x, float hitbox, bool targetable) =>
        StandIn.For<IBattleNpc>(n => n
            .Answers("Position", new Vector3(x, 0f, 0f))
            .Answers("HitboxRadius", hitbox)
            .Answers("IsTargetable", targetable)
            .Answers("IsDead", false)
            .Answers("BaseId", 14726u));
}
