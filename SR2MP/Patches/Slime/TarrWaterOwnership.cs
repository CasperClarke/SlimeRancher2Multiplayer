using HarmonyLib;
using SR2MP.Components.Actor;

namespace SR2MP.Patches.Slime;

/// <summary>
/// Water kills Tarr: spraying them, rain and ponds shorten the Tarr's life timer (DestroyActorAfterTime)
/// until it destroys the slime. That runs on whichever game the water touched, but only the slime's owner
/// may destroy a slime, so water from a player who didn't own the Tarr did nothing: their destroy was
/// blocked, and the owner's game never saw the water. Tarr spawned by the other player's game were
/// invincible. Now the game the water touches takes the Tarr first, as with vacuuming, then kills it
/// and tells everyone.
/// </summary>
internal static class TarrWaterOwnership
{
    /// <summary>Makes this game the owner of the slime a component belongs to. A water hit leaves a
    /// slime another player just grabbed to them (they are vacuuming or holding it). A death does not:
    /// the game only tries it once, so a death blocked here left that Tarr unkillable on this game.</summary>
    internal static void TakeOver(Component component, bool dying = false)
    {
        if (!OwnerGate.InMultiplayer || HandlingPacket || !component)
            return;

        try
        {
            var networkActor = component.GetComponentInParent<NetworkActor>();
            if (!networkActor || networkActor.LocallyOwned || !networkActor.isSlime)
                return;

            if (!dying && networkActor.RecentlyClaimedByOtherPlayer)
                return;

            if (!OwnerGate.Claim(networkActor) && dying)
                SrLogger.LogWarning($"A Tarr ({networkActor.ActorId.Value}) died here but could not be taken over, so it lives on (owner '{networkActor.CurrentOwnerId}').");
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Could not take a slime hit by water: {ex.Message}");
        }
    }
}

// Water sprayed at a Tarr: own it before the hit counts, so the hit (and the Tarr no longer
// multiplying) happens on the game that simulates it.
[HarmonyPatch(typeof(TarrSterilizeOnWater), nameof(TarrSterilizeOnWater.AddLiquid))]
internal static class TarrWaterHitOwnership
{
    public static void Prefix(TarrSterilizeOnWater __instance, LiquidDefinition liquidId)
    {
        if (liquidId != null && (liquidId == __instance.WaterIdentifiableType || liquidId == __instance.MagicWaterIdentifiableType))
            TarrWaterOwnership.TakeOver(__instance);
    }
}

// A Tarr's time ran out here, from water hits, rain, standing in water or old age. Only Tarr: other
// actors with this timer either aren't slimes (their destroys aren't blocked) or aren't affected by water.
[HarmonyPatch(typeof(DestroyActorAfterTime), nameof(DestroyActorAfterTime.DoDestroy))]
internal static class TarrTimedDeathOwnership
{
    public static void Prefix(DestroyActorAfterTime __instance)
    {
        if (__instance && __instance.GetComponent<TarrSterilizeOnWater>())
            TarrWaterOwnership.TakeOver(__instance, dying: true);
    }
}

// Slimes that die on touching water straight away.
[HarmonyPatch(typeof(DestroyOnWater), nameof(DestroyOnWater.DestroyWithFX))]
internal static class DestroyOnWaterOwnership
{
    public static void Prefix(DestroyOnWater __instance) => TarrWaterOwnership.TakeOver(__instance, dying: true);
}
