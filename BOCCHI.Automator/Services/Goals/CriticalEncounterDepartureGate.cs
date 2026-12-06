using BOCCHI.Common.Data.CriticalEncounters;

namespace BOCCHI.Automator.Services.Goals;

public static class CriticalEncounterDepartureGate
{
    public static bool ShouldDepart(CriticalEncounter ce, int leadSeconds, Func<DateTimeOffset>? clock = null)
    {
        if (leadSeconds <= 0)
        {
            return true;
        }

        return ce.GetTimeUntilStart(clock) is not { } remaining
               || remaining <= TimeSpan.FromSeconds(leadSeconds);
    }
}
