using BOCCHI.Common;
using BOCCHI.Common.Config;
using Dalamud.Plugin.Services;
using Ocelot.Lifecycle;
using Ocelot.Services.Logger;
using Ocelot.Services.Translation;
using Ocelot.Windows;

namespace BOCCHI.Automator.Services.InstanceRotation;

public sealed class InstanceRotationService(
    IInstanceRotationRuntime runtime,
    InstanceRotationRequest request,
    InstanceEntryQueueDiagnostics entryQueueDiagnostics,
    AutomatorConfig config,
    IChatGui chat,
    UIConfig uiConfig,
    ITranslator<MainWindow> translator,
    ILogger<InstanceRotationService> logger
) : IInstanceRotationService, IOnUpdate, IOnStop
{
    private readonly InstanceRotationStateMachine stateMachine = new();

    public int Order => -20;

    private string? lastWaitingReason;

    private DateTimeOffset nextWaitingLogAt;

    private bool? lastLoggedLockState;

    public InstanceRotationState State => stateMachine.State;

    public InstanceRotationTrigger Trigger => stateMachine.Trigger;

    public string? FailureReason { get; private set; }

    public TimeSpan? DutyTimeRemaining { get; private set; }

    public int? CurrentPopulation { get; private set; }

    public void Update()
    {
        try
        {
            InstanceRotationState previousState = State;
            InstanceRotationFrame frame = runtime.ReadFrame();
            if (config.AutoRotateInstance && frame.IllegalModeActive && State == InstanceRotationState.Idle)
            {
                FailureReason = null;
            }

            DutyTimeRemaining = frame.DutyTimeRemaining;
            CurrentPopulation = frame.Population?.Count;
            InstanceRotationSettings settings = new(
                config.AutoRotateInstance,
                TimeSpan.FromMinutes(config.InstanceStayMinutes),
                config.RotateWhenPopulationLow,
                config.MinimumInstancePopulation,
                config.RequireInstanceLockedForPopulationRotation,
                TimeSpan.FromMinutes(config.InstanceLockQuietMinutes));
            DateTimeOffset now = DateTimeOffset.UtcNow;
            InstanceRotationAction action = stateMachine.Update(now, frame, settings);
            Execute(action, frame);
            entryQueueDiagnostics.Update(State, stateMachine.TargetTerritory, frame.TerritoryId, now);
            LogLockState(frame);
            LogProgress(previousState, frame, now);
        }
        catch (Exception exception)
        {
            Fail("runtime_error", exception.Message, exception);
        }
        finally
        {
            request.IsPending = State == InstanceRotationState.AwaitingQuiescence;
        }
    }

    public void OnStop()
    {
        if (State != InstanceRotationState.Idle)
        {
            runtime.CancelInstanceRotation();
        }

        stateMachine.Reset();
        request.IsPending = false;
    }

    private void LogLockState(InstanceRotationFrame frame)
    {
        if (State != InstanceRotationState.Monitoring || !config.RotateWhenPopulationLow)
        {
            lastLoggedLockState = null;
            return;
        }

        if (frame.Population is not { } population)
        {
            return;
        }

        bool? locked = InstanceLockRules.IsLocked(population, TimeSpan.FromMinutes(config.InstanceLockQuietMinutes));
        if (locked == lastLoggedLockState)
        {
            return;
        }

        lastLoggedLockState = locked;
        string label = locked == true ? "locked (no new arrivals)" : locked == false ? "open to new players" : "unknown";
        logger.Info(
            "Instance rotation lock status: {LockStatus}; population={Population}, newest join elapsed={NewestJoin}s, quiet threshold={Quiet}m",
            label,
            population.Count,
            population.NewestJoinElapsedSeconds?.ToString() ?? "unknown",
            config.InstanceLockQuietMinutes);
    }

    private void LogProgress(InstanceRotationState previousState, InstanceRotationFrame frame, DateTimeOffset now)
    {
        if (previousState != InstanceRotationState.AwaitingQuiescence
            && State == InstanceRotationState.AwaitingQuiescence)
        {
            logger.Info(
                "Instance rotation requested for {Territory}: trigger={Trigger}, remaining={Remaining}, population={Population}",
                stateMachine.TargetTerritory,
                stateMachine.Trigger,
                frame.DutyTimeRemaining?.ToString() ?? "unknown",
                frame.Population?.Count.ToString() ?? "unknown");
        }

        if (State != InstanceRotationState.AwaitingQuiescence)
        {
            lastWaitingReason = null;
            return;
        }

        string reason = frame.SuspendBlockReason ?? "automation busy";
        if (reason == lastWaitingReason && now < nextWaitingLogAt)
        {
            return;
        }

        logger.Info("Instance rotation waiting for quiescence: {Reason}", reason);
        lastWaitingReason = reason;
        nextWaitingLogAt = now + TimeSpan.FromSeconds(15);
    }

    private void Execute(InstanceRotationAction action, InstanceRotationFrame frame)
    {
        switch (action)
        {
            case InstanceRotationAction.Suspend:
                runtime.SuspendForInstanceRotation();
                if (frame.InOccultCrescent)
                {
                    logger.Info("Instance rotation started for {Territory}: {Trigger}", stateMachine.TargetTerritory, stateMachine.Trigger);
                }
                else
                {
                    logger.Info("Instance rotation observed departure before suspension; continuing to entry without another leave");
                }

                BocchiChat.Print(chat, uiConfig, translator.T(".automation.instance_rotation.leaving"));
                break;
            case InstanceRotationAction.Leave:
                if (!runtime.TryLeave(out string leaveDetail))
                {
                    Fail("exit_unavailable", leaveDetail);
                    return;
                }

                logger.Info("Instance rotation leave attempt {Attempt}", stateMachine.LeaveAttempts);
                break;
            case InstanceRotationAction.Enter:
                if (!runtime.TryEnter(stateMachine.TargetTerritory, out string entryDetail))
                {
                    Fail("entry_unavailable", entryDetail);
                    return;
                }

                entryQueueDiagnostics.NoteAttempt(stateMachine.TargetTerritory, entryDetail, DateTimeOffset.UtcNow);
                logger.Info("Instance rotation entry attempt {Attempt}", stateMachine.EntryAttempts);
                break;
            case InstanceRotationAction.Resume:
                runtime.ResumeFromInstanceRotation();
                logger.Info("Instance rotation resumed Illegal Mode in {Territory}", frame.TerritoryId);
                if (stateMachine.PopulationRotationAllowedAt is { } populationRetryAt)
                {
                    logger.Info("Next population-based rotation allowed at {AllowedAt}", populationRetryAt);
                }

                BocchiChat.Print(chat, uiConfig, translator.T(".automation.instance_rotation.resumed"));
                FailureReason = null;
                break;
            case InstanceRotationAction.Cancel:
                Fail(stateMachine.FailureReason ?? "cancelled");
                break;
        }
    }

    private void Fail(string reason, string? detail = null, Exception? exception = null)
    {
        FailureReason = reason;
        if (exception != null)
        {
            logger.Error(exception, "Instance rotation failed: {Reason}; {Detail}", reason, detail ?? "none");
        }
        else
        {
            logger.Warning("Instance rotation failed: {Reason}; {Detail}", reason, detail ?? "none");
        }

        try
        {
            runtime.CancelInstanceRotation();
        }
        catch (Exception cancelException)
        {
            logger.Error(cancelException, "Instance rotation cleanup failed after {Reason}", reason);
        }

        stateMachine.Fail(reason);
        BocchiChat.PrintError(chat, uiConfig, translator.T($".automation.instance_rotation.failures.{reason}"));
    }
}
