using SR2MP.Patches.UI;

namespace SR2MP.Components.UI;

internal sealed partial class MultiplayerUI
{
    // How long the banner turns red after a sleep was refused.
    private const float SleepWaitFlashSeconds = 1.5f;

    private GUIStyle? sleepWaitTitleStyle;
    private GUIStyle? sleepWaitBodyStyle;
    private List<string> sleepWaitMissing = new();

    /// <summary>
    /// A banner across the top of the ranch house menu while another player has not come in, since
    /// sleeping needs everyone there (see SleepTogether).
    /// </summary>
    private void DrawSleepWait()
    {
        if (Event.current.type == EventType.Layout)
        {
            try
            {
                sleepWaitMissing = IsInRanchHouse ? SleepTogether.GetMissingPlayers() : new List<string>();
            }
            catch
            {
                sleepWaitMissing = new List<string>();
            }
        }

        if (sleepWaitMissing.Count == 0)
            return;

        var scale = Mathf.Max(1f, Screen.height / 1080f);

        sleepWaitTitleStyle ??= MakeSleepWaitStyle(FontStyle.Bold);
        sleepWaitBodyStyle ??= MakeSleepWaitStyle(FontStyle.Normal);
        sleepWaitTitleStyle.fontSize = Mathf.RoundToInt(30 * scale);
        sleepWaitBodyStyle.fontSize = Mathf.RoundToInt(20 * scale);

        var flashing = UnityEngine.Time.unscaledTime - SleepTogether.LastBlockedAt < SleepWaitFlashSeconds;
        var titleColor = flashing ? "#ff6060" : "#ffd75e";

        var width = Mathf.Min(720 * scale, Screen.width - 40);
        var height = 110 * scale;
        var rect = new Rect((Screen.width - width) / 2f, 24 * scale, width, height);

        // Two boxes for a darker background than the default skin gives.
        GUI.Box(rect, string.Empty);
        GUI.Box(rect, string.Empty);

        var names = string.Join(", ", sleepWaitMissing);
        var verb = sleepWaitMissing.Count == 1 ? "has" : "have";

        GUI.Label(new Rect(rect.x, rect.y + 8 * scale, rect.width, 44 * scale),
            $"<color={titleColor}>Waiting on other players</color>", sleepWaitTitleStyle);
        GUI.Label(new Rect(rect.x + 16 * scale, rect.y + 52 * scale, rect.width - 32 * scale, 50 * scale),
            $"{names} {verb} to come into the ranch house before you can sleep.", sleepWaitBodyStyle);
    }

    private static GUIStyle MakeSleepWaitStyle(FontStyle fontStyle)
    {
        // The interop GUIStyle has no copy constructor, so build it up from an empty style.
        var style = new GUIStyle
        {
            alignment = TextAnchor.MiddleCenter,
            fontStyle = fontStyle,
            wordWrap = true,
            richText = true,
        };
        style.normal.textColor = Color.white;
        return style;
    }
}
