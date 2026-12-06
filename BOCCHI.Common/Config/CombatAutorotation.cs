using Ocelot.Config.Renderers.Enum;

namespace BOCCHI.Common.Config;

public enum CombatAutorotation
{
    None = 0,
    WrathCombo = 1,
    RotationSolverReborn = 2,
    BossMod = 3,
    BossModReborn = 4,
    WrathComboBmrNative = 5,
    RotationSolverRebornBmrNative = 6,
}

public class CombatAutorotationDisplay : IEnumDisplay<CombatAutorotation>
{
    public string Display(CombatAutorotation value) => value switch
    {
        CombatAutorotation.WrathCombo => "Wrath Combo + BOCCHI AI",
        CombatAutorotation.RotationSolverReborn => "Rotation Solver Reborn + BOCCHI AI",
        CombatAutorotation.BossMod => "BossMod rotation",
        CombatAutorotation.BossModReborn => "BossMod Reborn rotation",
        CombatAutorotation.WrathComboBmrNative => "Wrath Combo + BMR native AI",
        CombatAutorotation.RotationSolverRebornBmrNative => "Rotation Solver Reborn + BMR native AI",
        _ => "None",
    };
}

public static class CombatAutorotationExtensions
{
    public static bool UsesCombatAutomation(this CombatAutorotation value) =>
        value != CombatAutorotation.None;

    public static string? RequiredPlugin(this CombatAutorotation value) => value switch
    {
        CombatAutorotation.WrathCombo => "WrathCombo",
        CombatAutorotation.RotationSolverReborn => CombatPluginPresence.RotationSolver,
        CombatAutorotation.BossMod => "BossMod",
        CombatAutorotation.BossModReborn => "BossModReborn",
        CombatAutorotation.WrathComboBmrNative => "WrathCombo",
        CombatAutorotation.RotationSolverRebornBmrNative => CombatPluginPresence.RotationSolver,
        _ => null,
    };
}
