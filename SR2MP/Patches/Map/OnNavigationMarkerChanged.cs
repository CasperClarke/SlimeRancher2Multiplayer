using HarmonyLib;
using Il2CppMonomiPark.SlimeRancher.Map;
using SR2MP.Packets.World;

namespace SR2MP.Patches.Map;

internal static class NavigationMarkerSync
{
    private static MapNavigationMarkerData? Data =>
        SceneContext.Instance && SceneContext.Instance.MapDirector
            ? SceneContext.Instance.MapDirector._navigationMarkerData
            : null;

    internal static NavigationMarkerPacket CreatePacket()
    {
        var data = Data;
        if (data == null || !data.IsMapMarkerActive || !data.PlacedOnMap)
            return new NavigationMarkerPacket();

        return new NavigationMarkerPacket
        {
            Active = true,
            Position = data.MapPosition,
            MapName = data.PlacedOnMap.name
        };
    }

    /// <summary>Applies another player's marker. Sets HandlingPacket itself.</summary>
    internal static void Apply(NavigationMarkerPacket packet)
    {
        var director = SceneContext.Instance ? SceneContext.Instance.MapDirector : null;
        if (!director)
            return;

        HandlingPacket = true;
        try
        {
            // Clearing first means placing never toggles an existing marker off.
            director!.ClearPlayerNavigationMarker();

            if (!packet.Active)
                return;

            var map = Resources.FindObjectsOfTypeAll<MapDefinition>().FirstOrDefault(m => m.name == packet.MapName);
            if (!map)
            {
                SrLogger.LogDebug($"Unknown map '{packet.MapName}' for a shared map marker");
                return;
            }

            director.SetPlayerNavigationMarker(packet.Position, map, 0f);
        }
        finally
        {
            HandlingPacket = false;
        }
    }

    internal static void SendCurrent()
    {
        if (HandlingPacket)
            return;

        if (!Main.Server.IsRunning && !Main.Client.IsJoined)
            return;

        try
        {
            Main.SendToAllOrServer(CreatePacket());
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Failed to send map marker: {ex.Message}");
        }
    }
}

[HarmonyPatch(typeof(MapDirector), nameof(MapDirector.SetPlayerNavigationMarker))]
internal static class OnNavigationMarkerSet
{
    public static void Postfix() => NavigationMarkerSync.SendCurrent();
}

[HarmonyPatch(typeof(MapDirector), nameof(MapDirector.ClearPlayerNavigationMarker))]
internal static class OnNavigationMarkerCleared
{
    public static void Postfix() => NavigationMarkerSync.SendCurrent();
}
