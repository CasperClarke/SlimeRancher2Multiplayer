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

[PacketHandler((byte)PacketType.PhaseMove, HandlerType.Client)]
internal sealed class PhaseMoveHandler : BasePacketHandler<PhaseMovePacket>
{
    protected override bool Handle(PhaseMovePacket packet, IPEndPoint? _)
    {
        HandlingPacket = true;
        try
        {
            PhaseSiteSync.ApplyMove(packet.FromSite, packet.ToSite);
        }
        finally
        {
            HandlingPacket = false;
        }

        return false;
    }
}

[PacketHandler((byte)PacketType.ZoneLoadState)]
internal sealed class ZoneLoadStateHandler : BasePacketHandler<ZoneLoadStatePacket>
{
    protected override bool Handle(ZoneLoadStatePacket packet, IPEndPoint? _)
    {
        ZoneOwnership.Apply(packet);
        return true;
    }
}

[PacketHandler((byte)PacketType.GingerPatches)]
internal sealed class GingerPatchesHandler : BasePacketHandler<GingerPatchesPacket>
{
    protected override bool Handle(GingerPatchesPacket packet, IPEndPoint? _)
    {
        GingerSync.Apply(packet);
        return true;
    }
}
