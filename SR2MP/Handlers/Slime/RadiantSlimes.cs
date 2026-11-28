using System.Net;
using SR2MP.Handlers.Internal;
using SR2MP.Packets.Slime;
using SR2MP.Packets.Utils;
using SR2MP.Shared.Managers;

namespace SR2MP.Handlers.Slime;

[PacketHandler((byte)PacketType.RadiantSlimes)]
internal sealed class RadiantSlimesHandler : BasePacketHandler<RadiantSlimesPacket>
{
    protected override bool Handle(RadiantSlimesPacket packet, IPEndPoint? _)
    {
        NetworkRadiantManager.Apply(packet);
        return true;
    }
}
