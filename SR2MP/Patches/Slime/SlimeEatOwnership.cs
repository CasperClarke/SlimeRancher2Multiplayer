using HarmonyLib;
using Il2CppMonomiPark.SlimeRancher.Slime;
using SR2MP.Components.Actor;

namespace SR2MP.Patches.Slime;

/// <summary>
/// Shared rules for slime behaviour that changes the world: only the game that owns (simulates) an
/// actor runs it, and the result reaches everyone through the actor sync.
/// </summary>
internal static class OwnerGate
{
    internal static bool InMultiplayer => Main.Server.IsRunning || Main.Client.IsConnected;

    /// <summary>True when this game should run behaviour for the actor this component belongs to.
    /// Actors that are not networked run on the host only.</summary>
    internal static bool RunsHere(Component component)
    {
        if (!InMultiplayer || HandlingPacket || !component)
            return true;

        var networkActor = component.GetComponentInParent<NetworkActor>();
        return networkActor ? networkActor.LocallyOwned : Main.Server.IsRunning;
    }

    /// <summary>Takes ownership of a networked actor and tells everyone.</summary>
    internal static bool Claim(NetworkActor networkActor)
        => networkActor.LocallyOwned || Actor.OnActorVacced.Claim(networkActor);
}

/// <summary>
/// Slime eating. Every game ran the eating logic for every slime it could see, so one carrot gave
/// a plort on each game, largos formed twice, and Tarr multiplied twice as fast. Only the slime's
/// owner lets it eat now. The plort it makes and the food it destroys reach everyone as usual.
/// </summary>
[HarmonyPatch(typeof(SlimeEat))]
internal static class SlimeEatOwnership
{
    private static bool MayEat(SlimeEat slimeEat, GameObject? target)
    {
        if (!OwnerGate.InMultiplayer || HandlingPacket)
            return true;

        var eater = slimeEat.GetComponent<NetworkActor>();
        if (!eater || eater.LocallyOwned)
            return true;

        // Food we just shot at a slime another player simulates: whether it is accepted depends on
        // it being launched, which only our game knows, so the slime becomes ours for the bite.
        try
        {
            if (!target || eater.RecentlyClaimedByOtherPlayer)
                return false;

            var food = target!.GetComponentInParent<NetworkActor>();
            var vacuumable = target.GetComponentInParent<Vacuumable>();
            if (!food || !food.LocallyOwned || !vacuumable || !vacuumable.IsLaunched() || !slimeEat.DoesEat(target))
                return false;

            return OwnerGate.Claim(eater);
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Slime feeding takeover failed: {ex.Message}");
            return false;
        }
    }

    // The eaten thing is destroyed by the eater's game, so it becomes that game's first. Otherwise
    // a produce item another player owns would refuse to be destroyed and could be eaten forever.
    // False when the bite must not happen: another player just grabbed the food, or it can't be taken.
    private static bool OwnTarget(GameObject? target)
    {
        if (!OwnerGate.InMultiplayer || HandlingPacket || !target)
            return true;

        try
        {
            var targetActor = target!.GetComponentInParent<NetworkActor>();
            if (!targetActor || targetActor.LocallyOwned)
                return true;

            if (targetActor.RecentlyClaimedByOtherPlayer)
                return false;

            return OwnerGate.Claim(targetActor) || targetActor.ActorId.Value == 0;
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Could not take the eaten actor: {ex.Message}");
            return false;
        }
    }

    [HarmonyPrefix, HarmonyPatch(nameof(SlimeEat.MaybeChomp))]
    public static bool MaybeChompPrefix(SlimeEat __instance, GameObject obj, ref bool __result)
    {
        if (MayEat(__instance, obj))
            return true;

        __result = false;
        return false;
    }

    [HarmonyPrefix, HarmonyPatch(nameof(SlimeEat.MaybeSpinAndChomp))]
    public static bool MaybeSpinAndChompPrefix(SlimeEat __instance, GameObject obj, ref bool __result)
    {
        if (MayEat(__instance, obj))
            return true;

        __result = false;
        return false;
    }

    // The bite lands. The slime may have changed hands during the bite animation; then its new
    // owner decides.
    [HarmonyPrefix, HarmonyPatch(nameof(SlimeEat.FinishChomp))]
    public static bool FinishChompPrefix(SlimeEat __instance, GameObject chomping)
    {
        return MayEat(__instance, null) && OwnTarget(chomping);
    }

    [HarmonyPrefix]
    [HarmonyPatch(nameof(SlimeEat.EatImmediate), typeof(GameObject), typeof(IdentifiableType),
        typeof(Il2CppSystem.Collections.Generic.List<IdentifiableType>),
        typeof(Il2CppSystem.Collections.Generic.List<IdentifiableType>), typeof(bool))]
    public static bool EatImmediatePrefix(SlimeEat __instance, GameObject target)
        => EatImmediateAllowed(__instance, target);

    [HarmonyPrefix]
    [HarmonyPatch(nameof(SlimeEat.EatImmediate), typeof(GameObject), typeof(IdentifiableType),
        typeof(Il2CppSystem.Collections.Generic.List<IdentifiableType>),
        typeof(Il2CppSystem.Collections.Generic.List<IdentifiableType>), typeof(bool), typeof(double))]
    public static bool EatImmediateTimedPrefix(SlimeEat __instance, GameObject target)
        => EatImmediateAllowed(__instance, target);

    // Without a food object this is the game feeding corral slimes from feeders for the time their
    // area was asleep. The slime only becomes ours a frame after it wakes, so that is allowed unless
    // another player is simulating the slime right now (then their game does the catching up).
    // Inside a corral or pond catch-up it is always allowed: only the area's simulator runs that
    // catch-up, so it feeds every slime there, including ones another player owns.
    private static bool EatImmediateAllowed(SlimeEat slimeEat, GameObject target)
    {
        if (!target)
        {
            if (!OwnerGate.InMultiplayer || HandlingPacket
                || SR2MP.Shared.Managers.NetworkRanchCellManager.RunningCatchUp)
                return true;

            var eater = slimeEat.GetComponent<NetworkActor>();
            if (!eater || eater.LocallyOwned)
                return true;

            eater.EnsureOwnerInfo();
            return !eater.IsActivelyOwnedByOtherPlayer;
        }

        return MayEat(slimeEat, null) && OwnTarget(target);
    }
}

/// <summary>
/// The large Tarr growths spawn Tarr over time, when they eat, and when they burst. Only the game
/// that owns the growth does that, so the Tarr it makes appear once for everyone.
/// </summary>
[HarmonyPatch(typeof(TarrGrowthController))]
internal static class TarrGrowthOwnership
{
    [HarmonyPrefix, HarmonyPatch(nameof(TarrGrowthController.SpawnTarr))]
    public static bool SpawnTarrPrefix(TarrGrowthController __instance) => OwnerGate.RunsHere(__instance);

    [HarmonyPrefix, HarmonyPatch(nameof(TarrGrowthController.ExplodeSpawnTarr))]
    public static bool ExplodeSpawnTarrPrefix(TarrGrowthController __instance) => OwnerGate.RunsHere(__instance);

    [HarmonyPrefix, HarmonyPatch(nameof(TarrGrowthController.MaybeEat))]
    public static bool MaybeEatPrefix(TarrGrowthController __instance) => OwnerGate.RunsHere(__instance);
}
