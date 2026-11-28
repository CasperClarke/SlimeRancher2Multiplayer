using System.Net;
using SR2MP.Handlers.Internal;
using SR2MP.Packets.Utils;
using SR2MP.Packets.World;
using SR2MP.Patches.World;

namespace SR2MP.Handlers.World;

[PacketHandler((byte)PacketType.PhaseSites, HandlerType.Client)]
internal sealed class PhaseSitesHandler : BasePacketHandler<PhaseSitesPacket>
{
    protected override bool Handle(PhaseSitesPacket packet, IPEndPoint? _)
    {
        HandlingPacket = true;
        try
        {
            PhaseSiteSync.Apply(packet.OccupiedSites);
        }
        finally
        {
            HandlingPacket = false;
        }

        return false;
    }
}
