using BOCCHI.Common.Data.Aethernet;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;

namespace BOCCHI.Automator.Services.Paths;

public interface IReturnReadiness
{
    bool CanCastSoon();

    bool CanPlanReturn();
}

public sealed class OccultReturnReadiness(ICondition conditions) : IReturnReadiness
{
    public bool CanCastSoon() => OccultReturn.CanCastSoon();

    public bool CanPlanReturn() => CanPlanReturn(conditions[ConditionFlag.InCombat], CanCastSoon);

    internal static bool CanPlanReturn(bool inCombat, Func<bool> canCastSoon) => !inCombat && canCastSoon();
}
