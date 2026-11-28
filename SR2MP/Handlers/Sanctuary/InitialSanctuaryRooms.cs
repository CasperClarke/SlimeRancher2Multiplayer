using System.Net;
using SR2MP.Handlers.Internal;
using SR2MP.Packets.Sanctuary;
using SR2MP.Packets.Utils;
using SR2MP.Shared.Managers;

namespace SR2MP.Handlers.Sanctuary;

[PacketHandler((byte)PacketType.InitialSanctuaryRooms, HandlerType.Client)]
internal sealed class InitialSanctuaryRoomsHandler : BasePacketHandler<InitialSanctuaryRoomsPacket>
{
    protected override bool Handle(InitialSanctuaryRoomsPacket packet, IPEndPoint? _)
    {
        if (!NetworkActorManager.DeferDuringSceneLoad(() => NetworkSanctuaryManager.ApplyInitialPacket(packet)))
            NetworkSanctuaryManager.ApplyInitialPacket(packet);

        return false;
    }
}
