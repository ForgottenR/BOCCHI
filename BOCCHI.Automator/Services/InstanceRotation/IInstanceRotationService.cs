namespace BOCCHI.Automator.Services.InstanceRotation;

public interface IInstanceRotationService
{
    InstanceRotationState State { get; }

    InstanceRotationTrigger Trigger { get; }

    string? FailureReason { get; }

    TimeSpan? DutyTimeRemaining { get; }

    int? CurrentPopulation { get; }
}

public interface IInstanceRotationRuntime
{
    InstanceRotationFrame ReadFrame();

    void SuspendForInstanceRotation();

    void ResumeFromInstanceRotation();

    void CancelInstanceRotation();

    bool TryLeave(out string detail);

    bool TryEnter(uint territoryId, out string detail);
}
