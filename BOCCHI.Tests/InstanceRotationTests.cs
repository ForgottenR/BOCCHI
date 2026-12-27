using BOCCHI.Automator.Data;
using BOCCHI.Automator.Services;
using BOCCHI.Automator.Services.InstanceRotation;
using BOCCHI.Automator.StateMachine.Handlers;
using BOCCHI.Buff.Services;
using BOCCHI.Common.Config;
using BOCCHI.Common.Data.Fates;
using BOCCHI.Common.Data.Goals;
using BOCCHI.Common.Data.StateMemory;
using BOCCHI.Common.Data.SupportJobs;
using BOCCHI.Common.Data.Zones;
using BOCCHI.Common.Services;
using BOCCHI.Treasure.Services;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using System.Collections.ObjectModel;
using System.Reflection;
using Ocelot.Services.Translation;
using Ocelot.Windows;
using Xunit;
using FFXIVClientStructs.FFXIV.Client.UI.Info;

namespace BOCCHI.Tests;

public class InstanceRotationTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 12, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void FullRotationWaitsForEntryReadinessAndResumesMonitoring()
    {
        InstanceRotationStateMachine machine = new();
        InstanceRotationSettings settings = Settings();

        Assert.Equal(InstanceRotationAction.None, machine.Update(Start, Frame(remaining: Minutes(90)), settings));
        Assert.Equal(InstanceRotationState.AwaitingQuiescence, machine.State);

        Assert.Equal(InstanceRotationAction.Suspend, machine.Update(Start.AddSeconds(1), Frame(canSuspend: true), settings));
        Assert.Equal(InstanceRotationAction.Leave, machine.Update(Start.AddSeconds(2), Frame(), settings));
        Assert.Equal(InstanceRotationAction.None, machine.Update(Start.AddSeconds(3), Frame(), settings));
        Assert.Equal(1, machine.LeaveAttempts);

        Assert.Equal(InstanceRotationAction.None, machine.Update(Start.AddSeconds(4), Frame(inOccult: false, territory: 0), settings));
        Assert.Equal(InstanceRotationState.Cooldown, machine.State);
        Assert.Equal(InstanceRotationAction.None, machine.Update(Start.AddSeconds(5), Frame(inOccult: false, territory: 0), settings));
        Assert.Equal(InstanceRotationState.Entering, machine.State);

        Assert.Equal(InstanceRotationAction.Enter, machine.Update(Start.AddSeconds(6), Frame(inOccult: false, territory: 0), settings));
        Assert.Equal(InstanceRotationAction.None, machine.Update(Start.AddSeconds(7), Frame(inOccult: false, territory: 0), settings));
        Assert.Equal(1, machine.EntryAttempts);

        Assert.Equal(InstanceRotationAction.None, machine.Update(Start.AddSeconds(8), Frame(ready: true), settings));
        Assert.Equal(InstanceRotationState.AwaitingReady, machine.State);
        Assert.Equal(InstanceRotationAction.None, machine.Update(Start.AddSeconds(9), Frame(ready: true), settings));
        Assert.Equal(InstanceRotationAction.Resume, machine.Update(Start.AddSeconds(12), Frame(ready: true), settings));
        Assert.Equal(InstanceRotationState.Monitoring, machine.State);
        Assert.Equal(InstanceRotationTrigger.None, machine.Trigger);
        Assert.Equal(1252u, machine.TargetTerritory);
        Assert.Equal(InstanceRotationAction.None, machine.Update(Start.AddSeconds(27), Frame(remaining: Minutes(180)), settings));
        Assert.Equal(InstanceRotationState.Monitoring, machine.State);
    }

    [Fact]
    public void NaturalDepartureWhileAwaitingQuiescenceSkipsAnotherLeave()
    {
        InstanceRotationStateMachine machine = new();
        InstanceRotationSettings settings = Settings();

        Assert.Equal(InstanceRotationAction.None, machine.Update(Start, Frame(remaining: Minutes(90)), settings));
        Assert.Equal(InstanceRotationState.AwaitingQuiescence, machine.State);

        Assert.Equal(InstanceRotationAction.Suspend,
            machine.Update(Start.AddSeconds(1), Frame(inOccult: false, territory: 0), settings));
        Assert.Equal(InstanceRotationState.Entering, machine.State);
        Assert.Equal(0, machine.LeaveAttempts);
        Assert.Equal(0, machine.EntryAttempts);

        Assert.Equal(InstanceRotationAction.None,
            machine.Update(Start.AddSeconds(2), Frame(inOccult: false, territory: 0, betweenAreas: true), settings));
        Assert.Equal(0, machine.EntryAttempts);

        Assert.Equal(InstanceRotationAction.Enter,
            machine.Update(Start.AddSeconds(3), Frame(inOccult: false, territory: 0), settings));
        Assert.Equal(0, machine.LeaveAttempts);
        Assert.Equal(1, machine.EntryAttempts);

        Assert.Equal(InstanceRotationAction.None, machine.Update(Start.AddSeconds(4), Frame(ready: true), settings));
        Assert.Equal(InstanceRotationState.AwaitingReady, machine.State);
        Assert.Equal(InstanceRotationAction.None, machine.Update(Start.AddSeconds(5), Frame(ready: true), settings));
        Assert.Equal(InstanceRotationAction.Resume, machine.Update(Start.AddSeconds(8), Frame(ready: true), settings));
        Assert.Equal(InstanceRotationState.Monitoring, machine.State);
    }

    [Fact]
    public void TimeTriggerWaitsUntilAutomationIsQuiescent()
    {
        InstanceRotationStateMachine machine = new();
        InstanceRotationSettings settings = Settings();

        machine.Update(Start, Frame(remaining: Minutes(90)), settings);
        Assert.Equal(InstanceRotationAction.None, machine.Update(Start.AddSeconds(30), Frame(), settings));
        Assert.Equal(InstanceRotationState.AwaitingQuiescence, machine.State);
        Assert.Equal(InstanceRotationAction.Suspend, machine.Update(Start.AddSeconds(45), Frame(canSuspend: true), settings));
        Assert.Equal(InstanceRotationTrigger.StayTimeElapsed, machine.Trigger);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(181)]
    public void MissingOrInvalidDutyTimeDoesNotTriggerRotation(int? minutes)
    {
        InstanceRotationStateMachine machine = new();
        TimeSpan? remaining = minutes is { } value ? TimeSpan.FromMinutes(value) : null;

        Assert.Equal(InstanceRotationAction.None, machine.Update(Start, Frame(remaining: remaining), Settings()));
        Assert.Equal(InstanceRotationState.Monitoring, machine.State);
    }

    [Fact]
    public void StayBoundaryIsInclusive()
    {
        Assert.True(InstanceRotationTiming.HasStayDurationElapsed(Minutes(90), Minutes(90)));
        TimeSpan justBeforeBoundary = Minutes(90).Add(TimeSpan.FromTicks(1));
        Assert.False(
            InstanceRotationTiming.HasStayDurationElapsed(justBeforeBoundary, Minutes(90)),
            $"remaining={justBeforeBoundary.Ticks}, stay={Minutes(90).Ticks}, duration={InstanceRotationTiming.OccultCrescentDuration.Ticks}");
        Assert.False(InstanceRotationTiming.HasStayDurationElapsed(null, Minutes(90)));
        Assert.False(InstanceRotationTiming.HasStayDurationElapsed(TimeSpan.Zero, Minutes(90)));
        Assert.False(InstanceRotationTiming.HasStayDurationElapsed(Minutes(181), Minutes(90)));
    }

    [Fact]
    public void LowPopulationRequiresTwoDistinctSamples()
    {
        InstanceRotationStateMachine machine = new();
        InstanceRotationSettings settings = Settings(rotateWhenLow: true);
        InstancePopulationSample first = new(8, 1);

        Assert.Equal(InstanceRotationAction.None, machine.Update(Start, Frame(remaining: Minutes(180), population: first), settings));
        Assert.Equal(InstanceRotationAction.None, machine.Update(Start.AddSeconds(5), Frame(remaining: Minutes(180), population: first), settings));
        Assert.Equal(InstanceRotationAction.None, machine.Update(Start.AddSeconds(10), Frame(remaining: Minutes(180), population: new InstancePopulationSample(12, 2)), settings));
        Assert.Equal(InstanceRotationAction.None, machine.Update(Start.AddSeconds(15), Frame(remaining: Minutes(180), population: new InstancePopulationSample(8, 3)), settings));
        Assert.Equal(InstanceRotationAction.None,
            machine.Update(Start.AddSeconds(20), Frame(remaining: Minutes(180), population: new InstancePopulationSample(8, 4)), settings));
        Assert.Equal(InstanceRotationState.AwaitingQuiescence, machine.State);
        Assert.Equal(InstanceRotationTrigger.PopulationLow, machine.Trigger);
    }

    [Fact]
    public void LowPopulationRotationBackoffPreventsAnImmediateRepeat()
    {
        InstanceRotationStateMachine machine = new();
        InstanceRotationSettings settings = Settings(rotateWhenLow: true);
        CompleteLowPopulationRotation(machine, settings);

        Assert.True(machine.PopulationRotationAllowedAt.HasValue);
        DateTimeOffset allowedAt = machine.PopulationRotationAllowedAt!.Value;
        Assert.Equal(Start.AddSeconds(11).AddMinutes(10), allowedAt);
        machine.Update(allowedAt.AddSeconds(-2), Frame(population: new InstancePopulationSample(8, 3)), settings);
        machine.Update(allowedAt.AddSeconds(-1), Frame(population: new InstancePopulationSample(8, 4)), settings);
        Assert.Equal(InstanceRotationState.Monitoring, machine.State);

        machine.Update(allowedAt, Frame(population: new InstancePopulationSample(8, 5)), settings);
        machine.Update(allowedAt.AddSeconds(1), Frame(population: new InstancePopulationSample(8, 6)), settings);
        Assert.Equal(InstanceRotationState.AwaitingQuiescence, machine.State);
    }

    [Fact]
    public void HealthyPopulationResetsTheRotationBackoff()
    {
        InstanceRotationStateMachine machine = new();
        InstanceRotationSettings settings = Settings(rotateWhenLow: true);
        CompleteLowPopulationRotation(machine, settings);

        machine.Update(Start.AddSeconds(20), Frame(population: new InstancePopulationSample(25, 3)), settings);
        machine.Update(Start.AddSeconds(21), Frame(population: new InstancePopulationSample(8, 4)), settings);
        machine.Update(Start.AddSeconds(22), Frame(population: new InstancePopulationSample(8, 5)), settings);
        Assert.Equal(InstanceRotationState.AwaitingQuiescence, machine.State);
    }

    [Fact]
    public void LockedModeratelyLowPopulationTriggersWithoutWaitingForExtremeCount()
    {
        InstanceRotationStateMachine machine = new();
        InstanceRotationSettings settings = Settings(rotateWhenLow: true, requireLocked: true, minimumPopulation: 20);

        Assert.Equal(InstanceRotationAction.None,
            machine.Update(Start, Frame(population: new InstancePopulationSample(12, 1, 700)), settings));
        Assert.Equal(InstanceRotationAction.None,
            machine.Update(Start.AddSeconds(10), Frame(population: new InstancePopulationSample(12, 2, 710)), settings));

        Assert.Equal(InstanceRotationState.AwaitingQuiescence, machine.State);
        Assert.Equal(InstanceRotationTrigger.PopulationLow, machine.Trigger);
    }

    [Fact]
    public void UnlockedOrFreshIslandLowPopulationDoesNotTriggerWhenLockRequired()
    {
        InstanceRotationStateMachine machine = new();
        InstanceRotationSettings settings = Settings(rotateWhenLow: true, requireLocked: true, minimumPopulation: 20);

        for (int i = 1; i <= 8; i++)
        {
            Assert.Equal(InstanceRotationAction.None,
                machine.Update(Start.AddSeconds(i * 10), Frame(population: new InstancePopulationSample(2, i, 20 + (uint)i)), settings));
        }

        Assert.Equal(InstanceRotationState.Monitoring, machine.State);
    }

    [Fact]
    public void NewArrivalDuringCountingResetsLowSampleStreak()
    {
        InstanceRotationStateMachine machine = new();
        InstanceRotationSettings settings = Settings(rotateWhenLow: true, requireLocked: true, minimumPopulation: 20);

        machine.Update(Start, Frame(population: new InstancePopulationSample(12, 1, 700)), settings);
        machine.Update(Start.AddSeconds(10), Frame(population: new InstancePopulationSample(12, 2, 5)), settings);
        machine.Update(Start.AddSeconds(20), Frame(population: new InstancePopulationSample(12, 3, 705)), settings);
        Assert.Equal(InstanceRotationState.Monitoring, machine.State);

        machine.Update(Start.AddSeconds(30), Frame(population: new InstancePopulationSample(12, 4, 715)), settings);
        Assert.Equal(InstanceRotationState.AwaitingQuiescence, machine.State);
    }

    [Fact]
    public void MissingArrivalAgeDoesNotSatisfyLockRequirement()
    {
        InstanceRotationStateMachine machine = new();
        InstanceRotationSettings settings = Settings(rotateWhenLow: true, requireLocked: true, minimumPopulation: 20);

        for (int i = 1; i <= 4; i++)
        {
            machine.Update(Start.AddSeconds(i * 10), Frame(population: new InstancePopulationSample(3, i)), settings);
        }

        Assert.Equal(InstanceRotationState.Monitoring, machine.State);
    }

    [Fact]
    public void FreshUnlockedIslandAfterRotationNeverImmediatelyExitsEvenPastBackoff()
    {
        InstanceRotationStateMachine machine = new();
        InstanceRotationSettings settings = Settings(rotateWhenLow: true, requireLocked: true, minimumPopulation: 20);
        CompleteLowPopulationRotation(machine, settings, newestJoinElapsedSeconds: 700);

        Assert.True(machine.PopulationRotationAllowedAt.HasValue);
        DateTimeOffset afterBackoff = machine.PopulationRotationAllowedAt!.Value.AddMinutes(5);

        for (int i = 0; i < 5; i++)
        {
            DateTimeOffset at = afterBackoff.AddSeconds(i * 10);
            Assert.Equal(InstanceRotationAction.None,
                machine.Update(at, Frame(population: new InstancePopulationSample(4, 10 + i, 30 + (uint)(i * 10))), settings));
        }

        Assert.Equal(InstanceRotationState.Monitoring, machine.State);
    }

    [Fact]
    public void InstanceLockRuleThresholdBoundary()
    {
        TimeSpan threshold = TimeSpan.FromMinutes(10);
        Assert.Null(InstanceLockRules.IsLocked(null, threshold));
        Assert.Null(InstanceLockRules.IsLocked(new InstancePopulationSample(10, 1), threshold));
        Assert.False(InstanceLockRules.IsLocked(new InstancePopulationSample(10, 1, 599), threshold));
        Assert.True(InstanceLockRules.IsLocked(new InstancePopulationSample(10, 1, 600), threshold));
        Assert.False(InstanceLockRules.IsLocked(new InstancePopulationSample(10, 1, 599), null));
        Assert.True(InstanceLockRules.IsLocked(new InstancePopulationSample(10, 1, 600), null));
    }

    [Fact]
    public void PopulationSamplerUsesJoinTimestampMaxNotCountdownRemainingTime()
    {
        const uint nowUnix = 1_798_584_300u;
        ContentMemberEntryLayout[] entries =
        [
            new() { JoinTimestampUnixSeconds = 0, RemainingDutySeconds = 0 },
            new() { JoinTimestampUnixSeconds = nowUnix - 700, RemainingDutySeconds = 10800 - 700 },
            new() { JoinTimestampUnixSeconds = nowUnix - 120, RemainingDutySeconds = 10800 - 120 },
            new() { JoinTimestampUnixSeconds = nowUnix - 60, RemainingDutySeconds = 10800 - 60 },
            new() { JoinTimestampUnixSeconds = 0, RemainingDutySeconds = 1 },
        ];

        Assert.Equal(60u, InstancePopulationSampler.ComputeNewestJoinElapsedSeconds(entries, nowUnix));
        Assert.Null(InstancePopulationSampler.ComputeNewestJoinElapsedSeconds([new ContentMemberEntryLayout { JoinTimestampUnixSeconds = 0 }], nowUnix));
        Assert.Null(InstancePopulationSampler.ComputeNewestJoinElapsedSeconds(ReadOnlySpan<ContentMemberEntryLayout>.Empty, nowUnix));
        Assert.Equal(0u, InstancePopulationSampler.ComputeNewestJoinElapsedSeconds(
            [new ContentMemberEntryLayout { JoinTimestampUnixSeconds = nowUnix + 2, RemainingDutySeconds = 10798 }], nowUnix));
    }

    [Fact]
    public void ContentMemberEntryLayoutPinsVerifiedNativeOffsets()
    {
        Assert.Equal(16, System.Runtime.CompilerServices.Unsafe.SizeOf<ContentMemberEntryLayout>());
        Assert.Equal(0x0, System.Runtime.InteropServices.Marshal.OffsetOf<ContentMemberEntryLayout>(nameof(ContentMemberEntryLayout.JoinTimestampUnixSeconds)).ToInt32());
        Assert.Equal(0x4, System.Runtime.InteropServices.Marshal.OffsetOf<ContentMemberEntryLayout>(nameof(ContentMemberEntryLayout.RemainingDutySeconds)).ToInt32());
    }

    [Fact]
    public void FailedExitRetriesThreeTimesBeforeCancelling()
    {
        InstanceRotationStateMachine machine = new();
        InstanceRotationSettings settings = Settings();
        machine.Update(Start, Frame(remaining: Minutes(90)), settings);
        machine.Update(Start.AddSeconds(1), Frame(canSuspend: true), settings);

        for (int attempt = 1; attempt <= 3; attempt++)
        {
            DateTimeOffset at = Start.AddSeconds(1 + (attempt - 1) * 45);
            Assert.Equal(InstanceRotationAction.Leave, machine.Update(at, Frame(), settings));
            Assert.Equal(attempt, machine.LeaveAttempts);
            Assert.Equal(InstanceRotationAction.None, machine.Update(at.AddSeconds(1), Frame(), settings));
        }

        Assert.Equal(InstanceRotationAction.Cancel, machine.Update(Start.AddSeconds(136), Frame(), settings));
        Assert.Equal(InstanceRotationState.Failed, machine.State);
        Assert.Equal("exit_timeout", machine.FailureReason);
    }

    [Fact]
    public void FailedEntryRetriesThreeTimesBeforeCancelling()
    {
        InstanceRotationStateMachine machine = new();
        InstanceRotationSettings settings = Settings();
        machine.Update(Start, Frame(remaining: Minutes(90)), settings);
        machine.Update(Start.AddSeconds(1), Frame(canSuspend: true), settings);
        machine.Update(Start.AddSeconds(1), Frame(), settings);
        machine.Update(Start.AddSeconds(2), Frame(inOccult: false, territory: 0), settings);
        machine.Update(Start.AddSeconds(17), Frame(inOccult: false, territory: 0), settings);

        for (int attempt = 1; attempt <= 3; attempt++)
        {
            DateTimeOffset at = Start.AddSeconds(17 + (attempt - 1) * 120);
            Assert.Equal(InstanceRotationAction.Enter, machine.Update(at, Frame(inOccult: false, territory: 0), settings));
            Assert.Equal(attempt, machine.EntryAttempts);
            Assert.Equal(InstanceRotationAction.None, machine.Update(at.AddSeconds(1), Frame(inOccult: false, territory: 0), settings));
        }

        Assert.Equal(InstanceRotationAction.Cancel, machine.Update(Start.AddSeconds(377), Frame(inOccult: false, territory: 0), settings));
        Assert.Equal("entry_timeout", machine.FailureReason);
    }

    [Fact]
    public void DisablingRotationResetsTheWholeFlow()
    {
        InstanceRotationStateMachine machine = new();
        InstanceRotationSettings settings = Settings();
        machine.Update(Start, Frame(remaining: Minutes(90)), settings);
        machine.Update(Start.AddSeconds(1), Frame(canSuspend: true), settings);

        Assert.Equal(InstanceRotationAction.None, machine.Update(Start.AddSeconds(2), Frame(active: false), settings));
        Assert.Equal(InstanceRotationState.Idle, machine.State);
        Assert.Equal(0u, machine.TargetTerritory);
    }

    [Fact]
    public void DutyTimerParserAcceptsGameTextAndRejectsInvalidValues()
    {
        Assert.True(InstanceDutyTimer.TryParse("\uE0BB 153:02", out TimeSpan remaining));
        Assert.Equal(TimeSpan.FromMinutes(153) + TimeSpan.FromSeconds(2), remaining);
        Assert.False(InstanceDutyTimer.TryParse("153:60", out _));
        Assert.False(InstanceDutyTimer.TryParse("181:00", out _));
        Assert.False(InstanceDutyTimer.TryParse("00:00", out _));
        Assert.False(InstanceDutyTimer.TryParse(null, out _));
    }

    [Fact]
    public void RotationReadinessRejectsPendingWorkAndRunningHunts()
    {
        AutomatorMemory memory = new();
        bool hunterRunning = false;
        ITreasureHunter hunter = StandIn.For<ITreasureHunter>(h => h.Answers("get_Running", _ => hunterRunning));
        InstanceRotationReadiness readiness = new(
            memory,
            new InstanceRotationRequest(),
            StandIn.For<ICondition>(),
            StandIn.For<IObjectTable>(o => o.Answers("LocalPlayer", StandIn.For<IPlayerCharacter>())),
            () => hunter,
            StandIn.For<IBuffRunner>(),
            StandIn.For<IFateContext>(),
            StandIn.For<ICriticalEncounterContext>());

        Assert.True(readiness.CanSuspend(AutomatorState.Idle));
        memory.TryAdd(new GoalMemory(StandIn.For<IGoal>()));
        Assert.False(readiness.CanSuspend(AutomatorState.Idle));
        memory.Forget<GoalMemory>();
        memory.TryAdd(new BuffSupportJobMemory(SupportJobId.PhantomMysticKnight));
        Assert.False(readiness.CanSuspend(AutomatorState.Idle));
        Assert.Equal("job restore pending", readiness.GetBlockReason(AutomatorState.Idle));
        memory.Forget<BuffSupportJobMemory>();
        memory.TryAdd<WaitingForPotFateMemory>();
        Assert.False(readiness.CanSuspend(AutomatorState.Idle));
        memory.Forget<WaitingForPotFateMemory>();
        hunterRunning = true;
        Assert.False(readiness.CanSuspend(AutomatorState.Idle));
        Assert.Equal("treasure hunt active", readiness.GetBlockReason(AutomatorState.Idle));
    }

    [Fact]
    public async Task JobRestoreWaitsForChangerCompletionBeforeClearingTheLatch()
    {
        AutomatorMemory memory = new();
        memory.TryAdd(new BuffSupportJobMemory(SupportJobId.PhantomMysticKnight));
        bool busy = true;
        int changes = 0;
        ISupportJobFactory jobs = StandIn.For<ISupportJobFactory>(factory => factory
            .Answers("TryGetCurrent", args =>
            {
                args[0] = new SupportJob { Id = SupportJobId.PhantomMysticKnight };
                return true;
            }));
        ISupportJobChanger changer = StandIn.For<ISupportJobChanger>(changer => changer
            .Answers("IsBusy", _ => busy)
            .Answers("Change", _ => changes++));
        ReturningToJobHandler handler = new(
            memory,
            jobs,
            changer,
            StandIn.For<ICondition>(),
            new QuietLog<ReturningToJobHandler>());
        handler.Enter();

        handler.Handle();
        Assert.True(memory.TryRemember<BuffSupportJobMemory>(out _));
        Assert.Equal(0, changes);

        busy = false;
        await Task.Delay(300);
        handler.Handle();
        Assert.False(memory.TryRemember<BuffSupportJobMemory>(out _));
        Assert.Equal(0, changes);
    }

    [Fact]
    public void JobRestoreTimeoutKeepsThePendingRestore()
    {
        AutomatorMemory memory = new();
        memory.TryAdd(new BuffSupportJobMemory(SupportJobId.PhantomMysticKnight));
        int changes = 0;
        ISupportJobFactory jobs = StandIn.For<ISupportJobFactory>(factory => factory
            .Answers("TryGetCurrent", args =>
            {
                args[0] = new SupportJob { Id = SupportJobId.PhantomDancer };
                return true;
            }));
        ISupportJobChanger changer = StandIn.For<ISupportJobChanger>(changer => changer
            .Answers("Change", _ => changes++));
        ReturningToJobHandler handler = new(
            memory,
            jobs,
            changer,
            StandIn.For<ICondition>(),
            new QuietLog<ReturningToJobHandler>());
        handler.Enter();
        typeof(ReturningToJobHandler)
            .GetField("restorePendingSince", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(handler, DateTime.UtcNow.AddSeconds(-21));

        handler.Handle();

        Assert.True(memory.TryRemember<BuffSupportJobMemory>(out _));
        Assert.Equal(1, changes);
    }

    [Fact]
    public void PausedManagedHuntYieldsOnlyToAPendingRotationAndIsStoppedBeforeTravel()
    {
        bool running = true;
        bool managed = true;
        int toggles = 0;
        ITreasureHunter hunter = StandIn.For<ITreasureHunter>(h => h
            .Answers("get_Running", _ => running)
            .Answers("get_Paused", true)
            .Answers("get_ManagedByIllegalModeFiller", _ => managed)
            .Answers("Toggle", _ => toggles++));
        InstanceRotationRequest request = new();

        Assert.True(InstanceRotationDrain.HuntBlocks(hunter, request.IsPending));
        request.IsPending = true;
        Assert.False(InstanceRotationDrain.HuntBlocks(hunter, request.IsPending));
        Assert.True(InstanceRotationDrain.StopPausedManagedHunt(hunter));
        Assert.Equal(1, toggles);

        managed = false;
        Assert.True(InstanceRotationDrain.HuntBlocks(hunter, request.IsPending));
        running = false;
        Assert.False(InstanceRotationDrain.StopPausedManagedHunt(hunter));
        Assert.Equal(1, toggles);
    }

    [Fact]
    public void ServiceRaisesTheDrainRequestOnlyWhileWaitingForQuiescence()
    {
        (InstanceRotationService service, FakeRuntime runtime, InstanceRotationRequest request) = Service();
        runtime.Frame = Frame(remaining: Minutes(90), canSuspend: false);

        service.Update();
        Assert.Equal(InstanceRotationState.AwaitingQuiescence, service.State);
        Assert.True(request.IsPending);

        runtime.Frame = runtime.Frame with { CanSuspend = true };
        service.Update();
        Assert.Equal(InstanceRotationState.Leaving, service.State);
        Assert.False(request.IsPending);
    }

    [Fact]
    public void ServiceDispatchesLeaveOnceAndPreservesTheModeUntilTravel()
    {
        (InstanceRotationService service, FakeRuntime runtime, _) = Service();

        service.Update();
        service.Update();
        service.Update();
        service.Update();

        Assert.Equal(1, runtime.Suspends);
        Assert.Equal(1, runtime.Leaves);
        Assert.Equal(0, runtime.Cancels);
        Assert.True(runtime.Frame.IllegalModeActive);
        Assert.Equal(InstanceRotationState.Leaving, service.State);
    }

    [Fact]
    public void LeavingDutyUsesNativeContentExit()
    {
        int leaves = 0;
        IContentExit contentExit = StandIn.For<IContentExit>(exit => exit
            .Answers("CanLeave", true)
            .Answers("Leave", _ => leaves++));
        DailyRoutinesInstanceTravel travel = new(
            StandIn.For<IDalamudPluginInterface>(),
            StandIn.For<ICommandManager>(),
            contentExit,
            new QuietLog<DailyRoutinesInstanceTravel>());

        Assert.True(travel.TryLeave(out string detail));
        Assert.Equal(1, leaves);
        Assert.Equal("Dispatched native leave current content", detail);
    }

    [Fact]
    public void LeavingDutyDoesNotDispatchWhenTheGameRejectsIt()
    {
        int leaves = 0;
        IContentExit contentExit = StandIn.For<IContentExit>(exit => exit
            .Answers("CanLeave", false)
            .Answers("Leave", _ => leaves++));
        DailyRoutinesInstanceTravel travel = new(
            StandIn.For<IDalamudPluginInterface>(),
            StandIn.For<ICommandManager>(),
            contentExit,
            new QuietLog<DailyRoutinesInstanceTravel>());

        Assert.False(travel.TryLeave(out string detail));
        Assert.Equal(0, leaves);
        Assert.Equal("Current content cannot be left", detail);
    }

    [Fact]
    public void EntryUsesRegisteredCommandWhenModuleStatusIsUnavailable()
    {
        ReadOnlyDictionary<string, IReadOnlyCommandInfo> registered = new(new Dictionary<string, IReadOnlyCommandInfo>
        {
            ["/pdrfe"] = null!,
        });
        List<string> dispatched = [];
        ICommandManager commands = StandIn.For<ICommandManager>(c => c
            .Answers("Commands", registered)
            .Answers("ProcessCommand", args =>
            {
                dispatched.Add((string)args[0]!);
                return true;
            }));
        DailyRoutinesInstanceTravel travel = new(
            StandIn.For<IDalamudPluginInterface>(),
            commands,
            StandIn.For<IContentExit>(),
            new QuietLog<DailyRoutinesInstanceTravel>());

        Assert.True(travel.EntryReady);
        Assert.True(travel.TryEnter(1346, out _));
        Assert.Equal("/pdrfe ocn", Assert.Single(dispatched));
    }

    [Fact]
    public void EntryDoesNotLoadAutoCommenceDuty()
    {
        List<string> loadedModules = [];
        ICallGateSubscriber<string, bool?> moduleState = StandIn.For<ICallGateSubscriber<string, bool?>>(subscriber => subscriber
            .Answers("HasFunction", true)
            .Answers("InvokeFunc", _ => false));
        ICallGateSubscriber<string, bool, bool> loadModule = StandIn.For<ICallGateSubscriber<string, bool, bool>>(subscriber => subscriber
            .Answers("HasFunction", true)
            .Answers("InvokeFunc", args =>
            {
                loadedModules.Add((string)args[0]!);
                return true;
            }));
        int subscribers = 0;
        IDalamudPluginInterface plugin = StandIn.For<IDalamudPluginInterface>(p => p
            .Answers("GetIpcSubscriber", _ => ++subscribers == 1 ? moduleState : (object)loadModule));
        ICommandManager commands = StandIn.For<ICommandManager>(c => c
            .Answers("Commands", new ReadOnlyDictionary<string, IReadOnlyCommandInfo>(new Dictionary<string, IReadOnlyCommandInfo>
            {
                ["/pdrfe"] = null!,
            })));
        DailyRoutinesInstanceTravel travel = new(
            plugin,
            commands,
            StandIn.For<IContentExit>(),
            new QuietLog<DailyRoutinesInstanceTravel>());

        Assert.True(travel.EntryReady);
        Assert.Equal(new[] { "AutoTalkSkip", "FieldEntryCommand" }, loadedModules);
    }

    [Fact]
    public void EntryReadinessRequiresTheFieldEntryCommand()
    {
        ICommandManager commands = StandIn.For<ICommandManager>(c => c
            .Answers("Commands", new ReadOnlyDictionary<string, IReadOnlyCommandInfo>(new Dictionary<string, IReadOnlyCommandInfo>())));
        DailyRoutinesInstanceTravel travel = new(
            StandIn.For<IDalamudPluginInterface>(),
            commands,
            StandIn.For<IContentExit>(),
            new QuietLog<DailyRoutinesInstanceTravel>());

        Assert.False(travel.EntryReady);
    }

    [Fact]
    public void NaturalDeparturePreservesModeAndSkipsNativeLeave()
    {
        (InstanceRotationService service, FakeRuntime runtime, _) = Service();
        runtime.Frame = Frame(remaining: Minutes(90));
        service.Update();
        Assert.Equal(InstanceRotationState.AwaitingQuiescence, service.State);

        runtime.Frame = Frame(inOccult: false, territory: 0);
        service.Update();

        Assert.Equal(1, runtime.Suspends);
        Assert.Equal(0, runtime.Leaves);
        Assert.Equal(0, runtime.Cancels);
        Assert.True(runtime.Frame.IllegalModeActive);
        Assert.Equal(InstanceRotationState.Entering, service.State);

        service.Update();

        Assert.Equal(1, runtime.Entries);
        Assert.Equal(0, runtime.Leaves);
        Assert.Equal(0, runtime.Cancels);
        Assert.True(runtime.Frame.IllegalModeActive);
    }

    [Fact]
    public void ServiceCancelsWhenTheLeaveCommandIsUnavailable()
    {
        (InstanceRotationService service, FakeRuntime runtime, _) = Service();
        runtime.LeaveAccepted = false;

        service.Update();
        service.Update();
        service.Update();

        Assert.Equal(1, runtime.Cancels);
        Assert.False(runtime.Frame.IllegalModeActive);
        Assert.Equal(InstanceRotationState.Failed, service.State);
        Assert.Equal("exit_unavailable", service.FailureReason);

        service.Update();
        Assert.Equal(InstanceRotationState.Idle, service.State);
        Assert.Equal(1, runtime.Leaves);
    }

    [Fact]
    public void DisablingRotationDuringTravelCancelsTheSuspension()
    {
        InstanceRotationStateMachine machine = new();
        InstanceRotationSettings settings = Settings();
        machine.Update(Start, Frame(remaining: Minutes(90)), settings);
        machine.Update(Start.AddSeconds(1), Frame(canSuspend: true), settings);

        Assert.Equal(InstanceRotationAction.Cancel, machine.Update(Start.AddSeconds(2), Frame(), settings with { Enabled = false }));
        Assert.Equal(InstanceRotationState.Idle, machine.State);
    }

    [Fact]
    public void MissingEntryDependenciesFailWithoutDispatchingCommands()
    {
        InstanceRotationStateMachine machine = new();
        InstanceRotationSettings settings = Settings();
        machine.Update(Start, Frame(remaining: Minutes(90)), settings);
        machine.Update(Start.AddSeconds(1), Frame(canSuspend: true), settings);
        machine.Update(Start.AddSeconds(1), Frame(), settings);
        machine.Update(Start.AddSeconds(2), Frame(inOccult: false, territory: 0), settings);
        machine.Update(Start.AddSeconds(17), Frame(inOccult: false, territory: 0), settings);

        Assert.Equal(InstanceRotationAction.None,
            machine.Update(Start.AddSeconds(18), Frame(inOccult: false, territory: 0, entryReady: false), settings));
        Assert.Equal(InstanceRotationAction.Cancel,
            machine.Update(Start.AddSeconds(137), Frame(inOccult: false, territory: 0, entryReady: false), settings));
        Assert.Equal(0, machine.EntryAttempts);
        Assert.Equal("entry_timeout", machine.FailureReason);
    }

    [Fact]
    public void ANewRunClearsThePreviousFailure()
    {
        (InstanceRotationService service, FakeRuntime runtime, _) = Service();
        runtime.LeaveAccepted = false;
        service.Update();
        service.Update();
        service.Update();
        service.Update();
        Assert.Equal("exit_unavailable", service.FailureReason);

        runtime.Frame = Frame(remaining: Minutes(180));
        service.Update();

        Assert.Null(service.FailureReason);
        Assert.Equal(InstanceRotationState.Monitoring, service.State);
        Assert.Equal(1, runtime.Cancels);
    }

    [Fact]
    public void PendingRotationDrainsTheManagedFillerWithoutStartingMoreWork()
    {
        AutomatorMemory memory = new();
        memory.TryAdd(new AutomaticTreasureSurveyMemory { PendingMapHunt = true });
        InstanceRotationRequest request = new() { IsPending = true };
        bool paused = false;
        int pauses = 0;
        int starts = 0;
        int treasureResumes = 0;
        ITreasureHunter hunter = StandIn.For<ITreasureHunter>(h => h
            .Answers("get_Running", true)
            .Answers("get_Paused", _ => paused)
            .Answers("get_ManagedByIllegalModeFiller", true)
            .Answers("Pause", _ =>
            {
                paused = true;
                pauses++;
                return null;
            })
            .Answers("StartManaged", _ => starts++));
        IAutomator automator = StandIn.For<IAutomator>(a => a
            .Answers("SetSuspendedForTreasure", _ => treasureResumes++));
        IZone zone = StandIn.For<IZone>(z => z.Answers("IsOccultCrescentZone", true));
        IllegalModeTreasureFillerService filler = new(
            automator,
            StandIn.For<IAutomatorContext>(c => c.Answers("get_IsIllegalMode", true)),
            memory,
            hunter,
            StandIn.For<ITreasureTracker>(),
            StandIn.For<ISupportJobFactory>(),
            StandIn.For<IZoneProvider>(z => z.Answers("GetZone", zone)),
            StandIn.For<IPotCycleTracker>(),
            StandIn.For<IFateRepository>(),
            StandIn.For<IIllegalModeStartableActivityProbe>(),
            StandIn.For<ICondition>(),
            StandIn.For<IObjectTable>(),
            new AutomatorConfig { EnableAutomaticTreasureHuntDuringIllegalMode = true },
            request,
            new FatesConfig(),
            new PotsConfig(),
            new TreasureConfig(),
            new QuietLog<IllegalModeTreasureFillerService>());

        filler.Update();

        Assert.Equal(1, pauses);
        Assert.Equal(1, treasureResumes);
        Assert.Equal(0, starts);
        Assert.False(memory.TryRemember<AutomaticTreasureSurveyMemory>(out _));
    }

    [Fact]
    public void UnsafeWeatherPausesRunningFillerHuntAndReleasesIllegalModeSuspension()
    {
        bool paused = false;
        bool suspended = true;
        int pauses = 0;
        int resumes = 0;
        List<bool> suspensionChanges = [];
        ITreasureHunter hunter = StandIn.For<ITreasureHunter>(h => h
            .Answers("get_Running", true)
            .Answers("get_Paused", _ => paused)
            .Answers("get_ManagedByIllegalModeFiller", true)
            .Answers("get_UnsafeTreasureWindowActive", true)
            .Answers("Pause", _ =>
            {
                paused = true;
                pauses++;
                return null;
            })
            .Answers("ResumeNearPlayer", _ =>
            {
                paused = false;
                resumes++;
                return null;
            })
            .Answers("Resume", _ =>
            {
                paused = false;
                resumes++;
                return null;
            }));
        IAutomator automator = StandIn.For<IAutomator>(a => a.Answers("SetSuspendedForTreasure", args =>
        {
            bool value = (bool)args[0]!;
            suspensionChanges.Add(value);
            suspended = value;
            return null;
        }));
        IllegalModeTreasureFillerService filler = Filler(new AutomatorMemory(), hunter, automator);

        InvokePrivate(filler, "UpdateRunningFillerHunt", false);
        Assert.True(paused);
        Assert.False(suspended);
        Assert.Equal(1, pauses);

        for (int i = 0; i < 5; i++)
        {
            InvokePrivate(filler, "EnterHuntPhase", false);
            InvokePrivate(filler, "UpdateRunningFillerHunt", false);
        }

        Assert.True(paused);
        Assert.False(suspended);
        Assert.Equal(0, resumes);
        Assert.DoesNotContain(suspensionChanges, value => value);
    }

    [Fact]
    public void UnsafeWeatherKeepsPendingMapHuntLatchWithoutStartingOrSuspending()
    {
        bool started = false;
        List<bool> suspensionChanges = [];
        ITreasureHunter hunter = StandIn.For<ITreasureHunter>(h => h
            .Answers("get_Running", false)
            .Answers("get_Paused", false)
            .Answers("get_UnsafeTreasureWindowActive", true)
            .Answers("get_IsVnavAvailable", true)
            .Answers("get_IsVnavReady", true)
            .Answers("StartManaged", _ =>
            {
                started = true;
                return null;
            }));
        IAutomator automator = StandIn.For<IAutomator>(a => a
            .Answers("get_CurrentState", AutomatorState.Idle)
            .Answers("SetSuspendedForTreasure", args =>
            {
                suspensionChanges.Add((bool)args[0]!);
                return null;
            }));
        AutomatorMemory memory = new();
        AutomaticTreasureSurveyMemory survey = new() { PendingMapHunt = true };
        memory.TryAdd(survey);
        IllegalModeTreasureFillerService filler = Filler(memory, hunter, automator);

        InvokePrivate(filler, "TryStartPendingMapHunt", survey);
        Assert.False(started);
        Assert.True(survey.PendingMapHunt);
        Assert.DoesNotContain(suspensionChanges, value => value);

        InvokePrivate(filler, "EnterHuntPhase", true);
        Assert.False(started);
        Assert.DoesNotContain(suspensionChanges, value => value);
    }

    private static IllegalModeTreasureFillerService Filler(AutomatorMemory memory, ITreasureHunter hunter, IAutomator automator)
    {
        IZone zone = StandIn.For<IZone>(z => z.Answers("IsOccultCrescentZone", true));
        return new(
            automator,
            StandIn.For<IAutomatorContext>(c => c.Answers("get_IsIllegalMode", true)),
            memory,
            hunter,
            StandIn.For<ITreasureTracker>(),
            StandIn.For<ISupportJobFactory>(),
            StandIn.For<IZoneProvider>(z => z.Answers("GetZone", zone)),
            StandIn.For<IPotCycleTracker>(),
            StandIn.For<IFateRepository>(),
            StandIn.For<IIllegalModeStartableActivityProbe>(),
            StandIn.For<ICondition>(),
            StandIn.For<IObjectTable>(),
            new AutomatorConfig { EnableAutomaticTreasureHuntDuringIllegalMode = true },
            new InstanceRotationRequest(),
            new FatesConfig(),
            new PotsConfig(),
            new TreasureConfig(),
            new QuietLog<IllegalModeTreasureFillerService>());
    }

    private static void InvokePrivate(object target, string methodName, params object[] args) =>
        target.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(target, args);

    private static (InstanceRotationService Service, FakeRuntime Runtime, InstanceRotationRequest Request) Service()
    {
        FakeRuntime runtime = new()
        {
            Frame = Frame(remaining: Minutes(90), canSuspend: true),
        };
        AutomatorConfig config = new()
        {
            AutoRotateInstance = true,
            InstanceStayMinutes = 90,
        };
        ITranslator<MainWindow> translator = StandIn.For<ITranslator<MainWindow>>(
            t => t.Answers("T", args => args[0] as string ?? string.Empty));
        InstanceRotationRequest request = new();
        InstanceRotationService service = new(
            runtime,
            request,
            new InstanceEntryQueueDiagnostics(
                StandIn.For<ICondition>(),
                StandIn.For<IAddonLifecycle>(),
                new QuietLog<InstanceEntryQueueDiagnostics>()),
            config,
            StandIn.For<IChatGui>(),
            new UIConfig(),
            translator,
            new QuietLog<InstanceRotationService>());
        return (service, runtime, request);
    }

    private static void CompleteLowPopulationRotation(InstanceRotationStateMachine machine, InstanceRotationSettings settings, uint newestJoinElapsedSeconds = 1200)
    {
        machine.Update(Start, Frame(population: new InstancePopulationSample(8, 1, newestJoinElapsedSeconds)), settings);
        machine.Update(Start.AddSeconds(1), Frame(population: new InstancePopulationSample(8, 2, newestJoinElapsedSeconds)), settings);
        Assert.Equal(InstanceRotationState.AwaitingQuiescence, machine.State);
        machine.Update(Start.AddSeconds(2), Frame(canSuspend: true), settings);
        machine.Update(Start.AddSeconds(3), Frame(), settings);
        machine.Update(Start.AddSeconds(4), Frame(inOccult: false, territory: 0), settings);
        machine.Update(Start.AddSeconds(5), Frame(inOccult: false, territory: 0), settings);
        machine.Update(Start.AddSeconds(6), Frame(inOccult: false, territory: 0), settings);
        machine.Update(Start.AddSeconds(7), Frame(ready: true), settings);
        machine.Update(Start.AddSeconds(8), Frame(ready: true), settings);
        Assert.Equal(InstanceRotationAction.Resume, machine.Update(Start.AddSeconds(11), Frame(ready: true), settings));
        Assert.Equal(InstanceRotationState.Monitoring, machine.State);
    }

    private static InstanceRotationSettings Settings(bool rotateWhenLow = false, bool requireLocked = false, int minimumPopulation = 10, float lockQuietMinutes = 10f) =>
        new(true, Minutes(90), rotateWhenLow, minimumPopulation, requireLocked, TimeSpan.FromMinutes(lockQuietMinutes));

    private static TimeSpan Minutes(int value) => TimeSpan.FromMinutes(value);

    private static InstanceRotationFrame Frame(
        bool active = true,
        bool inOccult = true,
        uint territory = 1252,
        bool betweenAreas = false,
        bool canSuspend = false,
        bool ready = false,
        bool entryReady = true,
        TimeSpan? remaining = null,
        InstancePopulationSample? population = null) =>
        new(active, inOccult, territory, betweenAreas, canSuspend, ready, entryReady, remaining, population);

    private sealed class FakeRuntime : IInstanceRotationRuntime
    {
        public InstanceRotationFrame Frame { get; set; }

        public int Suspends { get; private set; }

        public int Resumes { get; private set; }

        public int Cancels { get; private set; }

        public int Leaves { get; private set; }

        public int Entries { get; private set; }

        public bool LeaveAccepted { get; set; } = true;

        public bool EntryAccepted { get; set; } = true;

        public InstanceRotationFrame ReadFrame() => Frame;

        public void SuspendForInstanceRotation() => Suspends++;

        public void ResumeFromInstanceRotation() => Resumes++;

        public void CancelInstanceRotation()
        {
            Cancels++;
            Frame = Frame with { IllegalModeActive = false };
        }

        public bool TryLeave(out string detail)
        {
            Leaves++;
            detail = "leave";
            return LeaveAccepted;
        }

        public bool TryEnter(uint territoryId, out string detail)
        {
            Entries++;
            detail = "enter";
            return EntryAccepted;
        }
    }
}
