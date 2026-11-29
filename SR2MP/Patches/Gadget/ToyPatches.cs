using HarmonyLib;
using Il2CppMonomiPark.SlimeRancher;
using SR2MP.Packets.Gadget;
using SR2MP.Patches.Slime;
using SR2MP.Shared.Managers;

namespace SR2MP.Patches.Gadget;

/// <summary>The slimeball goal toy, shared. See <see cref="NetworkToyManager"/>.</summary>
[HarmonyPatch(typeof(SlimeballGoalController))]
internal static class SlimeballGoalPatches
{
    // A player started or stopped the minigame. Shared first, so the hoop's first move (picked
    // while the minigame starts) reaches the others after the start.
    [HarmonyPrefix, HarmonyPatch(nameof(SlimeballGoalController.OnInteract))]
    public static void InteractPrefix(SlimeballGoalController __instance)
    {
        if (HandlingPacket)
            return;

        try
        {
            var starting = !__instance._isActive;
            if (starting)
                NetworkToyManager.SetGoalDriver(__instance, true);

            NetworkToyManager.SendGoal(__instance, new SlimeballGoalPacket
            {
                Event = starting ? SlimeballGoalEvent.Start : SlimeballGoalEvent.End
            });
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Could not share the slimeball goal minigame: {ex.Message}");
        }
    }

    // A ball went through the hoop here (only balls this game simulates count, see below). A
    // score also starts the minigame when it is not running.
    [HarmonyPrefix, HarmonyPatch(nameof(SlimeballGoalController.OnScore))]
    public static void ScorePrefix(SlimeballGoalController __instance, Vector3 contactPosition, int points)
    {
        if (HandlingPacket)
            return;

        try
        {
            var active = __instance._isActive;
            if (!active)
                NetworkToyManager.SetGoalDriver(__instance, true);

            NetworkToyManager.SendGoal(__instance, new SlimeballGoalPacket
            {
                Event = SlimeballGoalEvent.Score,
                Points = points,
                Total = Math.Min((active ? __instance._currentScore : 0) + points, __instance._maxScore),
                Contact = contactPosition
            });
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Could not share a slimeball goal score: {ex.Message}");
        }
    }

    // The game that started the minigame moves the hoop for everyone.
    [HarmonyPrefix, HarmonyPatch(nameof(SlimeballGoalController.PickNextTarget))]
    public static bool PickPrefix(SlimeballGoalController __instance)
    {
        try
        {
            return NetworkToyManager.DrivesGoal(__instance);
        }
        catch
        {
            return true;
        }
    }

    [HarmonyPostfix, HarmonyPatch(nameof(SlimeballGoalController.PickNextTarget))]
    public static void PickPostfix(SlimeballGoalController __instance)
    {
        try
        {
            NetworkToyManager.SendGoalTarget(__instance);
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Could not share where the slimeball hoop moves: {ex.Message}");
        }
    }
}

/// <summary>
/// Every game sees the ball fly through the hoop, so only the game that simulates the ball counts
/// it. Otherwise one shot would score once per player.
/// </summary>
[HarmonyPatch(typeof(SlimeballGoalTrigger), nameof(SlimeballGoalTrigger.OnTriggerEnter))]
internal static class SlimeballGoalTriggerOwnership
{
    public static bool Prefix(Collider other) => !other || OwnerGate.RunsHere(other);
}

/// <summary>The seesaw toy, run by one game. See <see cref="NetworkToyManager"/>.</summary>
[HarmonyPatch(typeof(SeesawController))]
internal static class SeesawPatches
{
    [HarmonyPrefix, HarmonyPatch(nameof(SeesawController.FixedUpdate))]
    public static bool FixedUpdatePrefix(SeesawController __instance)
    {
        try
        {
            return NetworkToyManager.SeesawFixedUpdate(__instance);
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Seesaw check failed: {ex.Message}");
            return true;
        }
    }

    [HarmonyPostfix, HarmonyPatch(nameof(SeesawController.FixedUpdate))]
    public static void FixedUpdatePostfix(SeesawController __instance)
    {
        try
        {
            NetworkToyManager.SendSeesaw(__instance);
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Could not share the seesaw: {ex.Message}");
        }
    }

    [HarmonyPrefix, HarmonyPatch(nameof(SeesawController.BeginSlimeLaunch))]
    public static void LaunchPrefix(GameObject slime)
    {
        try
        {
            NetworkToyManager.ClaimLaunchedSlime(slime);
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Could not take over a slime on the seesaw: {ex.Message}");
        }
    }
}
