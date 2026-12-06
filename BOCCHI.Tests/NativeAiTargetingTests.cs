using System.Numerics;
using BOCCHI.Automator.Services;
using BOCCHI.Automator.Services.Paths;
using BOCCHI.Common.Config;
using BOCCHI.Common.Data.CriticalEncounters;
using BOCCHI.Common.Data.Zones;
using BOCCHI.Common.Services.Logging;
using BOCCHI.CriticalEncounters.Services;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using Ocelot.Rotation.Services;
using Xunit;

namespace BOCCHI.Tests;

public class NativeAiTargetingTests
{
    [Theory]
    [InlineData(100f, 140f, false)]
    [InlineData(200f, 100f, true)]
    [InlineData(float.PositiveInfinity, 100f, true)]
    [InlineData(100f, float.PositiveInfinity, false)]
    [InlineData(float.PositiveInfinity, float.PositiveInfinity, false)]
    [InlineData(100f, 100f, false)]
    public void ReturnIsChosenOnlyWhenItsActualRouteCostsLess(float directCost, float returnCost, bool expected)
    {
        Assert.Equal(expected, RouteCostDecision.PreferReturn(directCost, returnCost));
    }

    [Fact]
    public void CeTargetsUseTheArenaInsteadOfTheEventHandlerEntryId()
    {
        CriticalEncounter encounter = new(new(37), new DynamicEvent { State = DynamicEventState.Battle }, 40, Vector3.Zero);
        encounter.ApplyCombatGeometry(40, ActivityAreaShape.Circle);
        IBattleNpc boss = Npc(Vector3.Zero, true);
        IBattleNpc outside = Npc(new Vector3(100f, 0f, 0f), true);
        IBattleNpc untargetable = Npc(new Vector3(5f, 0f, 0f), false);
        Assert.True(CriticalEncounterContext.IsEligibleTarget(encounter, boss));
        Assert.False(CriticalEncounterContext.IsEligibleTarget(encounter, outside));
        Assert.False(CriticalEncounterContext.IsEligibleTarget(encounter, untargetable));
    }

    [Fact]
    public void CombatActivityIsReenabledWhenTheSessionLostIt()
    {
        FakeCombatRotationSession session = new();
        AutoRotationController controller = new(
            session,
            new AutomatorConfig { CombatAutorotation = CombatAutorotation.RotationSolverRebornBmrNative },
            new UIConfig(),
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            new AutomatorMemory(),
            new QuietLog<AutoRotationController>());

        controller.EnableForFate();
        controller.EnableForFate();
        Assert.Equal(1, session.EnableCount);

        session.CurrentActivity = null;
        controller.EnableForFate();
        Assert.Equal(2, session.EnableCount);
    }

    private static IBattleNpc Npc(Vector3 position, bool targetable) =>
        StandIn.For<IBattleNpc>(npc => npc
            .Answers("IsDead", false)
            .Answers("IsTargetable", targetable)
            .Answers("SubKind", (byte)BattleNpcSubKind.Combatant)
            .Answers("Position", position));

    private sealed class FakeCombatRotationSession : ICombatRotationSession
    {
        public CombatRotationRecipe ActiveRecipe { get; } = new(JobRotationBackendKind.RotationSolverReborn, CombatAiKind.BmrNative, true);

        public CombatActivity? CurrentActivity { get; set; }

        public int EnableCount { get; private set; }

        public int Generation => 1;

        public bool OverwriteBossModPresets { get; set; }

        public bool BossModPresetsAvailable => true;

        public BossModMovementSettings MovementSettings { get; set; } = BossModMovementSettings.Default;

        public void Prepare(CombatRotationRecipe recipe)
        {
        }

        public void Enable(CombatActivity activity)
        {
            CurrentActivity = activity;
            EnableCount++;
        }

        public void Disable() => CurrentActivity = null;

        public void Tick(uint? contentJobId = null)
        {
        }

        public void ClearJobAppliedCache()
        {
        }

        public void Teardown() => CurrentActivity = null;

        public bool TryForceRecreateBossModPresets(BossModPresetKind kind) => true;
    }
}
