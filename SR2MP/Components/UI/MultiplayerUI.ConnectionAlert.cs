namespace SR2MP.Components.UI;

internal sealed partial class MultiplayerUI
{
    // A player whose game stopped answering stayed in the world as if nothing happened, and a
    // player who dropped out was announced only in the chat, which may be closed. Connection
    // trouble is now shown in a banner at the top of the screen, whatever else is open or hidden.
    private sealed class ConnectionAlert
    {
        public string Text = string.Empty;

        // While set, "{s}" in the text is replaced with the seconds since then.
        public long SinceTicks;

        // Shown until then; 0 means until it is cleared.
        public long UntilTicks;

        public bool IsProblem;
    }

    private static readonly object ConnectionAlertLock = new();
    private static readonly Dictionary<string, ConnectionAlert> ConnectionAlerts = new();
    private static readonly List<ConnectionAlert> ConnectionAlertsToDraw = new();

    private GUIStyle? connectionAlertStyle;

    /// <summary>
    /// Shows (or replaces) the banner with this key. Any thread.
    /// </summary>
    /// <param name="key">One banner per key, for example per player.</param>
    /// <param name="text">The text. "{s}" becomes the seconds since <paramref name="sinceTicks"/>.</param>
    /// <param name="problem">Still going on (orange) rather than a past event (red title).</param>
    /// <param name="seconds">How long to show it; 0 keeps it until <see cref="ClearConnectionAlert"/>.</param>
    /// <param name="sinceTicks">The <see cref="Environment.TickCount64"/> the problem started at.</param>
    internal static void ShowConnectionAlert(string key, string text, bool problem, double seconds = 0, long sinceTicks = 0)
    {
        var alert = new ConnectionAlert
        {
            Text = text,
            SinceTicks = sinceTicks,
            UntilTicks = seconds > 0 ? Environment.TickCount64 + (long)(seconds * 1000) : 0,
            IsProblem = problem
        };

        lock (ConnectionAlertLock)
            ConnectionAlerts[key] = alert;
    }

    /// <summary>
    /// Removes the banner with this key, if any. Any thread.
    /// </summary>
    internal static void ClearConnectionAlert(string key)
    {
        lock (ConnectionAlertLock)
            ConnectionAlerts.Remove(key);
    }

    /// <summary>
    /// Removes every banner, for a new session. Any thread.
    /// </summary>
    internal static void ClearConnectionAlerts()
    {
        lock (ConnectionAlertLock)
            ConnectionAlerts.Clear();
    }

    private void DrawConnectionAlerts()
    {
        var now = Environment.TickCount64;

        ConnectionAlertsToDraw.Clear();
        lock (ConnectionAlertLock)
        {
            if (ConnectionAlerts.Count == 0)
                return;

            List<string>? expired = null;
            foreach (var (key, alert) in ConnectionAlerts)
            {
                if (alert.UntilTicks != 0 && now >= alert.UntilTicks)
                    (expired ??= new List<string>()).Add(key);
                else
                    ConnectionAlertsToDraw.Add(alert);
            }

            if (expired != null)
                foreach (var key in expired)
                    ConnectionAlerts.Remove(key);
        }

        if (ConnectionAlertsToDraw.Count == 0)
            return;

        var scale = Mathf.Max(1f, Screen.height / 1080f);

        connectionAlertStyle ??= MakeSleepWaitStyle(FontStyle.Bold);
        connectionAlertStyle.fontSize = Mathf.RoundToInt(18 * scale);

        var width = Mathf.Min(760 * scale, Screen.width - 40);
        var height = 56 * scale;
        var y = 140 * scale;

        foreach (var alert in ConnectionAlertsToDraw)
        {
            var rect = new Rect((Screen.width - width) / 2f, y, width, height);

            // Two boxes for a darker background than the default skin gives.
            GUI.Box(rect, string.Empty);
            GUI.Box(rect, string.Empty);

            var text = alert.SinceTicks != 0
                ? alert.Text.Replace("{s}", Math.Max(0, (now - alert.SinceTicks) / 1000).ToString())
                : alert.Text;
            var color = alert.IsProblem ? "#ffa500" : "#ff6060";

            GUI.Label(new Rect(rect.x + 12 * scale, rect.y, rect.width - 24 * scale, rect.height),
                $"<color={color}>{text}</color>", connectionAlertStyle);

            y += height + 6 * scale;
        }
    }
}
