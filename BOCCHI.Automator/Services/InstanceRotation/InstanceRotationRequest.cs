using BOCCHI.Treasure.Services;

namespace BOCCHI.Automator.Services.InstanceRotation;

public sealed class InstanceRotationRequest
{
    public bool IsPending { get; set; }
}

public static class InstanceRotationDrain
{
    public static bool HuntBlocks(ITreasureHunter hunter, bool rotationPending) =>
        hunter.Running
        && !(rotationPending && hunter.ManagedByIllegalModeFiller && hunter.Paused);

    public static bool StopPausedManagedHunt(ITreasureHunter hunter)
    {
        if (!hunter.ManagedByIllegalModeFiller || !hunter.Running || !hunter.Paused)
        {
            return false;
        }

        hunter.Toggle();
        return true;
    }
}
