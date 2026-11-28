using HarmonyLib;
using Il2CppMonomiPark.SlimeRancher.DataModel;
using Il2CppMonomiPark.SlimeRancher.UI.Themes;
using SR2MP.Packets.Sanctuary;

namespace SR2MP.Patches.Sanctuary;

/// <summary>
/// Decorated rooms: which theme each room uses, and which themes have been unlocked,
/// are shared world state, so they are mirrored to every player.
/// </summary>
internal static class SanctuarySync
{
    private static readonly Dictionary<string, ThemeDefinition> ThemesById = new();

    internal static bool InSession => Main.Server.IsRunning || Main.Client.IsConnected;

    internal static string GetThemeId(ThemeDefinition? theme) =>
        theme ? theme!.ReferenceId ?? string.Empty : string.Empty;

    internal static ThemeDefinition? FindTheme(string themeId)
    {
        if (string.IsNullOrEmpty(themeId))
            return null;

        if (ThemesById.TryGetValue(themeId, out var cached) && cached)
            return cached;

        ThemesById.Clear();
        foreach (var theme in Resources.FindObjectsOfTypeAll<ThemeDefinition>())
        {
            var id = GetThemeId(theme);
            if (!string.IsNullOrEmpty(id))
                ThemesById[id] = theme;
        }

        return ThemesById.TryGetValue(themeId, out var found) ? found : null;
    }

    internal static SanctuaryThemeInventoryModel? ThemeInventory =>
        SceneContext.Instance?.PlayerState?._model?.SanctuaryThemeInventory;
}

[HarmonyPatch(typeof(SanctuaryThemeInventoryModel), nameof(SanctuaryThemeInventoryModel.SetThemeOwned))]
internal static class OnSanctuaryThemeOwned
{
    public static void Prefix(SanctuaryThemeInventoryModel __instance, ThemeDefinition themeDefinition, out bool __state)
    {
        __state = false;
        try { __state = __instance.IsThemeOwned(themeDefinition); }
        catch { /* treat as not owned */ }
    }

    public static void Postfix(ThemeDefinition themeDefinition, bool __state)
    {
        if (!__state)
            SanctuaryThemeOwnership.Send(themeDefinition, true);
    }
}

[HarmonyPatch(typeof(SanctuaryThemeInventoryModel), nameof(SanctuaryThemeInventoryModel.SetThemeUnowned))]
internal static class OnSanctuaryThemeUnowned
{
    public static void Prefix(SanctuaryThemeInventoryModel __instance, ThemeDefinition themeDefinition, out bool __state)
    {
        __state = true;
        try { __state = __instance.IsThemeOwned(themeDefinition); }
        catch { /* treat as owned */ }
    }

    public static void Postfix(ThemeDefinition themeDefinition, bool __state)
    {
        if (__state)
            SanctuaryThemeOwnership.Send(themeDefinition, false);
    }
}

internal static class SanctuaryThemeOwnership
{
    internal static void Send(ThemeDefinition theme, bool owned)
    {
        if (!SanctuarySync.InSession || HandlingPacket)
            return;

        try
        {
            var themeId = SanctuarySync.GetThemeId(theme);
            if (string.IsNullOrEmpty(themeId))
                return;

            Main.SendToAllOrServer(new SanctuaryThemeOwnedPacket
            {
                ThemeId = themeId,
                Owned = owned
            });
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Failed to send room theme unlock: {ex.Message}");
        }
    }
}
