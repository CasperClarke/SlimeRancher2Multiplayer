using HarmonyLib;
using Il2CppMonomiPark.SlimeRancher.World.ResearchDrone;
using SR2MP.Shared.Managers;

namespace SR2MP.Patches.World;

/// <summary>
/// Reading a research drone's log for the first time marks it read in this game's world. A client
/// also tells the host, which keeps it for that player only.
/// </summary>
[HarmonyPatch(typeof(ResearchDroneController), nameof(ResearchDroneController.ActivateDrone))]
internal static class OnResearchDroneRead
{
    public static void Prefix(ResearchDroneController __instance, out bool __state)
    {
        __state = false;
        try
        {
            var model = __instance._model;
            __state = model != null && !model.read;
        }
        catch
        {
            // Only decides whether to report the read.
        }
    }

    public static void Postfix(ResearchDroneController __instance, bool __state)
    {
        if (!__state)
            return;

        try
        {
            var model = __instance._model;
            if (model != null && model.read)
                ResearchDroneManager.OnRead(model);
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Could not report a research drone log: {ex.Message}");
        }
    }
}
