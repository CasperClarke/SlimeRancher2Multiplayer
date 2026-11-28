using System.Net;
using SR2MP.Handlers.Internal;
using SR2MP.Packets.Sanctuary;
using SR2MP.Packets.Utils;
using SR2MP.Patches.Sanctuary;

namespace SR2MP.Handlers.Sanctuary;

[PacketHandler((byte)PacketType.Caretaker)]
internal sealed class CaretakerHandler : BasePacketHandler<CaretakerPacket>
{
    protected override bool Handle(CaretakerPacket packet, IPEndPoint? _)
    {
        CaretakerSync.Apply(packet);
        return true;
    }
}
