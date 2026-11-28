using System.Net;
using SR2MP.Handlers.Internal;
using SR2MP.Packets.Labyrinth;
using SR2MP.Packets.Utils;
using SR2MP.Patches.Labyrinth;

namespace SR2MP.Handlers.Labyrinth;

[PacketHandler((byte)PacketType.StabilizingField)]
internal sealed class StabilizingFieldHandler : BasePacketHandler<StabilizingFieldPacket>
{
    protected override bool Handle(StabilizingFieldPacket packet, IPEndPoint? _)
    {
        StabilizingFieldSync.Apply(packet.Fields);
        return true;
    }
}
