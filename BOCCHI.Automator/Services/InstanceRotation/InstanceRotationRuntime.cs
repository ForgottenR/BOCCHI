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
            int count = ReadPopulation();
            if (count > 0)
            {
                Current = new InstancePopulationSample(count, ++sequence);
            }
        }

        if (now >= nextRequestAt && TryRequestPopulation())
        {
            sampleAt = now + TimeSpan.FromSeconds(2);
            nextRequestAt = now + TimeSpan.FromSeconds(10);
        }

        return Current;
    }

    private static int ReadPopulation()
    {
        InfoProxyContentMember* proxy = InfoProxyContentMember.Instance();
        return proxy == null ? 0 : checked((int)proxy->EntryCount);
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
