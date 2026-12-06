namespace BOCCHI.Automator.Services.Paths;

public static class RouteCostDecision
{
    public static bool PreferReturn(float directCost, float returnCost)
    {
        if (float.IsPositiveInfinity(directCost) && float.IsPositiveInfinity(returnCost))
        {
            return false;
        }

        if (float.IsPositiveInfinity(directCost))
        {
            return true;
        }

        if (float.IsPositiveInfinity(returnCost))
        {
            return false;
        }

        return returnCost < directCost;
    }
}
