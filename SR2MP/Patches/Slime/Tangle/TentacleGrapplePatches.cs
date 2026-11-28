using HarmonyLib;
using SR2MP.Components.Actor;
using SR2MP.Components.Player;
using SR2MP.Packets.Slime.Tangle;
using GrappleTarget = SR2MP.Packets.Slime.Tangle.TentacleGrapplePacket.GrappleTarget;

namespace SR2MP.Patches.Slime.Tangle;

/// <summary>
/// Slimes with a grappling tentacle.
/// The player simulating the slime grabs things for real (taking ownership of what it grabs),
/// everyone else sees the tentacle through <see cref="TentacleGrapplePacket"/>.
/// A slime simulated by someone else may still grab the local player, since the
/// other player's game never targets remote player models.
/// </summary>
internal static class TentacleGrappleSync
{
    // Slimes whose current tentacle was started on this machine, so only that machine reports the release.
    internal static readonly HashSet<int> LocallyStarted = new();

    internal static bool InSession => Main.Server.IsRunning || Main.Client.IsConnected;

    internal static bool IsLocalPlayer(GameObject? target)
    {
        if (!target)
            return false;

        var player = SceneContext.Instance?.Player;
        return player && (target == player || target!.transform.IsChildOf(player!.transform));
    }

    internal static bool IsRemotePlayer(GameObject? target)
    {
        if (!target)
            return false;

        var networkPlayer = target!.GetComponentInParent<NetworkPlayer>();
        return networkPlayer && !networkPlayer.IsLocal;
    }

    internal static void Send(TentacleGrapple grapple, bool active, GameObject? target)
    {
        var networkActor = grapple.GetComponent<NetworkActor>();
        if (!networkActor)
            return;

        var packet = new TentacleGrapplePacket
        {
            ActorId = networkActor.ActorId,
            Active = active
        };

        if (packet.ActorId.Value == 0)
            return;

        if (active)
        {
            if (IsLocalPlayer(target))
            {
                packet.TargetKind = GrappleTarget.Player;
                packet.TargetPlayerId = LocalID;
            }
            else
            {
                var targetActor = target ? target!.GetComponentInParent<NetworkActor>() : null;
                if (!targetActor)
                    return;

                packet.TargetKind = GrappleTarget.Actor;
                packet.TargetActorId = targetActor!.ActorId.Value;

                if (packet.TargetActorId == 0)
                    return;
            }
        }

        Main.SendToAllOrServer(packet);
    }
}

[HarmonyPatch(typeof(TentacleGrapple), nameof(TentacleGrapple.MaybeGrapple))]
internal static class TentacleGrappleMaybeGrapple
{
    public static bool Prefix(TentacleGrapple __instance, GameObject target, ref bool __result)
    {
        if (!TentacleGrappleSync.InSession || HandlingPacket)
            return true;

        try
        {
            var targetIsLocalPlayer = TentacleGrappleSync.IsLocalPlayer(target);

            if (NetworkActor.IsRemotelySimulated(__instance) && !targetIsLocalPlayer)
            {
                // The player simulating this slime decides what it grabs.
                __result = false;
                return false;
            }

            if (TentacleGrappleSync.IsRemotePlayer(target))
            {
                __result = false;
                return false;
            }

            // The tentacle's joint can only pull objects whose physics run here.
            if (!targetIsLocalPlayer)
                NetworkActor.ClaimOwnershipNow(target);
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"TentacleGrapple.MaybeGrapple sync failed: {ex.Message}");
        }

        return true;
    }

    public static void Postfix(TentacleGrapple __instance, GameObject target, bool __result)
    {
        if (!TentacleGrappleSync.InSession || HandlingPacket || !__result)
            return;

        try
        {
            TentacleGrappleSync.LocallyStarted.Add(__instance.GetInstanceID());
            TentacleGrappleSync.Send(__instance, true, target);
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Failed to send tentacle grapple: {ex.Message}");
        }
    }
}

[HarmonyPatch(typeof(TentacleGrapple), nameof(TentacleGrapple.Release))]
internal static class TentacleGrappleRelease
{
    public static void Postfix(TentacleGrapple __instance)
    {
        if (!TentacleGrappleSync.InSession || HandlingPacket)
            return;

        try
        {
            if (TentacleGrappleSync.LocallyStarted.Remove(__instance.GetInstanceID()))
                TentacleGrappleSync.Send(__instance, false, null);
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Failed to send tentacle release: {ex.Message}");
        }
    }
}
