using System.Net;
using SR2MP.Handlers.Internal;
using SR2MP.Packets.Utils;
using SR2MP.Packets.World;
using SR2MP.Patches.World;

namespace SR2MP.Handlers.World;

[PacketHandler((byte)PacketType.InitialObjects)]
internal sealed class InitialObjectsHandler : BasePacketHandler<InitialObjectsPacket>
{
    protected override bool Handle(InitialObjectsPacket packet, IPEndPoint? _)
    {
        InitialObjectSync.Apply(packet);
        return true;
    }
}
