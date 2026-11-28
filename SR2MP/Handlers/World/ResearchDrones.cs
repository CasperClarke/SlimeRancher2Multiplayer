using System.Net;
using SR2MP.Handlers.Internal;
using SR2MP.Packets.Utils;
using SR2MP.Packets.World;
using SR2MP.Shared.Managers;

namespace SR2MP.Handlers.World;

[PacketHandler((byte)PacketType.ResearchDrones)]
internal sealed class ResearchDronesHandler : BasePacketHandler<ResearchDronesPacket>
{
    protected override bool Handle(ResearchDronesPacket packet, IPEndPoint? clientEp)
    {
        if (IsServerSide)
        {
            if (clientEp != null && Main.Server.ClientManager.TryGetClient(clientEp, out var client) && client != null)
                ResearchDroneManager.Store(client.PlayerId, packet.ReadIds);
        }
        else if (packet.Initial)
        {
            ResearchDroneManager.ApplyInitial(packet);
        }

        // Personal to each player: never passed on.
        return false;
    }
}
