using System.Numerics;
using BOCCHI.Common.Services.Paths;
using BOCCHI.Common.Data.CriticalEncounters;
using BOCCHI.Common.Data.Goals;
using BOCCHI.Automator.Data;
using BOCCHI.Automator.Services;
using BOCCHI.Automator.Services.Goals;
using BOCCHI.Automator.Services.InstanceRotation;
using BOCCHI.Automator.Services.Paths;
using BOCCHI.Automator.Services.PotTreasure;
using BOCCHI.Automator.StateMachine.Handlers;
using BOCCHI.Buff.Services;
using BOCCHI.Common.Config;
using BOCCHI.Common.Data.Fates;
using BOCCHI.Common.Data.MobFarmer;
using BOCCHI.Common.Data.Paths;
using BOCCHI.Common.Data.StateMemory;
using BOCCHI.Common.Data.SupportJobs;
using BOCCHI.Common.Data.Zones;
using BOCCHI.Common.Services;
using BOCCHI.Fates.Services;
using BOCCHI.MobFarmer.Data;
using BOCCHI.MobFarmer.Services;
using BOCCHI.Treasure.Services;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Fates;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using Ocelot.Chain;
using Ocelot.Extensions;
using Ocelot.Ipc.MappingTheRealm;
using Ocelot.Ipc.RotationSolverReborn;
using Ocelot.Ipc.VNavmesh;
using Ocelot.Rotation.Services;
using Ocelot.Services.Data;
using Ocelot.Services.Gate;
using Ocelot.Services.Logger;
using Ocelot.Services.Pathfinding;
using Ocelot.Services.PlayerState;
using Ocelot.Services.PluginStatus;
using Ocelot.Services.Translation;
using Ocelot.States;
using Ocelot.Windows;
using Xunit;

namespace BOCCHI.Tests;

public class GameBehaviourTests
{
    [Fact]
    public void AMobThatFollowsYouToAWaitingSpotOutranksWaiting()
    {
        bool inCombat = true;
        AutomatorMemory memory = new();
        InCombatHandler handler = CombatHandler(memory, () => inCombat);

        memory.TryAdd(new GoalMemory(StandIn.For<IGoal>(g => g.Answers("GoalType", new FateGoal(new FateId(2073))))));
        WaitingForPotFateHandler waiting = new(
            memory,
            StandIn.For<IObjectTable>(o => o.Answers("LocalPlayer", StandIn.For<IPlayerCharacter>())),
            StandIn.For<ICondition>(),
            StandIn.For<IPathfinder>(),
            null!,
            StandIn.For<IFateRepository>(),
            OccultCrescent(z => z.Answers("IsPotFate", true).Answers("GetPotFateData", new List<ActivityData> { new(2073, System.Numerics.Vector3.Zero) })),
            new MappingTheRealmTrips(null!, null!, null!, null!, null!, null!, null!, null!, null!),
            null!);
        Assert.Equal(StatePriority.VeryHigh, waiting.GetScore());
        memory.TryAdd<WaitingForPotFateMemory>();
        Assert.True(handler.GetScore() > waiting.GetScore());

        memory.Forget<WaitingForPotFateMemory>();
        Assert.True(handler.GetScore() > waiting.GetScore());

        inCombat = false;
        Assert.Equal(StatePriority.Never, handler.GetScore());

        inCombat = true;
        Assert.Equal(StatePriority.High, handler.GetScore());
    }

    [Fact]
    public void DisabledOutrunFightingDoesNotStartGenericSelfDefence()
    {
        AutomatorMemory memory = new();
        InCombatHandler handler = CombatHandler(
            memory,
            () => true,
            treasureConfig: new TreasureConfig { FightEnemiesYouCannotOutrun = false });

        Assert.Equal(StatePriority.Never, handler.GetScore());
    }

    [Fact]
    public void WaitingSpotDefenceStillRunsWithOutrunFightingDisabled()
    {
        AutomatorMemory memory = new();
        memory.TryAdd(new WaitingForCriticalEncounterMemory(new CriticalEncounterId(45)));
        InCombatHandler handler = CombatHandler(
            memory,
            () => true,
            treasureConfig: new TreasureConfig { FightEnemiesYouCannotOutrun = false });

        Assert.Equal(StatePriority.VeryHigh + 1, handler.GetScore());
    }

    [Fact]
    public void LeavingThePotRingWalksBackOnYourSide()
    {
        System.Numerics.Vector3 pot = new(100f, 0f, 100f);
        System.Numerics.Vector3 you = new(125f, 0f, 100f);
        for (int i = 0; i < 50; i++)
        {
            System.Numerics.Vector3 back = NavigationApproach.GetPotPrepositionPosition(pot, you);
            float fromPot = System.Numerics.Vector3.Distance(back, pot);
            Assert.InRange(fromPot, NavigationConstants.PotPrepositionMinRadius - 0.01f, NavigationConstants.PotPrepositionMaxRadius + 0.01f);
            Assert.True(System.Numerics.Vector3.Distance(back, you) < NavigationConstants.MountMinDistance);
        }
    }

    [Fact]
    public void BeingInsideAnotherCeDoesNotStopFightingBack()
    {
        AutomatorMemory memory = new();
        memory.TryAdd(new GoalMemory(StandIn.For<IGoal>(g => g.Answers("GoalType", new FateGoal(new FateId(1977))))));
        InCombatHandler handler = CombatHandler(memory, () => true, new CriticalEncounterId(45));

        Assert.Equal(StatePriority.High, handler.GetScore());

        memory.Forget<GoalMemory>();
        memory.TryAdd(new GoalMemory(StandIn.For<IGoal>(g => g.Answers("GoalType", new CriticalEncounterGoal(new CriticalEncounterId(45))))));
        Assert.Equal(StatePriority.Never, handler.GetScore());
    }

    [Fact]
    public void AFightHandedOverByTheTreasureHuntOutranksReturning()
    {
        AutomatorMemory memory = new();
        InCombatHandler handler = CombatHandler(memory, () => true);

        memory.TryAdd<TreasureHuntSelfDefenceMemory>();

        Assert.True(handler.GetScore() > StatePriority.VeryHigh);
    }

    [Fact]
    public void LeftoverFirstPotSpotsAreDroppedOnceAChestIsOpened()
    {
        PotChestFarmMemory farm = PotChestFarmMemory.CreateSmart(new FateId(2073));
        farm.Candidates.Enqueue(default!);

        farm.DropFirstPotCandidates();
        Assert.Single(farm.Candidates);

        farm.HasOpenedChest = true;
        farm.DropFirstPotCandidates();
        Assert.Empty(farm.Candidates);

        farm.OnRerollPool = true;
        farm.Candidates.Enqueue(default!);
        farm.DropFirstPotCandidates();
        Assert.Single(farm.Candidates);
    }

    [Fact]
    public void MobFarmerOnlyRunsTheRotationToTagAnEnemyUntilTheFight()
    {
        FarmerPhase phase = FarmerPhase.Gathering;
        RecordingCombat combat = new();
        MobFarmerService farmer = Farmer(combat, () => phase);
        farmer.Toggle();
        combat.Calls.Clear();

        farmer.Update();
        Assert.Empty(combat.Calls);

        farmer.RequestAiPull();
        farmer.Update();
        Assert.Equal(["enable", "tick"], combat.Calls);

        combat.Calls.Clear();
        farmer.Update();
        Assert.Equal(["disable"], combat.Calls);

        combat.Calls.Clear();
        phase = FarmerPhase.Fighting;
        farmer.Update();
        Assert.Equal(["tick"], combat.Calls);
    }

    [Fact]
    public void AQueuedReturnIsForgottenWhenAHuntTakesOver()
    {
        AutomatorMemory memory = new();
        memory.TryAdd(new ReturningStateMemory(TimeSpan.Zero));
        memory.TryAdd<WaitingForPotFateMemory>();

        IllegalModeActivityWork.ForgetLatchesForHunt(memory);

        Assert.False(memory.TryRemember<ReturningStateMemory>(out ReturningStateMemory _));
        Assert.False(memory.TryRemember<WaitingForPotFateMemory>(out WaitingForPotFateMemory _));
    }

    [Fact]
    public void RoutePlannedInCombatDoesNotTreatReturnAsAvailable()
    {
        int canCastChecks = 0;

        Assert.False(BOCCHI.Automator.Services.Paths.OccultReturnReadiness.CanPlanReturn(inCombat: true, () =>
        {
            canCastChecks++;
            return true;
        }));
        Assert.Equal(0, canCastChecks);
        Assert.True(BOCCHI.Automator.Services.Paths.OccultReturnReadiness.CanPlanReturn(inCombat: false, () => true));
        Assert.False(BOCCHI.Automator.Services.Paths.OccultReturnReadiness.CanPlanReturn(inCombat: false, () => false));
    }

    [Theory]
    [InlineData(0, 0, TriageStage.Raising)]
    [InlineData(4, 5, TriageStage.Waiting)]
    [InlineData(5, 5, TriageStage.Raising)]
    [InlineData(94, 5, TriageStage.Raising)]
    [InlineData(95, 5, TriageStage.TimedOut)]
    public void TriageWaitsForItsDelayAndTheDelayExtendsTheTimeout(int elapsedSeconds, int delaySeconds, TriageStage expected)
    {
        Assert.Equal(
            expected,
            TriageRules.Stage(TimeSpan.FromSeconds(elapsedSeconds), TimeSpan.FromSeconds(delaySeconds), TimeSpan.FromSeconds(90)));
    }

    private static readonly Vector3 Camp = new(820, 72, -690);

    [Fact]
    public void ReturnIsUsedForLongTripsWhenCampIsCloserToTheGoal()
    {
        Vector3 farFromCamp = new(-600, 70, -600);
        Vector3 goalNearCamp = new(500, 72, -500);

        Assert.True(PathCalculator.ShouldReturnFirst(farFromCamp, goalNearCamp, Camp, preferReturn: true));
        Assert.False(PathCalculator.ShouldReturnFirst(farFromCamp, goalNearCamp, Camp, preferReturn: false));
    }

    [Fact]
    public void ReturnIsNotUsedFromCampOrForShortTrips()
    {
        Vector3 goal = new(-589, 96, 333);

        Assert.False(PathCalculator.ShouldReturnFirst(new(825, 72, -692), goal, Camp, preferReturn: true));
        Assert.False(PathCalculator.ShouldReturnFirst(goal + new Vector3(30, 0, 0), goal, Camp, preferReturn: true));
    }

    [Fact]
    public void ReturnIsUsedForLongTripsAwayFromCampButNotForMidRangeWalks()
    {
        Vector3 from = new(-100, 70, 0);
        Vector3[] shards = [new(-650, 70, 350)];

        Assert.True(PathCalculator.ShouldReturnFirst(from, new(-700, 70, 400), Camp, preferReturn: true, shards));
        Assert.False(PathCalculator.ShouldReturnFirst(from, new(-700, 70, 400), Camp, preferReturn: true));
        Assert.False(PathCalculator.ShouldReturnFirst(from, from + new Vector3(150, 0, 0), Camp, preferReturn: true, shards));
    }

    [Fact]
    public void ReturnIsNotUsedWhenCampAndShardsAreNoCloserToTheGoal()
    {
        Vector3 northHornCamp = new(880, 260, 880);
        Vector3[] shards = [new(-13, 3, -40)];

        Assert.False(PathCalculator.ShouldReturnFirst(new(807, 61, -562), new(510, 17, -30), northHornCamp, preferReturn: true, shards));
    }

    [Fact]
    public async Task CriticalEncounterRouteEndsInsideItsRing()
    {
        Vector3 from = new(-300, 70, -300);
        Vector3 ce = new(100, 70, 100);
        PathCalculator calculator = new(
            null!, null!, null!, null!,
            new AutomatorConfig(),
            null!, null!, null!, null!,
            StandIn.For<IZoneNavigator>(navigator => navigator.Answers(
                "Plan",
                args => Task.FromResult(new List<PathStep>
                {
                    PathStep.Pathfind((Vector3)args[1]!, NavigationConstants.EventArrivalRadius),
                }))),
            new QuietLog<PathCalculator>());

        async Task<float> ToRingCentre(float standRadius) =>
            Assert.IsType<Pathfind>(Assert.Single(
                    await calculator.Plan(from, ce, Camp, preferReturn: false, ceCombatRadius: 30f, ceStandRadius: standRadius))
                .PathStepData).destination.Distance2D(ce);

        Assert.InRange(await ToRingCentre(0f), 30f * 0.25f - 0.01f, 30f * 0.4f + 0.01f);
        Assert.InRange(await ToRingCentre(8f), 8f * 0.25f - 0.01f, 8f * 0.4f + 0.01f);
    }

    [Fact]
    public void APotFateIsStillWantedWithDoFatesOffWhenAPotSettingIsOn()
    {
        AutomatorConfig settings = new() { ShouldDoFates = false, ShouldFarmPotChests = true, ShouldPrepositionToPots = false };
        FateScorer scorer = Scorer(settings, potFateId: 2073);

        Assert.True(scorer.Score(LiveFate(2073)).Value > 0f);
        Assert.Equal(0f, scorer.Score(LiveFate(2081)).Value);

        settings.ShouldFarmPotChests = false;
        Assert.Equal(0f, scorer.Score(LiveFate(2073)).Value);
    }

    private static InCombatHandler CombatHandler(AutomatorMemory memory, Func<bool> inCombat, CriticalEncounterId? insideCe = null, CriticalEncounter? startableCe = null, bool fillerHuntRunning = false, TreasureConfig? treasureConfig = null) =>
        new(
            StandIn.For<IObjectTable>(o => o.Answers("LocalPlayer", StandIn.For<IPlayerCharacter>())),
            StandIn.For<ICondition>(c => c.Answers("get_Item", args => args[0] is ConditionFlag.InCombat && inCombat())),
            StandIn.For<IFateContext>(),
            StandIn.For<ICriticalEncounterContext>(c => c.Answers("GetCriticalEncounterId", insideCe).Answers("IsInCriticalEncounter", insideCe != null)),
            StandIn.For<IPathfinder>(),
            memory,
            null!,
            treasureConfig ?? new TreasureConfig(),
            StandIn.For<IStartableCriticalEncounterFinder>(f => f.Answers("FindStartable", startableCe)),
            StandIn.For<ITreasureHunter>(h => h
                .Answers("get_ManagedByIllegalModeFiller", fillerHuntRunning)
                .Answers("get_Running", fillerHuntRunning)
                .Answers("get_Paused", false)),
            new QuietLog<InCombatHandler>());

    [Fact]
    public void OnlyAPotChestNearYourOwnRevealIsYours()
    {
        Vector3 reveal = new(0, 65, 670);

        Assert.True(PotTreasureIds.IsNearOwnReveal(new Vector3(17, 60, 675), reveal, 28f));
        Assert.False(PotTreasureIds.IsNearOwnReveal(new Vector3(60, 65, 670), reveal, 28f));
        Assert.False(PotTreasureIds.IsNearOwnReveal(new Vector3(0, 65, 670), null, 28f));
    }

    [Fact]
    public void TheTreasureHuntTriesToOutrunBeforeIllegalModeFights()
    {
        AutomatorMemory memory = new();

        Assert.Equal(StatePriority.Never, CombatHandler(memory, () => true, fillerHuntRunning: true).GetScore());

        memory.TryAdd<TreasureHuntSelfDefenceMemory>();
        Assert.NotEqual(StatePriority.Never, CombatHandler(memory, () => true, fillerHuntRunning: false).GetScore());
    }

    [Fact]
    public void LeavingAFateMidFightForACeIsNotHeldBackByTheFight()
    {
        AutomatorMemory memory = new();
        CriticalEncounter ce = (CriticalEncounter)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(CriticalEncounter));

        Assert.Equal(StatePriority.Never, CombatHandler(memory, () => true, startableCe: ce).GetScore());
        Assert.Equal(StatePriority.High, CombatHandler(memory, () => true).GetScore());
    }

    [Fact]
    public void AnAttackerOnTheWayToAFateIsOutrunBeforeItIsFought()
    {
        OutrunTimer outrun = new();
        DateTimeOffset start = DateTimeOffset.UtcNow;
        Assert.False(outrun.Update(true, start));
        Assert.True(outrun.Update(true, start + CombatRules.OutrunGrace));
        Assert.True(CombatRules.FightWhileTravelling(canFight: true, notOutrun: true, fightEnemiesYouCannotOutrun: true));
        Assert.False(CombatRules.FightWhileTravelling(canFight: true, notOutrun: true, fightEnemiesYouCannotOutrun: false));
        Assert.False(CombatRules.FightWhileTravelling(canFight: false, notOutrun: true, fightEnemiesYouCannotOutrun: true));
    }

    [Fact]
    public void TimeInsideAnotherFateDoesNotCountTowardsTheOutrunGrace()
    {
        OutrunTimer outrun = new();
        DateTimeOffset start = DateTimeOffset.UtcNow;
        Assert.False(outrun.Update(true, start));
        Assert.False(outrun.Update(false, start + TimeSpan.FromSeconds(9)));
        Assert.False(outrun.Update(true, start + CombatRules.OutrunGrace));
        Assert.True(outrun.Update(true, start + CombatRules.OutrunGrace * 2));
    }

    [Fact]
    public void MobFarmerSkipsSpotsSavedInTheOtherZone()
    {
        FarmSpot south = new() { Name = "south", Priority = 5, Territory = 1252 };
        FarmSpot north = new() { Name = "north", Priority = 1, Territory = 1346 };
        MobFarmerConfig config = new() { Spots = [south, north] };
        FarmerSpotSession session = new(
            config,
            StandIn.For<IPlayer>(),
            StandIn.For<IObjectTable>(),
            StandIn.For<IPartyList>(),
            StandIn.For<IClientState>(c => c.Answers("TerritoryType", 1346u)));

        session.Begin();

        Assert.Same(north, session.Current);
    }

    [Theory]
    [InlineData(true, 0f)]
    [InlineData(false, 100f)]
    public void MobFarmerFollowsYouOnlyWhenItMayLeaveTheSpot(bool stay, float expectedX)
    {
        System.Numerics.Vector3 at = System.Numerics.Vector3.Zero;
        FarmerSpotSession session = new(
            new MobFarmerConfig { StayAtFarmSpot = stay },
            StandIn.For<IPlayer>(p => p.Answers("Position", _ => at)),
            StandIn.For<IObjectTable>(),
            StandIn.For<IPartyList>(),
            StandIn.For<IClientState>());
        session.Begin();

        at = new(100f, 0f, 0f);
        session.FollowPlayer();

        Assert.Equal(expectedX, session.Origin.X);
    }

    [Fact]
    public void RevivalDiscardsTheOldRouteButKeepsTheGoal()
    {
        AutomatorMemory memory = new();
        bool dead = true;
        ICondition conditions = StandIn.For<ICondition>(c => c.Answers(
            "get_Item",
            args => dead && (ConditionFlag)args[0]! == ConditionFlag.Unconscious));
        IPlayer player = StandIn.For<IPlayer>(p => p.Answers("Conditions", conditions));
        IGoal goal = StandIn.For<IGoal>(g => g.Answers("GoalType", new FateGoal(new FateId(1968))));
        IPathCalculator calculator = StandIn.For<IPathCalculator>(c => c.Answers(
            "Calculate",
            Task.FromResult(PathCalculationResult.NoTravelNeeded())));
        memory.TryAdd(new GoalMemory(goal));
        memory.TryAdd(new GoalPathStepMemory(goal, calculator));
        DeadHandler handler = new(
            player,
            memory,
            StandIn.For<IPathfinder>(),
            StandIn.For<IChainManager>(),
            RotationController(memory));

        handler.Enter();
        memory.TryAdd(new GoalPathStepMemory(goal, calculator));
        dead = false;
        handler.Exit(AutomatorState.Pathfinding);

        Assert.False(memory.TryRemember<GoalPathStepMemory>(out _));
        Assert.True(memory.TryRemember<GoalMemory>(out _));
    }

    [Fact]
    public void StartingInsideAnOngoingCeAdoptsItInsteadOfChoosingAnotherActivity()
    {
        AutomatorMemory memory = new();
        Vector3 position = new(1f, 44f, 1f);
        CriticalEncounter encounter = (CriticalEncounter)System.Runtime.CompilerServices.RuntimeHelpers
            .GetUninitializedObject(typeof(CriticalEncounter));
        typeof(CriticalEncounter).GetField(nameof(CriticalEncounter.Id))!
            .SetValue(encounter, new CriticalEncounterId(39));
        typeof(CriticalEncounter).GetProperty(nameof(CriticalEncounter.State))!
            .SetValue(encounter, DynamicEventState.Battle);
        typeof(CriticalEncounter).GetProperty(nameof(CriticalEncounter.Radius))!
            .SetValue(encounter, 34f);
        typeof(CriticalEncounter).GetProperty(nameof(CriticalEncounter.RegistrationCenter))!
            .SetValue(encounter, Vector3.Zero);
        typeof(CriticalEncounter).GetProperty(nameof(CriticalEncounter.AreaShape))!
            .SetValue(encounter, ActivityAreaShape.Circle);
        ICriticalEncounterContext context = StandIn.For<ICriticalEncounterContext>();
        ICriticalEncounterRepository repository = StandIn.For<ICriticalEncounterRepository>(r =>
            r.Answers("SnapshotWithoutForkedTower", new List<CriticalEncounter> { encounter }));
        IGoal goal = StandIn.For<IGoal>(g => g.Answers("GoalType", new CriticalEncounterGoal(new CriticalEncounterId(39))));
        IObjectTable objects = StandIn.For<IObjectTable>(o => o.Answers(
            "LocalPlayer",
            StandIn.For<IPlayerCharacter>(p => p.Answers("Position", position))));
        ChoosingActivityHandler chooser = new(
            memory,
            StandIn.For<IAutomatorContext>(),
            StandIn.For<IFateRepository>(),
            StandIn.For<IGoalFactory>(f => f.Answers("CriticalEncounter", goal)),
            StandIn.For<IBuffProvider>(b => b.Answers("ShouldRefreshAny", true)),
            new BuffConfig { ShouldAutomateBuffs = true },
            new AutomatorConfig { ShouldDoCriticalEncounters = true },
            new FatesConfig(),
            new PotsConfig(),
            StandIn.For<IFateScorer>(),
            StandIn.For<IPotCycleTracker>(),
            OccultCrescent(),
            StandIn.For<IFieldNoteTracker>(),
            StandIn.For<IStartableCriticalEncounterFinder>(),
            context,
            repository,
            new CriticalEncountersConfig(),
            objects,
            StandIn.For<IForkedTowerRegistration>(),
            new InstanceRotationRequest(),
            new QuietLog<ChoosingActivityHandler>());

        memory.TryAdd(new PendingPotChestFarmMemory(new FateId(2072)));
        Assert.Equal(StatePriority.Never, chooser.GetScore());
        memory.Forget<PendingPotChestFarmMemory>();

        Assert.Equal(StatePriority.Low, chooser.GetScore());
        chooser.Handle();

        Assert.True(memory.TryRemember(out GoalMemory chosen));
        Assert.Equal(new CriticalEncounterGoal(new CriticalEncounterId(39)), chosen.Goal.GoalType);
        Assert.True(memory.TryRemember(out CommittedCriticalEncounterMemory committed));
        Assert.True(committed.IsFor(new CriticalEncounterId(39)));
        InCriticalEncounterHandler combat = new(
            memory,
            context,
            repository,
            objects,
            StandIn.For<ICondition>(),
            StandIn.For<IPathfinder>(),
            new MappingTheRealmTrips(null!, null!, null!, null!, null!, null!, null!, null!, null!),
            RotationController(memory),
            StandIn.For<IPlayer>(),
            new AutomatorConfig(),
            new QuietLog<InCriticalEncounterHandler>());
        Assert.Equal(StatePriority.VeryHigh, combat.GetScore());
    }

    [Fact]
    public void ReturnBecomingAvailableDropsTheStaleRouteOnce()
    {
        AutomatorMemory memory = new();
        memory.TryAdd(new GoalPathStepMemory(
            StandIn.For<IGoal>(),
            StandIn.For<IPathCalculator>(c => c.Answers(
                "Calculate",
                Task.FromResult(PathCalculationResult.Planned([PathStep.Pathfind(Vector3.One, 5f)])))),
            canReturnWhenPlanned: false));
        PathfindingHandler handler = Pathfinding(memory, returnAvailable: true);

        handler.Handle();

        Assert.False(memory.TryRemember<GoalPathStepMemory>(out _));
    }

    [Fact]
    public void ReturnBeingAvailableAtPlanningDoesNotForceAnotherPlan()
    {
        AutomatorMemory memory = new();
        memory.TryAdd(new GoalPathStepMemory(
            StandIn.For<IGoal>(),
            StandIn.For<IPathCalculator>(c => c.Answers(
                "Calculate",
                Task.FromResult(PathCalculationResult.Planned([PathStep.Pathfind(Vector3.One, 5f)])))),
            canReturnWhenPlanned: true));
        PathfindingHandler handler = Pathfinding(memory, returnAvailable: true);

        handler.Handle();

        Assert.True(memory.TryRemember<GoalPathStepMemory>(out _));
    }

    [Fact]
    public void UnsafeWeatherDoesNotSuppressReturningForever()
    {
        AutomatorMemory memory = new();
        memory.TryAdd(new IdleStateMemory(TimeSpan.Zero));

        Assert.Equal(StatePriority.VeryLow, Returning(memory, waitingForSafeWindow: true).GetScore());
        Assert.Equal(StatePriority.Never, Returning(memory, waitingForSafeWindow: false).GetScore());
    }

    [Fact]
    public void PotChestBuffWaitOutranksAQueuedReturn()
    {
        AutomatorMemory memory = new();
        memory.TryAdd(new ReturningStateMemory(TimeSpan.Zero));
        memory.TryAdd(new PendingPotChestFarmMemory(new FateId(2072)));

        Assert.Equal(StatePriority.Never, Returning(memory, waitingForSafeWindow: true).GetScore());
    }

    [Fact]
    public void SupersededFateDoesNotLatchSurveyAndLeavingReturningClearsItsLatch()
    {
        AutomatorMemory memory = new();
        IGoal fateGoal = new Goal { GoalType = new FateGoal(new FateId(2076)) };
        IGoal ceGoal = new Goal { GoalType = new CriticalEncounterGoal(new CriticalEncounterId(51)) };
        memory.TryAdd(new GoalMemory(fateGoal));
        memory.TryAdd(new ReturningStateMemory(TimeSpan.FromSeconds(3)));
        memory.TryAdd(new AutomaticTreasureSurveyMemory { PendingSurvey = true });

        ReturningHandler returning = Returning(memory, waitingForSafeWindow: false);
        Assert.Equal(StatePriority.VeryHigh, returning.GetScore());

        returning.Exit(AutomatorState.Pathfinding);
        Assert.False(memory.TryRemember<ReturningStateMemory>(out _));

        memory.TryAdd(new ReturningStateMemory(TimeSpan.Zero));
        GoalLifecycle.End(memory, GoalEndReason.Superseded);
        Assert.False(GoalLifecycle.ConsumeCompletedGoal(memory));
        Assert.False(memory.TryRemember<GoalMemory>(out _));
        Assert.False(memory.TryRemember<ReturningStateMemory>(out _));

        memory.TryAdd(new GoalMemory(ceGoal));
        Assert.Equal(StatePriority.Never, returning.GetScore());
    }

    [Fact]
    public void EnteringReturningDropsStaleRouteAndTeleportDelay()
    {
        AutomatorMemory memory = new();
        IGoal goal = new Goal { GoalType = new FateGoal(new FateId(2076)) };
        IPathCalculator calculator = StandIn.For<IPathCalculator>(c => c.Answers(
            "Calculate",
            Task.FromResult(PathCalculationResult.Planned([PathStep.Pathfind(Vector3.One, 5f)]))));
        memory.TryAdd(new GoalPathStepMemory(goal, calculator, canReturnWhenPlanned: true));
        memory.TryAdd(new BaseTeleportDelayMemory(TimeSpan.FromSeconds(5)));

        PathfindingHandler pathfinding = Pathfinding(memory, returnAvailable: true);
        pathfinding.Exit(AutomatorState.Returning);

        Assert.False(memory.TryRemember<GoalPathStepMemory>(out _));
        Assert.False(memory.TryRemember<BaseTeleportDelayMemory>(out _));
    }

    [Fact]
    public void StaleReturnLatchOutsideCastDoesNotBlockPathStepExecution()
    {
        AutomatorMemory memory = new();
        IGoal goal = new Goal { GoalType = new CriticalEncounterGoal(new CriticalEncounterId(52)) };
        IPathCalculator calculator = StandIn.For<IPathCalculator>(c => c.Answers(
            "Calculate",
            Task.FromResult(PathCalculationResult.Planned([PathStep.Pathfind(Vector3.One, 5f)]))));
        memory.TryAdd(new GoalMemory(goal));
        memory.TryAdd(new GoalPathStepMemory(goal, calculator, canReturnWhenPlanned: true));
        memory.TryAdd(new ReturningStateMemory(TimeSpan.Zero));

        int executions = 0;
        IPathStepExecutor executor = StandIn.For<IPathStepExecutor>(e => e.Answers(
            "Execute",
            _ =>
            {
                executions++;
                return Task.FromResult(ChainResult.Success());
            }));
        PathfindingHandler pathfinding = Pathfinding(memory, returnAvailable: true, executor);

        pathfinding.Handle();

        Assert.Equal(1, executions);
        Assert.False(memory.TryRemember<ReturningStateMemory>(out _));
    }

    [Fact]
    public void RouteForAnotherGoalIsDroppedBeforeExecution()
    {
        AutomatorMemory memory = new();
        IGoal oldGoal = new Goal { GoalType = new FateGoal(new FateId(2076)) };
        IGoal newGoal = new Goal { GoalType = new CriticalEncounterGoal(new CriticalEncounterId(52)) };
        IPathCalculator calculator = StandIn.For<IPathCalculator>(c => c.Answers(
            "Calculate",
            Task.FromResult(PathCalculationResult.Planned([PathStep.Pathfind(Vector3.One, 5f)]))));
        memory.TryAdd(new GoalPathStepMemory(oldGoal, calculator, canReturnWhenPlanned: true));
        memory.TryAdd(new GoalMemory(newGoal));

        int executions = 0;
        IPathStepExecutor executor = StandIn.For<IPathStepExecutor>(e => e.Answers(
            "Execute",
            _ =>
            {
                executions++;
                return Task.FromResult(ChainResult.Success());
            }));
        PathfindingHandler pathfinding = Pathfinding(memory, returnAvailable: true, executor);

        pathfinding.Handle();

        Assert.Equal(0, executions);
        Assert.False(memory.TryRemember<GoalPathStepMemory>(out _));
        Assert.True(memory.TryRemember<GoalMemory>(out _));
    }

    [Fact]
    public void GoalValidatorSeparatesInterruptedFateFromCompletedFate()
    {
        AutomatorMemory memory = new();
        Fate liveFate = LiveFate(2076);
        CriticalEncounter ce = (CriticalEncounter)System.Runtime.CompilerServices.RuntimeHelpers
            .GetUninitializedObject(typeof(CriticalEncounter));
        typeof(CriticalEncounter).GetField(nameof(CriticalEncounter.Id))!
            .SetValue(ce, new CriticalEncounterId(51));
        typeof(CriticalEncounter).GetField(nameof(CriticalEncounter.Name))!
            .SetValue(ce, "Test CE");
        typeof(CriticalEncounter).GetProperty(nameof(CriticalEncounter.State))!
            .SetValue(ce, DynamicEventState.Warmup);
        typeof(CriticalEncounter).GetProperty(nameof(CriticalEncounter.StartTimestamp))!
            .SetValue(ce, (int)DateTimeOffset.UtcNow.AddSeconds(30).ToUnixTimeSeconds());

        IFateRepository fates = StandIn.For<IFateRepository>(f => f
            .Answers("HasFate", args => (FateId)args[0]! == new FateId(2076))
            .Answers("Snapshot", new List<Fate> { liveFate }));
        IGoalValidator validator = new GoalValidator(
            StandIn.For<ICriticalEncounterRepository>(r => r.Answers("SnapshotWithoutForkedTower", new List<CriticalEncounter> { ce })),
            StandIn.For<ICriticalEncounterContext>(),
            fates,
            StandIn.For<IFateContext>(f => f.Answers("GetFateId", new FateId(2076))),
            OccultCrescent(),
            new AutomatorConfig
            {
                ShouldDoFates = true,
                ShouldDoCriticalEncounters = true,
                LeaveEngagedFateForCriticalEncounter = true,
                CriticalEncounterDepartureLeadSeconds = 90,
            },
            new FatesConfig(),
            new PotsConfig(),
            new CriticalEncountersConfig(),
            StandIn.For<IPotCycleTracker>(p => p.Answers("Snapshot", new PotCycleSnapshot())),
            StandIn.For<IAutomatorContext>(),
            memory,
            StandIn.For<IFieldNoteTracker>(),
            StandIn.For<IStartableCriticalEncounterFinder>(s => s.Answers("FindStartable", ce)),
            StandIn.For<IForkedTowerRegistration>(),
            StandIn.For<ICondition>(),
            StandIn.For<IObjectTable>(),
            new QuietLog<GoalValidator>());

        IGoal fateGoal = new Goal { GoalType = new FateGoal(new FateId(2076)) };
        memory.TryAdd(new GoalMemory(fateGoal));
        memory.TryAdd(new GoalPathStepMemory(
            fateGoal,
            StandIn.For<IPathCalculator>(c => c.Answers("Calculate", Task.FromResult(PathCalculationResult.NoTravelNeeded())))));

        GoalValidationResult interrupted = validator.Validate(fateGoal);
        Assert.False(interrupted.IsValid);
        Assert.Equal(GoalEndReason.Superseded, interrupted.EndReason);

        GoalLifecycle.End(memory, interrupted.EndReason);
        Assert.False(memory.TryRemember<GoalPathStepMemory>(out _));
        Assert.False(GoalLifecycle.ConsumeCompletedGoal(memory));

        ((StandIn)(object)fates).Answers("HasFate", false);
        memory.TryAdd(new CommittedFateMemory(new FateId(2076)));
        GoalValidationResult finished = validator.Validate(fateGoal);
        Assert.False(finished.IsValid);
        Assert.Equal(GoalEndReason.Completed, finished.EndReason);

        memory.TryAdd(new GoalMemory(fateGoal));
        GoalLifecycle.End(memory, finished.EndReason);
        Assert.True(GoalLifecycle.ConsumeCompletedGoal(memory));
    }

    [Fact]
    public void TreasureSightCooldownThresholdSkipsOnlyAboveFiveSeconds()
    {
        Assert.False(CastingTreasureSightHandler.ShouldSkipForCooldown(0f));
        Assert.False(CastingTreasureSightHandler.ShouldSkipForCooldown(5f));
        Assert.True(CastingTreasureSightHandler.ShouldSkipForCooldown(5.1f));
        Assert.True(CastingTreasureSightHandler.ShouldSkipForCooldown(12f));
    }

    [Fact]
    public void TreasureSightSkipClearsSurveyAndPreservesJobRestoreWithBackoff()
    {
        AutomatorMemory memory = new();
        memory.TryAdd(new CastingTreasureSightMemory());
        memory.TryAdd(new TreasureSightSupportJobMemory(SupportJobId.PhantomNinja));
        memory.TryAdd(new AutomaticTreasureSurveyMemory
        {
            PendingSurvey = true,
            WaitingForSurveyResult = true,
            SurveyWaitDeadlineUtc = DateTime.UtcNow.AddSeconds(5),
        });
        CastingTreasureSightHandler handler = new(
            StandIn.For<ICondition>(),
            OccultCrescent(),
            StandIn.For<ISupportJobFactory>(),
            StandIn.For<ISupportJobChanger>(),
            memory,
            StandIn.For<IAutomator>(),
            StandIn.For<ITreasureHunter>(),
            new AutomatorConfig(),
            StandIn.For<ITreasureTracker>(),
            new InstanceRotationRequest(),
            new QuietLog<CastingTreasureSightHandler>());

        handler.SkipCurrentSight("recast cooldown", 12f);

        Assert.False(memory.TryRemember<CastingTreasureSightMemory>(out _));
        Assert.True(memory.TryRemember<TreasureSightSupportJobMemory>(out _));
        Assert.True(memory.TryRemember<AutomaticTreasureSurveyMemory>(out AutomaticTreasureSurveyMemory survey));
        Assert.False(survey.PendingSurvey);
        Assert.False(survey.WaitingForSurveyResult);
        Assert.False(survey.IsBusy);
        Assert.True(survey.IsRetryBlocked(DateTime.UtcNow.AddSeconds(19)));
        Assert.False(survey.IsRetryBlocked(DateTime.UtcNow.AddSeconds(21)));
    }

    [Fact]
    public void FillerSuppressesNewSurveyLatchDuringRetryBackoff()
    {
        AutomatorMemory memory = new();
        AutomaticTreasureSurveyMemory survey = new()
        {
            PendingSurvey = true,
            RetryAfterUtc = DateTime.UtcNow.AddSeconds(30),
        };
        IZone zone = StandIn.For<IZone>(z => z.Answers("IsOccultCrescentZone", true));
        IllegalModeTreasureFillerService filler = new(
            StandIn.For<IAutomator>(),
            StandIn.For<IAutomatorContext>(),
            memory,
            StandIn.For<ITreasureHunter>(),
            StandIn.For<ITreasureTracker>(),
            StandIn.For<ISupportJobFactory>(),
            StandIn.For<IZoneProvider>(z => z.Answers("GetZone", zone)),
            StandIn.For<IPotCycleTracker>(),
            StandIn.For<IFateRepository>(),
            StandIn.For<IIllegalModeStartableActivityProbe>(),
            StandIn.For<ICondition>(),
            StandIn.For<IObjectTable>(),
            new AutomatorConfig(),
            new InstanceRotationRequest(),
            new FatesConfig(),
            new PotsConfig(),
            new TreasureConfig(),
            new QuietLog<IllegalModeTreasureFillerService>());

        typeof(IllegalModeTreasureFillerService)
            .GetMethod("LatchPostActivityHunt", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(filler, [survey, "activity completed"]);

        Assert.False(survey.PendingSurvey);
    }

    private static PathfindingHandler Pathfinding(AutomatorMemory memory, bool returnAvailable, IPathStepExecutor? executor = null) =>
        new(
            memory,
            executor ?? StandIn.For<IPathStepExecutor>(e => e.Answers("Execute", Task.FromResult(ChainResult.Success()))),
            StandIn.For<IChainManager>(),
            StandIn.For<IObjectTable>(o => o.Answers("LocalPlayer", StandIn.For<IPlayerCharacter>())),
            StandIn.For<IPathfinder>(),
            StandIn.For<ITargetManager>(),
            OccultCrescent(),
            new AutomatorConfig(),
            StandIn.For<IMappingTheRealmIpc>(),
            StandIn.For<IReturnReadiness>(r => r.Answers("CanCastSoon", returnAvailable)),
            new UIConfig(),
            StandIn.For<ICondition>(),
            StandIn.For<IChatGui>(),
            StandIn.For<ITranslator<MainWindow>>(),
            RotationController(memory),
            new QuietLog<PathfindingHandler>());

    private static ReturningHandler Returning(AutomatorMemory memory, bool waitingForSafeWindow) =>
        new(
            memory,
            StandIn.For<IAutomatorContext>(a => a.Answers("get_Enabled", true)),
            OccultCrescent(z => z.Answers("IsInBasecamp", false)),
            StandIn.For<ICondition>(),
            StandIn.For<IAddonLifecycle>(),
            StandIn.For<IFateRepository>(f => f.Answers("Snapshot", new List<Fate>())),
            StandIn.For<ICriticalEncounterRepository>(r => r.Answers("SnapshotWithoutForkedTower", new List<CriticalEncounter>())),
            StandIn.For<IPlayer>(),
            StandIn.For<IGateService>(),
            RotationController(memory),
            StandIn.For<ITreasureHunter>(h => h
                .Answers("get_ManagedByIllegalModeFiller", true)
                .Answers("get_Running", true)
                .Answers("get_Paused", false)
                .Answers("get_WaitingForSafeWindow", waitingForSafeWindow)),
            StandIn.For<IPathfinder>(),
            StandIn.For<IVNavmeshIpc>(),
            StandIn.For<IObjectTable>(o => o.Answers("LocalPlayer", StandIn.For<IPlayerCharacter>())),
            new AutomatorConfig(),
            new QuietLog<ReturningHandler>());

    private static AutoRotationController RotationController(AutomatorMemory memory) =>
        new(
            StandIn.For<ICombatRotationSession>(),
            new AutomatorConfig(),
            new UIConfig(),
            StandIn.For<IPlayer>(),
            StandIn.For<IChatGui>(),
            StandIn.For<ICriticalEncounterContext>(),
            StandIn.For<IFateContext>(),
            StandIn.For<IPluginStatus>(),
            StandIn.For<IRotationSolverRebornIpc>(),
            StandIn.For<ISupportJobFactory>(),
            memory,
            new QuietLog<AutoRotationController>(),
            StandIn.For<ITranslator<AutoRotationController>>());

    private static MobFarmerService Farmer(RecordingCombat combat, Func<FarmerPhase> phase)
    {
        IStateMachine<FarmerPhase> machine = StandIn.For<IStateMachine<FarmerPhase>>(m => m.Answers("State", _ => phase()));
        IPlayer player = StandIn.For<IPlayer>();
        return new MobFarmerService(
            StandIn.For<IMobScanner>(),
            () => machine,
            StandIn.For<IPathfinder>(),
            player,
            OccultCrescent(),
            StandIn.For<IChatGui>(),
            StandIn.For<ICondition>(),
            new UIConfig(),
            StandIn.For<ITranslator<MainWindow>>(),
            StandIn.For<IAutomationModeGuard>(),
            combat,
            new FarmerSpotSession(new MobFarmerConfig(), player, StandIn.For<IObjectTable>(), StandIn.For<IPartyList>(), StandIn.For<IClientState>()),
            new QuietLog<MobFarmerService>());
    }

    private static FateScorer Scorer(AutomatorConfig settings, uint potFateId) =>
        new(
            settings,
            new FatesConfig { MaxFateProgressPercent = 75 },
            new PotsConfig(),
            OccultCrescent(zone => zone.Answers("IsPotFate", args => Convert.ToUInt32(args[0]) == potFateId)),
            StandIn.For<IObjectTable>(o => o.Answers("LocalPlayer", StandIn.For<IPlayerCharacter>())));

    private static IZoneProvider OccultCrescent(Action<StandIn>? zoneSetup = null)
    {
        IZone zone = StandIn.For<IZone>(z =>
        {
            z.Answers("IsOccultCrescentZone", true);
            zoneSetup?.Invoke(z);
        });
        return StandIn.For<IZoneProvider>(p => p.Answers("GetZone", zone));
    }

    private static Fate LiveFate(ushort id) =>
        new(
            new FateId(id),
            StandIn.For<IFate>(f => f
                .Answers("FateId", id)
                .Answers("Name", new SeString())
                .Answers("Progress", (byte)10)
                .Answers("TimeRemaining", 600L)));

    private sealed class RecordingCombat : IFarmerCombatController
    {
        public List<string> Calls { get; } = [];

        public bool IsActive => true;

        public void Prepare() => Calls.Add("prepare");

        public bool RetryPrepare() => false;

        public void EnableFighting() => Calls.Add("enable");

        public void Disable() => Calls.Add("disable");

        public void Tick() => Calls.Add("tick");

        public void Teardown() => Calls.Add("teardown");
    }
}
