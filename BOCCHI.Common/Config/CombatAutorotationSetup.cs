using Dalamud.Plugin.Services;
using Ocelot.Ipc.RotationSolverReborn;
using Ocelot.Rotation.Services;
using Ocelot.Services.PluginStatus;
using Ocelot.Services.Translation;

namespace BOCCHI.Common.Config;

public static class CombatAutorotationSetup
{
    public static CombatRotationRecipe ToRecipe(AutomatorConfig config) => config.CombatAutorotation switch
    {
        CombatAutorotation.WrathCombo => new(
            JobRotationBackendKind.Wrath,
            CombatAiKind.MiscAi,
            ManualTargeting: true,
            DisabledOccultOptions: [.. config.DisabledWrathOccultOptions]),
        CombatAutorotation.RotationSolverReborn => new(
            JobRotationBackendKind.RotationSolverReborn,
            CombatAiKind.MiscAi,
            ManualTargeting: true),
        CombatAutorotation.BossMod => new(JobRotationBackendKind.BossMod, CombatAiKind.None),
        CombatAutorotation.BossModReborn => new(JobRotationBackendKind.BossModReborn, CombatAiKind.None),
        CombatAutorotation.WrathComboBmrNative => new(
            JobRotationBackendKind.Wrath,
            CombatAiKind.BmrNative,
            ManualTargeting: true,
            DisabledOccultOptions: [.. config.DisabledWrathOccultOptions]),
        CombatAutorotation.RotationSolverRebornBmrNative => new(
            JobRotationBackendKind.RotationSolverReborn,
            CombatAiKind.BmrNative,
            ManualTargeting: true),
        _ => CombatRotationRecipe.None,
    };

    public static bool ValidatePlugins(
        CombatAutorotation value,
        IPluginStatus pluginStatus,
        IRotationSolverRebornIpc rsr,
        Action<string, (string key, object value)[]> printError)
    {
        switch (value)
        {
            case CombatAutorotation.WrathComboBmrNative:
                if (!pluginStatus.IsLoaded(JobRotationBackendKeys.Wrath))
                {
                    printError("Combat rotation needs Wrath Combo, but that plugin is not loaded.");
                    return false;
                }

                return ValidateNativeBmr(pluginStatus, printError);

            case CombatAutorotation.RotationSolverRebornBmrNative:
                if (!CombatPluginPresence.RotationSolverReborn(pluginStatus, rsr))
                {
                    printError("Combat rotation needs Rotation Solver Reborn, but that plugin is not loaded.");
                    return false;
                }

                return ValidateNativeBmr(pluginStatus, printError);

            case CombatAutorotation.WrathCombo:
                if (!pluginStatus.IsLoaded(JobRotationBackendKeys.Wrath))
                {
                    printError("needs_plugin", [("plugin", "Wrath Combo")]);
                    return false;
                }

                WarnIfBossModMissing(pluginStatus, printError);
                return true;

            case CombatAutorotation.RotationSolverReborn:
                if (!CombatPluginPresence.RotationSolverReborn(pluginStatus, rsr))
                {
                    printError("needs_plugin", [("plugin", "Rotation Solver Reborn")]);
                    return false;
                }

                WarnIfBossModMissing(pluginStatus, printError);
                return true;

            case CombatAutorotation.BossMod:
                return ValidateBossModFork(
                    pluginStatus,
                    printError,
                    required: JobRotationBackendKeys.BossMod,
                    other: JobRotationBackendKeys.BossModReborn,
                    requiredLabel: "BossMod",
                    otherLabel: "BossMod Reborn");

            case CombatAutorotation.BossModReborn:
                return ValidateBossModFork(
                    pluginStatus,
                    printError,
                    required: JobRotationBackendKeys.BossModReborn,
                    other: JobRotationBackendKeys.BossMod,
                    requiredLabel: "BossMod Reborn",
                    otherLabel: "BossMod");

            default:
                return false;
        }
    }

    public static void PrintError(IChatGui chat, UIConfig ui, ITranslator translator, string key, (string key, object value)[] args) =>
        BocchiChat.PrintError(chat, ui, translator.T($"windows.main.automation.combat_setup.{key}", args));

    private static bool ValidateBossModFork(
        IPluginStatus pluginStatus,
        Action<string, (string key, object value)[]> printError,
        string required,
        string other,
        string requiredLabel,
        string otherLabel)
    {
        if (pluginStatus.IsLoaded(required))
        {
            return true;
        }

        if (pluginStatus.IsLoaded(other))
        {
            printError("wrong_fork", [("wanted", requiredLabel), ("loaded", otherLabel)]);
        }
        else
        {
            printError("needs_plugin", [("plugin", requiredLabel)]);
        }

        return false;
    }

    private static bool ValidateNativeBmr(IPluginStatus pluginStatus, Action<string, (string key, object value)[]> printError)
    {
        if (pluginStatus.IsLoaded(JobRotationBackendKeys.BossModReborn))
        {
            return true;
        }

        printError("needs_plugin", [("plugin", "BossMod Reborn")]);
        return false;
    }

    private static void WarnIfBossModMissing(IPluginStatus pluginStatus, Action<string, (string key, object value)[]> printError)
    {
        if (!pluginStatus.IsLoaded(JobRotationBackendKeys.BossMod)
            && !pluginStatus.IsLoaded(JobRotationBackendKeys.BossModReborn))
        {
            printError("no_boss_mod", []);
        }
    }
}
