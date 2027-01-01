using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace BOCCHI.Common.Services.Paths;

public sealed unsafe class ManualMovementDetector(IGamepadState gamepad) : IManualMovementDetector
{
    private const float LeftStickDeadzone = 15f;

    public bool IsManualMovementActive()
    {
        if (IsDirectionKeyHeld() || InputManager.IsAutoRunning() || IsLeftStickTilted(gamepad.LeftStick))
        {
            return true;
        }

        InputManager* manager = InputManager.Instance();
        if (manager != null)
        {
            InputManager.MouseButtonHoldState held = manager->HeldMouseButtons;
            return held.HasFlag(InputManager.MouseButtonHoldState.Left) && held.HasFlag(InputManager.MouseButtonHoldState.Right);
        }

        return false;
    }

    internal static bool IsLeftStickTilted(System.Numerics.Vector2 leftStick) =>
        MathF.Abs(leftStick.X) > LeftStickDeadzone || MathF.Abs(leftStick.Y) > LeftStickDeadzone;

    private static bool IsDirectionKeyHeld()
    {
        UIInputData* ui = UIInputData.Instance();
        if (ui == null)
        {
            return false;
        }

        InputData* input = (InputData*)ui;
        return input->IsInputIdDown(InputId.MOVE_FORE)
            || input->IsInputIdDown(InputId.MOVE_BACK)
            || input->IsInputIdDown(InputId.MOVE_LEFT)
            || input->IsInputIdDown(InputId.MOVE_RIGHT)
            || input->IsInputIdDown(InputId.MOVE_STRIFE_L)
            || input->IsInputIdDown(InputId.MOVE_STRIFE_R);
    }
}
