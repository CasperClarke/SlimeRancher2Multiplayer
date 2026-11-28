using System.Net;
using SR2MP.Handlers.Internal;
using SR2MP.Packets.Slime.Tangle;
using SR2MP.Packets.Utils;
using SR2MP.Patches.Slime.Tangle;
using GrappleTarget = SR2MP.Packets.Slime.Tangle.TentacleGrapplePacket.GrappleTarget;

namespace SR2MP.Handlers.Slime.Tangle;

[PacketHandler((byte)PacketType.TentacleGrapple)]
internal sealed class TentacleGrappleHandler : BasePacketHandler<TentacleGrapplePacket>
{
    protected override bool Handle(TentacleGrapplePacket packet, IPEndPoint? _)
    {
        if (!ActorManager.Actors.TryGetValue(packet.ActorId.Value, out var model))
            return true;

        if (!model.TryGetNetworkComponent(out var networkComponent))
            return true;

        var grapple = networkComponent.GetComponent<TentacleGrapple>();
        if (!grapple)
            return true;

        HandlingPacket = true;

        try
        {
            if (!packet.Active)
            {
                grapple.Release();
                TentacleGrappleSync.LocallyStarted.Remove(grapple.GetInstanceID());
                return true;
            }

            var target = ResolveTarget(packet);
            if (!target)
                return true;

            // Purely visual here: both ends are simulated by the sender, so they are frozen locally.
            grapple.MaybeGrapple(target);
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Failed to apply tentacle grapple: {ex.Message}");
        }
        finally
        {
            HandlingPacket = false;
        }

        return true;
    }

    private static GameObject? ResolveTarget(TentacleGrapplePacket packet)
    {
        switch (packet.TargetKind)
        {
            case GrappleTarget.Actor:
                return ActorManager.Actors.TryGetValue(packet.TargetActorId, out var targetModel)
                    ? targetModel.GetGameObject()
                    : null;

            case GrappleTarget.Player:
                if (packet.TargetPlayerId == LocalID)
                    return SceneContext.Instance?.Player;

                return PlayerObjects.TryGetValue(packet.TargetPlayerId, out var playerObject) ? playerObject : null;

            default:
                return null;
        }
    }
}
