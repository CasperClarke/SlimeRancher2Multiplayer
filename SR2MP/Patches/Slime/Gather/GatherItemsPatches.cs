using HarmonyLib;
using SR2MP.Components.Actor;

namespace SR2MP.Patches.Slime.Gather;

/// <summary>
/// Slimes that pick up food and carry it somewhere.
/// Only the player simulating the slime runs this behaviour, and that player takes
/// ownership of the food it carries so the joint can move it and its position syncs.
/// </summary>
[HarmonyPatch(typeof(GatherIdentifiableItems), nameof(GatherIdentifiableItems.Relevancy))]
internal static class GatherItemsRelevancy
{
    public static void Postfix(GatherIdentifiableItems __instance, ref float __result)
    {
        if (__result <= 0f)
            return;

        try
        {
            // Otherwise every player's copy of the slime would pick up its own (frozen) copy of the food.
            if (NetworkActor.IsRemotelySimulated(__instance))
                __result = 0f;
        }
        catch { /* keep vanilla behaviour */ }
    }
}

[HarmonyPatch(typeof(GatherIdentifiableItems), nameof(GatherIdentifiableItems.Action))]
internal static class GatherItemsAction
{
    // Slime instance -> target instance it last claimed, so claiming runs once per target, not every frame.
    private static readonly Dictionary<int, int> ClaimedTargets = new();

    public static void Prefix(GatherIdentifiableItems __instance)
    {
        if (!Main.Server.IsRunning && !Main.Client.IsConnected)
            return;

        try
        {
            var target = __instance._target;
            if (!target)
                return;

            var slimeId = __instance.GetInstanceID();
            var targetId = target.GetInstanceID();

            if (ClaimedTargets.TryGetValue(slimeId, out var claimed) && claimed == targetId)
                return;

            if (NetworkActor.IsRemotelySimulated(__instance))
                return;

            if (NetworkActor.ClaimOwnershipNow(target))
            {
                if (ClaimedTargets.Count > 512)
                    ClaimedTargets.Clear();

                ClaimedTargets[slimeId] = targetId;
            }
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"GatherIdentifiableItems sync failed: {ex.Message}");
        }
    }
}
