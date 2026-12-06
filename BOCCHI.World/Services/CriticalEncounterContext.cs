using BOCCHI.Common.Data.CriticalEncounters;
using BOCCHI.Common.Data.Zones;
using BOCCHI.Common.Services;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using ECommons.GameFunctions;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using Ocelot.Extensions;

namespace BOCCHI.CriticalEncounters.Services;

public class CriticalEncounterContext
(
    IObjectTable objects,
    ICriticalEncounterRepository repository
) : ICriticalEncounterContext
{
    public bool IsInCriticalEncounter() => GetCriticalEncounterId() != null;

    public bool IsRegisteredOrInCriticalEncounter() => TryGetParticipatingCriticalEncounterId(out _);

    public CriticalEncounterId? GetRegisteredOrActiveCriticalEncounterId() =>
        TryGetParticipatingCriticalEncounterId(out CriticalEncounterId id) ? id : null;

    public CriticalEncounterId? GetCriticalEncounterId()
    {
        if (!TryGetParticipatingCriticalEncounterId(out CriticalEncounterId id, battleOnly: true))
        {
            return null;
        }

        return id;
    }

    private const float MaxParticipationDistance = 150f;

    private unsafe bool TryGetParticipatingCriticalEncounterId(
        out CriticalEncounterId id,
        bool battleOnly = false)
    {
        id = default;
        if (objects.LocalPlayer is not { } player)
        {
            return false;
        }

        DynamicEventContainer* container = DynamicEventContainer.GetInstance();
        if (container == null || container->CurrentEventId == 0)
        {
            return false;
        }

        id = new CriticalEncounterId(container->CurrentEventId);
        CriticalEncounterId matched = id;
        CriticalEncounter? ce = repository.SnapshotWithoutForkedTower().FirstOrDefault(c => c.Id == matched);
        if (ce == null)
        {
            return false;
        }

        if (Math.Min(player.Position.Distance2D(ce.Position), player.Position.Distance2D(ce.RegistrationCenter)) > MaxParticipationDistance)
        {
            return false;
        }

        if (battleOnly)
        {
            return ce.IsActive();
        }

        return ce.IsPreparing() || ce.IsActive();
    }

    public IEnumerable<IBattleNpc> GetTargets()
    {
        CriticalEncounterId? id = GetCriticalEncounterId();
        return id == null ? [] : GetTargetsFor(id.Value);
    }

    public IEnumerable<IBattleNpc> GetTargetsFor(CriticalEncounterId id)
    {
        if (objects.LocalPlayer is not { } player)
        {
            return [];
        }

        return EnumerateEncounterEnemies(id).OrderBy(o => o.Position.Distance2D(player.Position));
    }

    public bool HasEncounterEnemies(CriticalEncounterId id) => EnumerateEncounterEnemies(id).Any();

    private IEnumerable<IBattleNpc> EnumerateEncounterEnemies(CriticalEncounterId id)
    {
        CriticalEncounter? encounter = repository.SnapshotWithoutForkedTower().FirstOrDefault(c => c.Id == id);
        if (encounter == null)
        {
            return [];
        }

        return objects.OfType<IBattleNpc>()
            .Where(obj => IsEligibleTarget(encounter, obj))
            .Where(o => o.IsHostile());
    }

    public static bool IsEligibleTarget(CriticalEncounter encounter, IBattleNpc npc) =>
        npc is { IsDead: false, IsTargetable: true, SubKind: (byte)BattleNpcSubKind.Combatant }
        && NavigationConstants.IsInsideCriticalEncounterRegistrationArea(
            encounter.RegistrationCenter,
            encounter.Radius,
            encounter.AreaShape,
            npc.Position);
}
