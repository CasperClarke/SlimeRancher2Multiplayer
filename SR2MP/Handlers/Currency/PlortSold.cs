using System.Net;
using SR2MP.Handlers.Internal;
using SR2MP.Packets.Economy;
using SR2MP.Packets.Utils;

namespace SR2MP.Handlers.Currency;

[PacketHandler((byte)PacketType.PlortSold, HandlerType.Server)]
internal sealed class PlortSoldHandler : BasePacketHandler<PlortSoldPacket>
{
    protected override bool Handle(PlortSoldPacket packet, IPEndPoint? _)
    {
        if (!ActorManager.ActorTypes.TryGetValue(packet.Ident, out var ident) || !ident)
            return false;

        var economy = SceneContext.Instance ? SceneContext.Instance.PlortEconomyDirector : null;
        if (!economy)
            return false;

        // The game's own bookkeeping, so the saturation is what selling on the host would give.
        // Money is shared on its own, so it is not touched here.
        HandlingPacket = true;
        try
        {
            economy!.RegisterSold(ident, packet.Count, packet.Price);
        }
        finally
        {
            HandlingPacket = false;
        }

        // Only the host's count sets prices, so nobody else needs it.
        return false;
    }
}
