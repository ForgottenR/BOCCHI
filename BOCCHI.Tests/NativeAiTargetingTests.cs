using System.Numerics;
using BOCCHI.Automator.Services;
using BOCCHI.Common.Config;
using BOCCHI.Common.Data.CriticalEncounters;
using BOCCHI.Common.Data.Zones;
using BOCCHI.Common.Services.Logging;
using BOCCHI.CriticalEncounters.Services;
using BOCCHI.Services;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using Ocelot.Rotation.Services;
using Ocelot.Services.Translation;
using Xunit;

namespace BOCCHI.Tests;

public class NativeAiTargetingTests
{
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
            new QuietLog<AutoRotationController>(),
            StandIn.For<ITranslator<AutoRotationController>>());

        controller.EnableForFate();
        controller.EnableForFate();
        Assert.Equal(1, session.EnableCount);

        session.CurrentActivity = null;
        controller.EnableForFate();
        Assert.Equal(2, session.EnableCount);
    }

    [Fact]
    public void DangerousEnemyPriorityUsesBaseIds()
    {
        NativeTargetCandidate[] candidates =
        [
            new(18145, new Vector3(0f, 0f, 0f), NativeAiTargetingService.IsDangerous(18145)),
            new(18146, new Vector3(100f, 0f, 0f), NativeAiTargetingService.IsDangerous(18146)),
        ];

        Assert.Equal(1, NativeTargetSelector.Choose(candidates));
        Assert.False(NativeAiTargetingService.IsDangerous(13815));
        Assert.True(NativeAiTargetingService.IsDangerous(18123));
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
