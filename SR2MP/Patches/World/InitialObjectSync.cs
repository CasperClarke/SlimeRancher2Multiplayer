using HarmonyLib;
using Il2CppMonomiPark.SlimeRancher;
using Il2CppMonomiPark.SlimeRancher.DataModel;
using SR2MP.Packets.World;

namespace SR2MP.Patches.World;

/// <summary>
/// Some items and gadgets are placed in the world once per save, the first time their area loads,
/// and the save remembers that they were. A joining player's game checked its own save instead of
/// the host's, so it could place them again after the host had already placed (or the players had
/// collected) them. Every game now shares which ones were placed: a game places one only when no
/// one has yet, and tells the others when it does. The placed object itself syncs as usual.
/// </summary>
internal static class InitialObjectSync
{
    private static bool InMultiplayer => Main.Server.IsRunning || Main.Client.IsConnected;

    [HarmonyPatch(typeof(DefaultDynamicObjectSpawner), nameof(DefaultDynamicObjectSpawner.SetModel))]
    private static class SpawnerSetModel
    {
        public static void Prefix(InitialDynamicObjectModel model, out bool __state)
            => __state = model != null && model._initialized;

        public static void Postfix(DefaultDynamicObjectSpawner __instance, InitialDynamicObjectModel model, bool __state)
        {
            if (__state || model == null || !model._initialized || !InMultiplayer || HandlingPacket)
                return;

            try
            {
                var id = __instance.Id;
                if (!string.IsNullOrEmpty(id))
                    Main.SendToAllOrServer(new InitialObjectsPacket { Placed = new List<string> { id } });
            }
            catch (Exception ex)
            {
                SrLogger.LogDebug($"Could not share a placed world object: {ex.Message}");
            }
        }
    }

    /// <summary>Host only: every one-time object already placed in this save, for a joining player.</summary>
    internal static InitialObjectsPacket CreatePacket()
    {
        var packet = new InitialObjectsPacket { Full = true };
        if (!GameState)
            return packet;

        foreach (var entry in GameState.initialObjects)
        {
            if (entry.value != null && entry.value._initialized)
                packet.Placed.Add(entry.key);
        }

        return packet;
    }

    internal static void Apply(InitialObjectsPacket packet)
    {
        if (!GameState)
            return;

        // The joining player's own save may remember objects as placed that the host's never did.
        if (packet.Full)
        {
            var placed = new HashSet<string>(packet.Placed, StringComparer.Ordinal);
            foreach (var entry in GameState.initialObjects)
            {
                if (entry.value != null && !placed.Contains(entry.key))
                    entry.value._initialized = false;
            }
        }

        foreach (var id in packet.Placed)
        {
            try
            {
                if (!GameState.initialObjects.TryGetValue(id, out var model) || model == null)
                    model = GameState.InitializeInitialObject(id);

                if (model != null)
                    model._initialized = true;
            }
            catch (Exception ex)
            {
                SrLogger.LogDebug($"Could not mark world object {id} as placed: {ex.Message}");
            }
        }
    }
}
