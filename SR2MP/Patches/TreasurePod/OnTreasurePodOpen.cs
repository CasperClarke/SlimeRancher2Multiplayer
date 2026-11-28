using HarmonyLib;
using Il2CppMonomiPark.SlimeRancher.DataModel;
using Il2CppMonomiPark.SlimeRancher.World;
using SR2MP.Shared.Managers;

namespace SR2MP.Patches.TreasurePod;

[HarmonyPatch(typeof(Il2Cpp.TreasurePod), nameof(Il2Cpp.TreasurePod.Activate))]
internal static class OnTreasurePodOpen
{
    public static void Postfix(Il2Cpp.TreasurePod __instance)
    {
        if (HandlingPacket) return;

        NetworkTreasurePodManager.Broadcast(__instance.Id, Il2Cpp.TreasurePod.State.OPEN);
    }
}

[HarmonyPatch(typeof(TreasurePodRewarder), nameof(TreasurePodRewarder.Activate))]
internal static class OnTreasurePodRewarderOpen
{
    // A late-game lock another player solved is replayed here, and the game may then run its reward
    // again (also later, from the unlock animation). The solver already gave it out and shares it as
    // an opened pod, so it is skipped here.
    public static bool Prefix(TreasurePodRewarder __instance, out bool __state)
    {
        __state = true;
        if (!Main.Server.IsRunning && !Main.Client.IsConnected)
            return true;

        try
        {
            var id = __instance._id;
            var alreadyOpen = __instance._model?.state?.Value == Il2Cpp.TreasurePod.State.OPEN;

            if (HandlingPacket || NetworkRewarders.IsSuppressed(id) || alreadyOpen)
            {
                SrLogger.LogDebug($"Skipped reward {id}: another player already gave it out");
                __state = false;
                return false;
            }
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Could not check a reward before it ran: {ex.Message}");
        }

        return true;
    }

    public static void Postfix(TreasurePodRewarder __instance, bool __state)
    {
        if (!__state || HandlingPacket) return;

        NetworkTreasurePodManager.Broadcast(__instance.Id, Il2Cpp.TreasurePod.State.OPEN);
    }
}

[HarmonyPatch(typeof(Il2Cpp.TreasurePod), nameof(Il2Cpp.TreasurePod.SetModel))]
internal static class OnTreasurePodModelSet
{
    public static void Postfix(Il2Cpp.TreasurePod __instance, TreasurePodModel model)
        => NetworkTreasurePodManager.ApplyPendingState(__instance.Id, model);
}

// Not TreasurePodRewarder.SetModel: its code is a plain field setter the game shares with eight
// other methods (SceneContext.set_GameModel among them), so a patch there runs for all of them.
// The rewarder registers here when it starts, and this hands it its model.
[HarmonyPatch(typeof(GameModel), nameof(GameModel.RegisterPod))]
internal static class OnTreasurePodRegistered
{
    public static void Postfix(GameModel __instance, string podId)
    {
        try
        {
            var pods = __instance.AllPods();
            if (!string.IsNullOrEmpty(podId) && pods != null && pods.TryGetValue(podId, out var model))
                NetworkTreasurePodManager.ApplyPendingState(podId, model);
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Could not apply a pending pod state for {podId}: {ex.Message}");
        }
    }
}