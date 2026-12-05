using System.Net;
using Il2CppMonomiPark.SlimeRancher.DataModel;
using Il2CppMonomiPark.SlimeRancher.Slime;
using SR2MP.Components.Actor;
using SR2MP.Handlers.Internal;
using SR2MP.Packets.Actor;
using SR2MP.Packets.Utils;

namespace SR2MP.Handlers.Actor;

[PacketHandler((byte)PacketType.ActorState)]
internal sealed class ActorStateHandler : BasePacketHandler<ActorStatePacket>
{
    protected override bool Handle(ActorStatePacket packet, IPEndPoint? _)
    {
        if (!ActorManager.Actors.TryGetValue(packet.ActorId.Value, out var model))
            return true;

        var actor = model.Cast<ActorModel>();

        if (!actor.TryGetNetworkComponent(out var networkComponent))
            return true;

        var actorId = packet.ActorId;

        SlimeModel?   slime    = null;
        ProduceModel? resource = null;

        if (actorId.Value != 0 && GameState.identifiables.TryGetValue(actorId, out var identModel))
        {
            if (identModel == null)
                SrLogger.LogWarning("IdentifiableModel is null in state handler!");

            slime    = identModel!.TryCast<SlimeModel>();
            resource = identModel.TryCast<ProduceModel>();
        }

        // ReSharper disable once SwitchStatementMissingSomeEnumCasesNoDefault
        switch (packet.UpdateType)
        {
            case ActorUpdateType.Slime when slime != null:
            {
                slime.isSleeping = packet.Sleeping;

                var slimeEmotions = networkComponent.GetComponent<SlimeEmotions>();
                if (slimeEmotions)
                    slimeEmotions.SetAll(packet.Emotions);
                break;
            }

            case ActorUpdateType.Resource when resource != null:
            {
                // Produce never goes back (ripe to unripe). A state that would do that is an older
                // update arriving late, after a resend: applying it shrank ripe produce back down.
                if (NetworkActor.RipenessRank(packet.ResourceState) < NetworkActor.RipenessRank(resource.state))
                {
                    SrLogger.LogGarden($"Resource {actorId.Value}: ignored a late {packet.ResourceState} state, it is {resource.state} already");
                    break;
                }

                resource.state = packet.ResourceState;
                
                if (!NetworkActor.IsResourceFrozen(packet.ResourceProgress))
                    resource.progressTime = packet.ResourceProgress;

                networkComponent.SetResourceState(packet.ResourceState, packet.ResourceProgress, true);
                networkComponent.ApplyResourceScale(packet.ResourceScale);
                break;
            }
        }

        return true;
    }
}