using FFXIVClientStructs.FFXIV.Client.Game;
using Ocelot.Actions;

namespace BOCCHI.Common.Data.Aethernet;

public static class OccultReturn
{
    private const uint NotYetReady = 582;

    public static bool CanCast() => Status() == 0;

    // Planning can happen during a mount cast; both Return chains wait and retry the actual cast.
    public static bool CanCastSoon() => Status(checkCastingActive: false) is 0 or NotYetReady;

    private static unsafe uint Status(bool checkCastingActive = true)
    {
        ActionManager* actions = ActionManager.Instance();
        return actions == null
            ? uint.MaxValue
            : actions->GetActionStatus(Actions.Return.Type, Actions.Return.Id, checkCastingActive: checkCastingActive);
    }

    public static bool Cast() => Actions.Return.Cast();
}
