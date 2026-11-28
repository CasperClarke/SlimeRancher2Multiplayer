using HarmonyLib;

namespace SR2MP.Patches.World;

/// <summary>
/// Wild slimes and animals. Each area (cell) of the world tops itself up with new wildlife over time
/// and culls when it holds too many. Every player's game did this on its own, so two players in the
/// same place got about twice the wildlife, and each game culled creatures the other had spawned.
/// Now one game runs each cell: the player closest to it, the host first when both are inside it,
/// then the lowest player id. Only players who have the cell's zone loaded count. What that game
/// spawns or culls reaches everyone through the normal actor sync.
/// </summary>
internal static class CellSpawnOwnership
{
    // Squared distance under which two players count as equally close.
    private const float Tie = 4f;

    private static bool InMultiplayer => Main.Server.IsRunning || Main.Client.IsConnected;

    internal static bool ShouldSimulate(CellDirector cell)
    {
        if (!InMultiplayer || !cell)
            return true;

        try
        {
            var region = cell.Region;
            var player = SceneContext.Instance ? SceneContext.Instance.player : null;
            if (!region || !player)
                return true;

            var bounds = region.Bounds;
            var zoneId = cell._zoneDirector ? ZoneOwnership.ZoneId(cell._zoneDirector) : null;

            var best = bounds.SqrDistance(player!.transform.position);
            var bestIsHost = Main.Server.IsRunning;
            var bestId = LocalID;
            var localWins = true;

            foreach (var (id, isHost, zones) in ZoneOwnership.OtherPlayers())
            {
                if (zoneId != null && !zones.Contains(zoneId))
                    continue;

                if (!PlayerObjects.TryGetValue(id, out var playerObject) || !playerObject)
                    continue;

                var distance = bounds.SqrDistance(playerObject.transform.position);
                if (!IsBetter(distance, isHost, id, best, bestIsHost, bestId))
                    continue;

                best = distance;
                bestIsHost = isHost;
                bestId = id;
                localWins = false;
            }

            return localWins;
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Cell ownership check failed: {ex.Message}");
            return true;
        }
    }

    private static bool IsBetter(float distance, bool isHost, string id, float best, bool bestIsHost, string bestId)
    {
        if (Math.Abs(distance - best) > Tie)
            return distance < best;

        if (isHost != bestIsHost)
            return isHost;

        return string.CompareOrdinal(id, bestId) < 0;
    }
}

[HarmonyPatch(typeof(CellDirector))]
internal static class CellDirectorSpawnGate
{
    // Culls when the cell holds too many.
    [HarmonyPrefix, HarmonyPatch(nameof(CellDirector.Update))]
    public static bool UpdatePrefix(CellDirector __instance)
    {
        // Runs every frame; a sleeping cell does nothing here anyway.
        var region = __instance.Region;
        if (region && region.Hibernated)
            return true;

        return CellSpawnOwnership.ShouldSimulate(__instance);
    }

    // Spawns new wildlife over time, and culls.
    [HarmonyPrefix, HarmonyPatch(nameof(CellDirector.UpdateToTime))]
    public static bool UpdateToTimePrefix(CellDirector __instance) => CellSpawnOwnership.ShouldSimulate(__instance);

    [HarmonyPrefix, HarmonyPatch(nameof(CellDirector.ForceCheckSpawn))]
    public static bool ForceCheckSpawnPrefix(CellDirector __instance) => CellSpawnOwnership.ShouldSimulate(__instance);
}
