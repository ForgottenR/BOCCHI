using BOCCHI.Common.Data.Goals;

namespace BOCCHI.Automator.Services.Goals;

public enum GoalEndReason
{
    None,
    Completed,
    Superseded,
    Failed,
    Cancelled,
}

public readonly record struct GoalValidationResult(bool IsValid, GoalEndReason EndReason)
{
    public static GoalValidationResult Valid() => new(true, GoalEndReason.None);

    public static GoalValidationResult Invalid(GoalEndReason reason) => new(false, reason);
}

public interface IGoalValidator
{
    GoalValidationResult Validate(IGoal goal);
}
