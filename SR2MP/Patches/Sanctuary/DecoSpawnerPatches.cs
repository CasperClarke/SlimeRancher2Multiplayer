using HarmonyLib;
using Il2CppMonomiPark.SlimeRancher.Sanctuary;

namespace SR2MP.Patches.Sanctuary;

/// <summary>
/// A late-game spot puts out a random decoration now and then. The decoration itself is a
/// gadget, which is already synced, but every game used to run its own timer and pick, so
/// players could get one each. Now only the host's game picks and expires them; clients
/// see the host's through the normal gadget sync.
/// </summary>
internal static class DecoSpawnerSync
{
    internal static bool IsClient => Main.Client.IsConnected && !Main.Server.IsRunning;
}

[HarmonyPatch(typeof(DecoSpawner), nameof(DecoSpawner.Tick))]
internal static class OnDecoSpawnerTick
{
    public static bool Prefix(DecoSpawner __instance)
    {
        if (DecoSpawnerSync.IsClient)
            return false;

        if (!Main.Server.IsRunning)
            return true;

        try
        {
            // A client picking the decoration up only reaches the host as the gadget being removed,
            // which the spawner doesn't count as a pickup, so it would put out a new one straight away.
            // A reference to a decoration that no longer exists means exactly that, so treat it as picked up.
            var spawned = __instance._spawnedDeco;
            if (spawned != null && !spawned && __instance._model?.CurrDecoSpawned != null)
                __instance.OnDecoPickedUp();
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Failed to handle a removed decoration: {ex.Message}");
        }

        return true;
    }
}

[HarmonyPatch(typeof(DecoSpawner), nameof(DecoSpawner.SpawnNewDeco))]
internal static class OnDecoSpawnerSpawn
{
    public static bool Prefix() => !DecoSpawnerSync.IsClient;
}
