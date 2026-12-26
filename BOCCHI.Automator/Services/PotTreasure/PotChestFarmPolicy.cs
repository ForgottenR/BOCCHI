using BOCCHI.Common.Data.StateMemory;
using Ocelot.Chain;

namespace BOCCHI.Automator.Services.PotTreasure;

public static class PotChestFarmPolicy
{
    public static readonly TimeSpan BuffWaitTimeout = TimeSpan.FromSeconds(2);

    public static readonly TimeSpan BonusOfferWait = TimeSpan.FromSeconds(2);

    public static readonly TimeSpan RevealSpawnGrace = TimeSpan.FromSeconds(5);

    public static bool CanStartFarm(bool hasBuff) => hasBuff;

    public static bool ShouldHoldPendingBuff(PendingPotChestFarmMemory pending, bool hasBuff, DateTimeOffset now)
    {
        if (hasBuff)
        {
            return false;
        }

        if (pending.BuffWaitStartedUtc == DateTimeOffset.MinValue)
        {
            pending.BuffWaitStartedUtc = now;
            return true;
        }

        return now - pending.BuffWaitStartedUtc < BuffWaitTimeout;
    }

    public static void MarkOpenChainCompleted(PotChestFarmMemory farm, ChainResult result)
    {
        if (!result.IsSuccess)
        {
            return;
        }

        farm.HasOpenedChest = true;
        farm.HoldingAfterBuffLoss = true;
    }

    public static bool ShouldWaitForBonusOffer(PotChestFarmMemory farm, TimeSpan elapsed) =>
        farm.HasOpenedChest && elapsed >= TimeSpan.Zero && elapsed < BonusOfferWait;
}
