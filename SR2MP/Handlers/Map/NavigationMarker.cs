using System.Net;
using SR2MP.Handlers.Internal;
using SR2MP.Packets.Utils;
using SR2MP.Packets.World;
using SR2MP.Patches.Map;

namespace SR2MP.Handlers.Map;

[PacketHandler((byte)PacketType.NavigationMarker)]
internal sealed class NavigationMarkerHandler : BasePacketHandler<NavigationMarkerPacket>
{
    protected override bool Handle(NavigationMarkerPacket packet, IPEndPoint? _)
    {
        NavigationMarkerSync.Apply(packet);
        return true;
    }
}
