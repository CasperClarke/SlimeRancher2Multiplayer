using HarmonyLib;
using Il2CppMonomiPark.SlimeRancher.Slime;
using SR2MP.Shared.Managers;

namespace SR2MP.Patches.Slime;

/// <summary>
/// Every change to the world's record of rare glowing slimes, shared by the game that made it.
/// See <see cref="NetworkRadiantManager"/>.
/// </summary>
[HarmonyPatch(typeof(RadiantSlimeDirector))]
internal static class RadiantSlimePatches
{
    // A slime was spawned and its type's pool decided whether it glows.
    [HarmonyPostfix, HarmonyPatch(nameof(RadiantSlimeDirector.DrawFromRadiantShuffleBag))]
    public static void DrawPostfix()
        => Run(() => NetworkRadiantManager.SendChangedBags(), "a spawn draw");

    // Every game resizes the pools when an area opens; the host's result is shared.
    [HarmonyPostfix, HarmonyPatch(nameof(RadiantSlimeDirector.ResizeBagsIfNeeded))]
    public static void ResizePostfix()
        => Run(() => NetworkRadiantManager.SendChangedBags(hostOnly: true), "resized pools");

    // A player caught one (vacuumed it, or it went into storage).
    [HarmonyPrefix, HarmonyPatch(nameof(RadiantSlimeDirector.CollectAndRegister))]
    public static void CollectPrefix(out Dictionary<int, int>? __state)
    {
        __state = null;
        try
        {
            __state = NetworkRadiantManager.SnapshotCounts();
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Could not read the glowing slime catches: {ex.Message}");
        }
    }

    [HarmonyPostfix, HarmonyPatch(nameof(RadiantSlimeDirector.CollectAndRegister))]
    public static void CollectPostfix(Dictionary<int, int>? __state)
        => Run(() => NetworkRadiantManager.SendNewCatches(__state), "a catch");

    // One was lost before anyone caught it, so it is queued to come back.
    [HarmonyPostfix, HarmonyPatch(nameof(RadiantSlimeDirector.MarkRadiantAsLost))]
    public static void LostPostfix()
        => Run(NetworkRadiantManager.SendLostQueue, "a lost slime");

    // A lost one came back.
    [HarmonyPostfix, HarmonyPatch(nameof(RadiantSlimeDirector.DequeueEarliestLostRadiant))]
    public static void DequeuePostfix(bool __result)
    {
        if (__result)
            Run(NetworkRadiantManager.SendLostQueueNextFrame, "a returned slime");
    }

    private static void Run(Action action, string what)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Could not share {what} for glowing slimes: {ex.Message}");
        }
    }
}
