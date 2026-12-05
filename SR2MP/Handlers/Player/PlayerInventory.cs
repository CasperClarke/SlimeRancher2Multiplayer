using System.Net;
using SR2MP.Handlers.Internal;
using SR2MP.Packets.Player;
using SR2MP.Packets.Utils;
using SR2MP.Shared.Managers;

namespace SR2MP.Handlers.Player;

[PacketHandler((byte)PacketType.PlayerInventory, HandlerType.Server)]
internal sealed class PlayerInventoryHandler : BasePacketHandler<PlayerInventoryPacket>
{
    protected override bool Handle(PlayerInventoryPacket packet, IPEndPoint? clientEp)
    {
        if (clientEp == null || !Main.Server.ClientManager.TryGetClient(clientEp, out var client) || client == null)
            return false;

        PlayerInventoryManager.Store(client.PlayerId, packet.Slots, packet.Revision);

        // Only the host keeps this, nobody else needs it.
        return false;
    }
}

[PacketHandler((byte)PacketType.InitialPlayerInventory, HandlerType.Client)]
internal sealed class InitialPlayerInventoryHandler : BasePacketHandler<InitialPlayerInventoryPacket>
{
    protected override bool Handle(InitialPlayerInventoryPacket packet, IPEndPoint? _)
    {
        PlayerInventoryManager.ApplyInitial(packet);
        return false;
    }
}
