namespace SR2MP.Components.UI;

internal sealed partial class MultiplayerUI
{
    private const float CoopUpdateWidth = 300f;
    private const float CoopUpdateHeight = 160f;

    /// <summary>
    /// A warning next to the Multiplayer window when a newer co-op build has been released (see
    /// CoopUpdater). It is part of the window, so F4 hides it with the rest; the button downloads the
    /// new DLL and restarts the game on it.
    /// </summary>
    private void DrawCoopUpdate()
    {
        var updateState = CoopUpdater.State;
        var release = CoopUpdater.Available;

        if (updateState == CoopUpdater.UpdateState.None || (release == null && updateState != CoopUpdater.UpdateState.Failed))
            return;

        var rect = new Rect(6 + WindowWidth + 6, 6, CoopUpdateWidth, CoopUpdateHeight);

        // Two boxes for a darker background than the default skin gives.
        GUI.Box(rect, string.Empty);
        GUI.Box(rect, string.Empty);
        GUI.Label(new Rect(rect.x + 10, rect.y + 4, rect.width - 20, 20), "<color=#ffd75e><b>Co-op update</b></color>");

        var text = updateState switch
        {
            CoopUpdater.UpdateState.Available =>
                $"Co-op build {release!.Build} is out (you have {CoopBuildInfo.Build}).\n" +
                "Players on different builds can't join each other.",
            CoopUpdater.UpdateState.Downloading => $"Downloading build {release!.Build}...",
            CoopUpdater.UpdateState.Restarting => "Installed. Restarting the game...",
            _ => $"<color=#ff6060>Update failed:</color> {CoopUpdater.Error}",
        };

        GUI.Label(new Rect(rect.x + 10, rect.y + 24, rect.width - 20, 80), text);

        if (release == null)
            return;

        var busy = updateState is CoopUpdater.UpdateState.Downloading or CoopUpdater.UpdateState.Restarting;
        var label = updateState == CoopUpdater.UpdateState.Failed ? "Try again" : "Update DLL and restart";

        var wasEnabled = GUI.enabled;
        GUI.enabled = !busy;
        if (GUI.Button(new Rect(rect.x + 10, rect.yMax - 10 - ButtonHeight - 18, rect.width - 20, ButtonHeight), label))
            CoopUpdater.StartUpdate();
        GUI.enabled = wasEnabled;

        GUI.Label(new Rect(rect.x + 10, rect.yMax - 24, rect.width - 20, 20), "<size=11>F4 hides this</size>");
    }
}
