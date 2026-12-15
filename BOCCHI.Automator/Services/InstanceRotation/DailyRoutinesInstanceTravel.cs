using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using Ocelot.Services.Logger;

namespace BOCCHI.Automator.Services.InstanceRotation;

public interface IInstanceTravel
{
    bool EntryReady { get; }

    bool TryEnter(uint territoryId, out string detail);

    bool TryLeave(out string detail);
}

public sealed class DailyRoutinesInstanceTravel(
    IDalamudPluginInterface plugin,
    ICommandManager commands,
    ILogger<DailyRoutinesInstanceTravel> logger
) : IInstanceTravel
{
    private const string AutoTalkSkip = "AutoTalkSkip";
    private const string FieldEntryCommand = "FieldEntryCommand";
    private const string AutoCommenceDuty = "AutoCommenceDuty";
    private const string LeaveDutyCommand = "LeaveDutyCommand";
    private const string InstantLeaveDuty = "InstantLeaveDuty";

    private readonly ICallGateSubscriber<string, bool?> isModuleEnabled =
        plugin.GetIpcSubscriber<string, bool?>("DailyRoutines.IsModuleEnabled");
    private readonly ICallGateSubscriber<string, bool, bool> loadModule =
        plugin.GetIpcSubscriber<string, bool, bool>("DailyRoutines.LoadModule");

    private DateTimeOffset nextEntryCheck;
    private DateTimeOffset nextLeaveCheck;
    private bool entryReady;
    private bool leaveReady;

    public bool EntryReady
    {
        get
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (now < nextEntryCheck)
            {
                return entryReady;
            }

            nextEntryCheck = now + TimeSpan.FromSeconds(2);
            bool talk = EnsureModule(AutoTalkSkip);
            bool entry = EnsureModule(FieldEntryCommand);
            bool commence = EnsureModule(AutoCommenceDuty);
            entryReady = talk && entry && commence && HasCommand("/pdrfe");
            return entryReady;
        }
    }

    public bool TryEnter(uint territoryId, out string detail)
    {
        string? command = territoryId switch
        {
            1252 => "/pdrfe ocs",
            1346 => "/pdrfe ocn",
            _ => null,
        };
        if (command == null)
        {
            detail = $"Unsupported Occult Crescent territory {territoryId}";
            return false;
        }

        if (!EntryReady)
        {
            detail = "Daily Routines field entry modules are unavailable";
            return false;
        }

        return Dispatch(command, out detail);
    }

    public bool TryLeave(out string detail)
    {
        if (HasCommand("/leaveduty"))
        {
            return Dispatch("/leaveduty", out detail);
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (now >= nextLeaveCheck)
        {
            nextLeaveCheck = now + TimeSpan.FromSeconds(2);
            leaveReady = EnsureLeaveModule() && HasCommand("/pdr");
        }

        if (!leaveReady)
        {
            detail = "Daily Routines leave duty is unavailable";
            return false;
        }

        return Dispatch("/pdr leaveduty", out detail);
    }

    private bool EnsureLeaveModule()
    {
        bool? current = ModuleState(LeaveDutyCommand);
        bool? legacy = ModuleState(InstantLeaveDuty);
        if (current == true || legacy == true)
        {
            return true;
        }

        if (current == false && RequestModule(LeaveDutyCommand))
        {
            return false;
        }

        if (legacy == false)
        {
            RequestModule(InstantLeaveDuty);
        }

        return false;
    }

    private bool EnsureModule(string name)
    {
        bool? state = ModuleState(name);
        if (state == true)
        {
            return true;
        }

        if (state == false)
        {
            RequestModule(name);
        }

        return false;
    }

    private bool? ModuleState(string name)
    {
        try
        {
            return isModuleEnabled.HasFunction ? isModuleEnabled.InvokeFunc(name) : null;
        }
        catch (Exception exception)
        {
            logger.Debug(exception, "Daily Routines module status failed: {Module}", name);
            return null;
        }
    }

    private bool RequestModule(string name)
    {
        try
        {
            return loadModule.HasFunction && loadModule.InvokeFunc(name, true);
        }
        catch (Exception exception)
        {
            logger.Warning(exception, "Daily Routines module load failed: {Module}", name);
            return false;
        }
    }

    private bool HasCommand(string command) =>
        commands.Commands.Keys.Any(key => string.Equals(key, command, StringComparison.OrdinalIgnoreCase));

    private bool Dispatch(string command, out string detail)
    {
        try
        {
            bool dispatched = commands.ProcessCommand(command);
            detail = dispatched ? $"Dispatched {command}" : $"Command rejected {command}";
            return dispatched;
        }
        catch (Exception exception)
        {
            logger.Warning(exception, "Instance travel command failed: {Command}", command);
            detail = exception.Message;
            return false;
        }
    }
}
