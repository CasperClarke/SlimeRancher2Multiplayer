using HarmonyLib;
using Il2CppMonomiPark.SlimeRancher.UI;
using Il2CppMonomiPark.SlimeRancher.UI.RanchHouse;

namespace SR2MP.Patches.UI;

/// <summary>
/// Sleeping (any time skip from the ranch house) needs every player in the ranch house.
///
/// In single player nothing runs far from the ranch house while the player sleeps, so the Tarr that
/// come out at night never spawn there, and the ones already out leave a little after dawn. A player
/// who stayed outside kept their area running through the whole time skip: Tarr kept spawning and
/// multiplying all night and were all still there in the morning. With everyone in the house the
/// wilds stay unloaded during the skip, as in single player, and nobody has time jump on them.
///
/// While someone is missing, the sleep entries in the menu are dimmed and MultiplayerUI shows a
/// "Waiting on other players" banner (see MultiplayerUI.SleepWait).
/// </summary>
[HarmonyPatch(typeof(RanchHouseUI), nameof(RanchHouseUI.HandleSleepRequested))]
internal static class SleepTogether
{
    /// <summary> When a sleep was last refused, so the banner can flash. </summary>
    public static float LastBlockedAt { get; private set; } = -100f;

    public static bool IsMultiplayer => Main.Server.IsRunning || Main.Client.IsConnected;

    /// <summary> Names of the other players who are not in the ranch house. Empty outside multiplayer. </summary>
    public static List<string> GetMissingPlayers()
    {
        if (!IsMultiplayer)
            return new List<string>();

        return PlayerManager.GetAllPlayers()
            .Where(player => player.PlayerId != LocalID && !player.InRanchHouse)
            .Select(player => string.IsNullOrEmpty(player.Username) ? player.PlayerId : player.Username)
            .ToList();
    }

    public static bool Prefix(RanchHouseSleepType type)
    {
        if (!IsMultiplayer || type == RanchHouseSleepType.NONE)
            return true;

        try
        {
            var missing = GetMissingPlayers();
            if (missing.Count == 0)
                return true;

            LastBlockedAt = UnityEngine.Time.unscaledTime;
            SrLogger.LogMessage($"Sleep refused, waiting for: {string.Join(", ", missing)}");
            return false;
        }
        catch (Exception ex)
        {
            // Never leave a player unable to sleep because of this check.
            SrLogger.LogWarning($"Could not check whether everyone is in the ranch house: {ex.Message}");
            return true;
        }
    }
}

/// <summary>
/// Dims the sleep entries of the ranch house menu while another player is not in the ranch house.
/// </summary>
[HarmonyPatch(typeof(RanchHouseUI), nameof(RanchHouseUI.Update))]
internal static class SleepTogetherDimButtons
{
    private const float DimmedAlpha = 0.35f;

    private static bool dimmed;
    private static bool failed;

    public static void Postfix(RanchHouseUI __instance)
    {
        if (failed)
            return;

        try
        {
            var waiting = SleepTogether.GetMissingPlayers().Count > 0;

            // Only touch the entries while dimming, and once more to undo it.
            if (!waiting && !dimmed)
                return;

            SetSleepEntriesAlpha(__instance, waiting ? DimmedAlpha : 1f);
            dimmed = waiting;
        }
        catch (Exception ex)
        {
            // The banner still explains why sleeping does nothing, so stop trying rather than spam the log.
            failed = true;
            SrLogger.LogWarning($"Could not dim the ranch house sleep buttons: {ex.Message}");
        }
    }

    private static void SetSleepEntriesAlpha(RanchHouseUI ui, float alpha)
    {
        var menuRoot = ui._menuRoot;
        var items = menuRoot?._viewModel?._items;
        var listView = menuRoot?._listView?.Interface;
        if (items == null || listView == null)
            return;

        for (var i = 0; i < items.Count; i++)
        {
            if (items[i]?.TryCast<RanchHouseSleepItemViewModel>() == null)
                continue;

            var entry = listView.TryGetChildEntryAtDataIndex(i);
            if (!entry)
                continue;

            var group = entry.GetComponent<CanvasGroup>();
            if (!group)
            {
                if (alpha >= 1f)
                    continue;
                group = entry.gameObject.AddComponent<CanvasGroup>();
            }

            group.alpha = alpha;
        }
    }
}
