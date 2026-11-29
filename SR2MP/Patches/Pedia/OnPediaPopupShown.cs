using HarmonyLib;
using Il2CppMonomiPark.SlimeRancher.Pedia;
using SR2MP.Packets.Pedia;
using SR2MP.Shared.Managers;

namespace SR2MP.Patches.Pedia;

/// <summary>
/// A pod with a blueprint unlocks it silently, then calls this once its opening animation has played
/// to show the "blueprint unlocked" notification (the pod's reward is the game's only caller). The
/// unlock itself already reaches the other players, so this passes on just the notification.
/// </summary>
[HarmonyPatch(typeof(PediaDirector), nameof(PediaDirector.ShowPopupIfUnlocked))]
internal static class OnPediaPopupShown
{
    public static void Postfix(PediaDirector __instance, PediaEntry entry)
    {
        if (HandlingPacket || !NetworkActorManager.CanSendActorChanges) return;

        try
        {
            if (!entry || string.IsNullOrEmpty(entry.PersistenceId) || !__instance.IsUnlocked(entry))
                return;

            Main.SendToAllOrServer(new PediaPopupPacket { ID = entry.PersistenceId });
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Failed to send a Pedia notification: {ex.Message}");
        }
    }
}
