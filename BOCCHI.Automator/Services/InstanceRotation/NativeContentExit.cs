using FFXIVClientStructs.FFXIV.Client.Game.Event;

namespace BOCCHI.Automator.Services.InstanceRotation;

public interface IContentExit
{
    bool CanLeave { get; }

    void Leave();
}

public sealed unsafe class NativeContentExit : IContentExit
{
    public bool CanLeave => EventFramework.CanLeaveCurrentContent();

    public void Leave() => EventFramework.LeaveCurrentContent(false);
}
