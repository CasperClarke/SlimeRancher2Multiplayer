using SR2MP.Packets.Actor;

namespace SR2MP.Components.Actor;

internal sealed partial class NetworkActor
{
    /// <summary>
    /// Takes ownership of this actor right away (not on the next Update), so local physics
    /// such as joints and impulses can move it during the current frame, and tells everyone else.
    /// </summary>
    /// <returns>True if the actor is locally owned afterwards.</returns>
    internal bool ClaimOwnershipNow()
    {
        if (!IsValid || IsDestroyed)
            return false;

        if (!Main.Server.IsRunning && !Main.Client.IsConnected)
            return true;

        if (LocallyOwned)
            return true;

        var actorId = ActorId;
        if (actorId.Value == 0)
            return false;

        LocallyOwned = true;
        CurrentOwnerId = LocalID;

        // Unfreezes the rigidbody immediately instead of waiting for Update.
        HandleOwnershipChange();

        Main.SendToAllOrServer(new ActorTransferPacket
        {
            ActorId = actorId,
            OwnerId = LocalID
        });

        return true;
    }

    /// <summary>
    /// Claims ownership of the actor a game object belongs to, if it is a networked actor.
    /// </summary>
    /// <returns>True if the object is not a networked actor or is locally owned afterwards.</returns>
    internal static bool ClaimOwnershipNow(GameObject? gameObject)
    {
        if (!gameObject)
            return true;

        var networkActor = gameObject!.GetComponent<NetworkActor>();
        if (!networkActor)
            networkActor = gameObject.GetComponentInParent<NetworkActor>();

        return !networkActor || networkActor.ClaimOwnershipNow();
    }

    /// <summary>
    /// Whether a component's actor is simulated by someone else in a multiplayer session.
    /// </summary>
    internal static bool IsRemotelySimulated(Component component)
    {
        if (!Main.Server.IsRunning && !Main.Client.IsConnected)
            return false;

        var networkActor = component.GetComponent<NetworkActor>();
        return networkActor && !networkActor.LocallyOwned;
    }
}
