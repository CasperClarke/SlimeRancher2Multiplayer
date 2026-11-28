using System.Net;
using SR2MP.Handlers.Internal;
using SR2MP.Packets.Economy;
using SR2MP.Packets.Utils;
using SR2MP.Patches.Economy;

namespace SR2MP.Handlers.Currency;

[PacketHandler((byte)PacketType.RewardProgress)]
internal sealed class RewardProgressHandler : BasePacketHandler<RewardProgressPacket>
{
    protected override bool Handle(RewardProgressPacket packet, IPEndPoint? _)
    {
        HandlingPacket = true;
        try
        {
            RewardProgressSync.Apply(packet.Change, packet.RewardId, packet.ItemId, packet.Count);
        }
        finally
        {
            HandlingPacket = false;
        }

        return true;
    }
}

[PacketHandler((byte)PacketType.InitialRewardProgress, HandlerType.Client)]
internal sealed class InitialRewardProgressHandler : BasePacketHandler<InitialRewardProgressPacket>
{
    protected override bool Handle(InitialRewardProgressPacket packet, IPEndPoint? _)
    {
        RewardProgressSync.ApplyInitial(packet);
        return false;
    }
}
