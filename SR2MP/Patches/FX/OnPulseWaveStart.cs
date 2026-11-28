using HarmonyLib;
using Il2CppMonomiPark.SlimeRancher.Player.CharacterController.Abilities;
using SR2MP.Components.Actor;
using SR2MP.Packets.FX;

namespace SR2MP.Patches.FX;

/// <summary>
/// Syncs the vacpack pulse wave: other players see and hear it, and it can push
/// objects that another player is currently simulating.
/// </summary>
[HarmonyPatch(typeof(PulseWaveAbilityBehavior), nameof(PulseWaveAbilityBehavior.Start))]
internal static class OnPulseWaveStart
{
    // Generous so objects on the edge of the wave are claimed too.
    private const float RadiusMargin = 1.25f;

    private static Quaternion GetRotation(PulseWaveAbilityBehavior behavior)
    {
        var origin = behavior.VacOrigin;
        if (origin)
            return origin.rotation;

        var player = SceneContext.Instance?.Player;
        return player ? player!.transform.rotation : Quaternion.identity;
    }

    private static Vector3 GetOrigin(PulseWaveAbilityBehavior behavior)
    {
        var origin = behavior.VacOrigin;
        if (origin)
            return origin.position;

        var player = SceneContext.Instance?.Player;
        return player ? player!.transform.position : Vector3.zero;
    }

    public static void Prefix(PulseWaveAbilityBehavior __instance)
    {
        if (!Main.Server.IsRunning && !Main.Client.IsConnected)
            return;

        try
        {
            var data = __instance.AbilityData;
            if (data == null)
                return;

            // Actors simulated by another player have frozen rigidbodies here,
            // so take them over before the wave applies its force.
            var hits = Physics.OverlapSphere(
                GetOrigin(__instance),
                data.PulseRadius * RadiusMargin,
                data.CollisionLayers,
                QueryTriggerInteraction.Ignore);

            foreach (var hit in hits)
            {
                if (!hit)
                    continue;

                var networkActor = hit.GetComponentInParent<NetworkActor>();
                if (networkActor && !networkActor.LocallyOwned)
                    networkActor.ClaimOwnershipNow();
            }
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Pulse wave ownership claim failed: {ex.Message}");
        }
    }

    public static void Postfix(PulseWaveAbilityBehavior __instance)
    {
        if (!Main.Server.IsRunning && !Main.Client.IsConnected)
            return;

        if (HandlingPacket)
            return;

        try
        {
            Main.SendToAllOrServer(new PlayerFXPacket
            {
                FX = PlayerFXType.PulseWave,
                Position = GetOrigin(__instance),
                Rotation = GetRotation(__instance)
            });

            Main.SendToAllOrServer(new PlayerFXPacket
            {
                FX = PlayerFXType.PulseWaveSound,
                Player = LocalID
            });
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Failed to send pulse wave FX: {ex.Message}");
        }
    }
}
