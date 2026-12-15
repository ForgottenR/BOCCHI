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
    IContentExit contentExit,
    ILogger<DailyRoutinesInstanceTravel> logger
) : IInstanceTravel
{
    private const string AutoTalkSkip = "AutoTalkSkip";
    private const string FieldEntryCommand = "FieldEntryCommand";
    private const string AutoCommenceDuty = "AutoCommenceDuty";

    private readonly ICallGateSubscriber<string, bool?> isModuleEnabled =
        plugin.GetIpcSubscriber<string, bool?>("DailyRoutines.IsModuleEnabled");
    private readonly ICallGateSubscriber<string, bool, bool> loadModule =
        plugin.GetIpcSubscriber<string, bool, bool>("DailyRoutines.LoadModule");

    private DateTimeOffset nextEntryCheck;
    private bool entryReady;
    private string? lastEntryReadiness;

    public bool EntryReady
    {
        get
        {
            if (entryReady && HasCommand("/pdrfe"))
            {
                return true;
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (now < nextEntryCheck)
            {
                return entryReady;
            }

            nextEntryCheck = now + TimeSpan.FromSeconds(2);
            bool talk = EnsureModule(AutoTalkSkip);
            bool entry = EnsureModule(FieldEntryCommand);
            bool commence = EnsureModule(AutoCommenceDuty);
            entryReady = HasCommand("/pdrfe");
            LogEntryReadiness(talk, entry, commence);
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
        try
        {
            if (!contentExit.CanLeave)
            {
                detail = "Current content cannot be left";
                return false;
            }

            contentExit.Leave();
            detail = "Dispatched native leave current content";
            return true;
        }
        catch (Exception exception)
        {
            logger.Warning(exception, "Native leave current content failed");
            detail = exception.Message;
            return false;
        }
    }

    private void LogEntryReadiness(bool talk, bool entry, bool commence)
    {
        string readiness = $"{talk}/{entry}/{commence}/{entryReady}";
        if (readiness == lastEntryReadiness)
        {
            return;
        }

        lastEntryReadiness = readiness;
        logger.Info(
            "Instance entry readiness: AutoTalkSkip={Talk}, FieldEntryCommand={Entry}, AutoCommenceDuty={Commence}, /pdrfe={Command}",
            talk,
            entry,
            commence,
            entryReady);
    }

    private bool EnsureModule(string name)
    {
        bool? state = ModuleState(name);
        if (state == true)
        {
            return true;
        }

        RequestModule(name);
        return ModuleState(name) == true;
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
