using System.Globalization;
using System.Text.RegularExpressions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace BOCCHI.Automator.Services.InstanceRotation;

public static partial class InstanceDutyTimer
{
    [GeneratedRegex(@"(?<!\d)(\d{1,3}):([0-5]\d)(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex TimerPattern();

    public static unsafe TimeSpan? Read(IGameGui gameGui)
    {
        var framework = EventFramework.Instance();
        if (framework != null)
        {
            var director = framework->GetContentDirector();
            if (director != null)
            {
                float seconds = director->ContentTimeLeft;
                if (float.IsFinite(seconds) && seconds > 0)
                {
                    TimeSpan remaining = TimeSpan.FromSeconds(seconds);
                    if (remaining <= InstanceRotationTiming.OccultCrescentDuration)
                    {
                        return remaining;
                    }
                }
            }
        }

        var addon = gameGui.GetAddonByName<AddonToDoList>("_ToDoList");
        if (addon != null && addon->DutyTimerTextNode != null
            && TryParse(addon->DutyTimerTextNode->NodeText.ToString(), out TimeSpan parsed))
        {
            return parsed;
        }

        return null;
    }

    public static bool TryParse(string? text, out TimeSpan remaining)
    {
        remaining = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        Match match = TimerPattern().Match(text);
        if (!match.Success
            || !int.TryParse(match.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int minutes)
            || !int.TryParse(match.Groups[2].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int seconds))
        {
            return false;
        }

        remaining = TimeSpan.FromMinutes(minutes) + TimeSpan.FromSeconds(seconds);
        return remaining > TimeSpan.Zero && remaining <= InstanceRotationTiming.OccultCrescentDuration;
    }
}
