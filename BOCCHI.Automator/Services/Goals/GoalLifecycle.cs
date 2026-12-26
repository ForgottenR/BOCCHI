using BOCCHI.Common.Data.Goals;
using BOCCHI.Common.Data.StateMemory;
using BOCCHI.Common.Services;

namespace BOCCHI.Automator.Services.Goals;

public sealed record GoalEndedEvent(IGoal Goal, GoalEndReason Reason);

public sealed class GoalOutcomeQueueMemory
{
    public Queue<GoalEndedEvent> Events { get; } = new();
}

public static class GoalLifecycle
{
    public static void End(IAutomatorMemory memory, GoalEndReason reason)
    {
        if (memory.TryRemember<GoalMemory>(out GoalMemory current))
        {
            if (!memory.TryRemember<GoalOutcomeQueueMemory>(out GoalOutcomeQueueMemory queue))
            {
                queue = new GoalOutcomeQueueMemory();
                memory.TryAdd(queue);
            }

            queue.Events.Enqueue(new GoalEndedEvent(current.Goal, reason));
        }

        ClearTravelGoal(memory);
    }

    public static bool ConsumeCompletedGoal(IAutomatorMemory memory)
    {
        if (!memory.TryRemember<GoalOutcomeQueueMemory>(out GoalOutcomeQueueMemory queue))
        {
            return false;
        }

        bool completed = false;
        while (queue.Events.Count > 0)
        {
            completed |= queue.Events.Dequeue().Reason == GoalEndReason.Completed;
        }

        return completed;
    }

    private static void ClearTravelGoal(IAutomatorMemory memory)
    {
        memory.Forget<GoalMemory>();
        memory.Forget<GoalPathStepMemory>();
        memory.Forget<BaseTeleportDelayMemory>();
        memory.Forget<ReturningStateMemory>();
    }
}
