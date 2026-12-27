using BOCCHI.Automator.Data;
using BOCCHI.Common.Config;
using BOCCHI.Common.Services;
using BOCCHI.Treasure.Services;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Ocelot.Ipc.Lifestream;
using Ocelot.Ipc.VNavmesh;
using Ocelot.Services.Logger;

namespace BOCCHI.Automator.Services.InstanceRotation;

public sealed class InstanceRotationRuntime(
    IAutomator automator,
    IAutomatorContext context,
    AutomatorConfig config,
    IClientState clientState,
    IObjectTable objects,
    ICondition conditions,
    IPlayerState playerState,
    IGameGui gameGui,
    IVNavmeshIpc vnav,
    ILifestreamIpc lifestream,
    IInstanceTravel travel,
    Func<ITreasureHunter> hunterFactory,
    ILogger<InstanceRotationRuntime> logger
) : IInstanceRotationRuntime
{
    private readonly InstancePopulationSampler population = new();
    private uint? previousPublicInstance;

    public InstanceRotationFrame ReadFrame()
    {
        uint territory = clientState.TerritoryType;
        bool inOccult = territory is 1252 or 1346;
        bool betweenAreas = conditions[ConditionFlag.BetweenAreas] || conditions[ConditionFlag.BetweenAreas51];
        bool enabled = config.AutoRotateInstance && context.IsIllegalMode;
        if (!enabled || !inOccult || betweenAreas)
        {
            population.Reset();
        }

        bool canSuspend = enabled && automator.CanSuspendForInstanceRotation;
        return new InstanceRotationFrame(
            context.IsIllegalMode,
            inOccult,
            territory,
            betweenAreas,
            canSuspend,
            enabled && automator.SuspendedForInstanceRotation && ReadyToResume(inOccult, betweenAreas),
            enabled && automator.SuspendedForInstanceRotation && travel.EntryReady,
            enabled && inOccult ? InstanceDutyTimer.Read(gameGui) : null,
            enabled && inOccult && !betweenAreas ? population.Sample(territory) : null,
            enabled && !canSuspend ? automator.InstanceRotationBlockReason : null);
    }

    public void SuspendForInstanceRotation()
    {
        previousPublicInstance = CurrentPublicInstance();
        if (InstanceRotationDrain.StopPausedManagedHunt(hunterFactory()))
        {
            logger.Info("Instance rotation stopped the paused Illegal Mode treasure hunt");
        }

        automator.SuspendForInstanceRotation();
    }

    public void ResumeFromInstanceRotation()
    {
        uint? current = CurrentPublicInstance();
        if (previousPublicInstance is { } previous && current is { } now)
        {
            logger.Info("Instance rotation public instance {Previous} → {Current}", previous, now);
        }

        previousPublicInstance = null;
        automator.ResumeFromInstanceRotation();
    }

    public void CancelInstanceRotation()
    {
        previousPublicInstance = null;
        automator.CancelInstanceRotation();
    }

    public bool TryLeave(out string detail) => travel.TryLeave(out detail);

    public bool TryEnter(uint territoryId, out string detail) => travel.TryEnter(territoryId, out detail);

    private bool ReadyToResume(bool inOccult, bool betweenAreas) =>
        inOccult
        && !betweenAreas
        && playerState.IsLoaded
        && objects.LocalPlayer is { IsDead: false }
        && OccultCrescentHelper.IsStateAvailable()
        && vnav.IsNavmeshReady()
        && !lifestream.IsBusy();

    private static unsafe uint? CurrentPublicInstance()
    {
        UIState* ui = UIState.Instance();
        if (ui == null)
        {
            return null;
        }

        uint instance = ui->PublicInstance.InstanceId;
        return instance == 0 ? null : instance;
    }
}

// Do not use FFXIVClientStructs' InfoProxyContentMember.ContentMemberData here: its field names are mislabelled
// in CS (PR #1865, still unfixed in aers/ottercorp). Verified against live CN client process memory on 2026-12-30:
//   - Offset 0x0 (named EntityId in CS) is the member's Unix join timestamp in seconds (constant per member).
//   - Offset 0x4 (named TimeElapsedSeconds) is the member's remaining duty seconds, counting down at 1s/s.
//   - All rows satisfy (now - field0) + field1 ~= 10820 (10800s duty length + small constant clock/packet offset).
//   - Offset 0x8 (named Location/TerritoryType in CS) held values like 23..40, not TerritoryType; left undeclared.
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit, Size = 16)]
public struct ContentMemberEntryLayout
{
    [System.Runtime.InteropServices.FieldOffset(0x0)] public uint JoinTimestampUnixSeconds;

    [System.Runtime.InteropServices.FieldOffset(0x4)] public uint RemainingDutySeconds;
}

public sealed unsafe class InstancePopulationSampler
{
    private uint territory;
    private DateTimeOffset nextRequestAt;
    private DateTimeOffset? sampleAt;
    private long sequence;

    public InstancePopulationSample? Current { get; private set; }

    public void Reset()
    {
        territory = 0;
        Current = null;
        sequence = 0;
        nextRequestAt = default;
        sampleAt = null;
    }

    public InstancePopulationSample? Sample(uint currentTerritory)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (territory != currentTerritory)
        {
            territory = currentTerritory;
            Current = null;
            sequence = 0;
            nextRequestAt = default;
            sampleAt = null;
        }

        if (sampleAt is { } due && now >= due)
        {
            sampleAt = null;
            (int count, uint? newestJoinElapsedSeconds) = ReadPopulation();
            if (count > 0)
            {
                Current = new InstancePopulationSample(count, ++sequence, newestJoinElapsedSeconds);
            }
        }

        if (now >= nextRequestAt && TryRequestPopulation())
        {
            sampleAt = now + TimeSpan.FromSeconds(2);
            nextRequestAt = now + TimeSpan.FromSeconds(10);
        }

        return Current;
    }

    private const int MemberDataFieldOffset = 0xD0;
    private const int MaxMemberEntries = 200;

    private const long MinPlausibleUnixJoinSeconds = 1_600_000_000L;

    public static uint? ComputeNewestJoinElapsedSeconds(ReadOnlySpan<ContentMemberEntryLayout> entries, long nowUnixSeconds)
    {
        long maxJoinTimestamp = 0;
        foreach (ContentMemberEntryLayout entry in entries)
        {
            long joinTimestamp = entry.JoinTimestampUnixSeconds;
            if (joinTimestamp < MinPlausibleUnixJoinSeconds || joinTimestamp > nowUnixSeconds + 300)
            {
                continue;
            }

            if (joinTimestamp > maxJoinTimestamp)
            {
                maxJoinTimestamp = joinTimestamp;
            }
        }

        if (maxJoinTimestamp == 0)
        {
            return null;
        }

        return (uint)Math.Max(0, nowUnixSeconds - maxJoinTimestamp);
    }

    private static (int Count, uint? NewestJoinElapsedSeconds) ReadPopulation()
    {
        InfoProxyContentMember* proxy = InfoProxyContentMember.Instance();
        if (proxy == null)
        {
            return (0, null);
        }

        int count = Math.Clamp((int)proxy->EntryCount, 0, MaxMemberEntries);
        if (count == 0)
        {
            return (0, null);
        }

        ContentMemberEntryLayout* entries = (ContentMemberEntryLayout*)((byte*)proxy + MemberDataFieldOffset);
        long nowUnixSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        uint? newestAge = ComputeNewestJoinElapsedSeconds(new ReadOnlySpan<ContentMemberEntryLayout>(entries, count), nowUnixSeconds);
        return (count, newestAge);
    }

    private static bool TryRequestPopulation()
    {
        AgentModule* agentModule = AgentModule.Instance();
        InfoProxyContentMember* proxy = InfoProxyContentMember.Instance();
        if (agentModule == null || proxy == null)
        {
            return false;
        }

        AgentInterface* agent = agentModule->GetAgentByInternalId(AgentId.ContentMemberList);
        if (agent == null || agent->IsAgentActive())
        {
            return false;
        }

        AtkValue returnValue = default;
        AtkValue argument = default;
        argument.SetInt(1);
        agent->ReceiveEvent(&returnValue, &argument, 1, 0);
        return true;
    }
}
