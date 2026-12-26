using BOCCHI.Automator.Services.PotTreasure;
using BOCCHI.Common.Data.Fates;
using BOCCHI.Common.Data.StateMemory;
using Ocelot.Chain;
using Xunit;

namespace BOCCHI.Tests;

public class PotChestFarmPolicyTests
{
    [Fact]
    public void MissingBuffDoesNotStartFarm()
    {
        Assert.False(PotChestFarmPolicy.CanStartFarm(false));
        Assert.True(PotChestFarmPolicy.CanStartFarm(true));
    }

    [Fact]
    public void EligibilityFallbackIsShort()
    {
        Assert.Equal(TimeSpan.FromSeconds(2), PotChestFarmPolicy.BuffWaitTimeout);
    }

    [Fact]
    public void PendingBuffWaitHoldsOnlyUntilTheTimeout()
    {
        PendingPotChestFarmMemory pending = new(new FateId(2072));
        DateTimeOffset started = DateTimeOffset.UtcNow;

        Assert.True(PotChestFarmPolicy.ShouldHoldPendingBuff(pending, hasBuff: false, started));
        Assert.Equal(started, pending.BuffWaitStartedUtc);
        Assert.True(PotChestFarmPolicy.ShouldHoldPendingBuff(
            pending,
            hasBuff: false,
            started + PotChestFarmPolicy.BuffWaitTimeout - TimeSpan.FromMilliseconds(1)));
        Assert.False(PotChestFarmPolicy.ShouldHoldPendingBuff(
            pending,
            hasBuff: false,
            started + PotChestFarmPolicy.BuffWaitTimeout));
        Assert.False(PotChestFarmPolicy.ShouldHoldPendingBuff(pending, hasBuff: true, started));
    }

    [Fact]
    public void OnlySuccessfulOpenChainMarksChestOpened()
    {
        PotChestFarmMemory failed = PotChestFarmMemory.CreateSmart(new FateId(2073));
        PotChestFarmPolicy.MarkOpenChainCompleted(failed, new ChainResult { State = ChainState.Error });
        Assert.False(failed.HasOpenedChest);
        Assert.False(failed.HoldingAfterBuffLoss);

        PotChestFarmMemory succeeded = PotChestFarmMemory.CreateSmart(new FateId(2073));
        PotChestFarmPolicy.MarkOpenChainCompleted(succeeded, new ChainResult { State = ChainState.Ok });
        Assert.True(succeeded.HasOpenedChest);
        Assert.True(succeeded.HoldingAfterBuffLoss);
    }

    [Fact]
    public void BonusOfferWaitRequiresOpenedChestAndExpiresQuickly()
    {
        PotChestFarmMemory farm = PotChestFarmMemory.CreateSmart(new FateId(2073));
        Assert.False(PotChestFarmPolicy.ShouldWaitForBonusOffer(farm, TimeSpan.Zero));

        farm.HasOpenedChest = true;
        Assert.True(PotChestFarmPolicy.ShouldWaitForBonusOffer(farm, TimeSpan.FromMilliseconds(1999)));
        Assert.False(PotChestFarmPolicy.ShouldWaitForBonusOffer(farm, TimeSpan.FromSeconds(2)));
        Assert.False(PotChestFarmPolicy.ShouldWaitForBonusOffer(farm, TimeSpan.FromSeconds(-1)));
    }
}
