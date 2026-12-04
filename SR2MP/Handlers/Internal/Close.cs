using System.Net;
using SR2MP.Components.UI;
using SR2MP.Packets;
using SR2MP.Packets.Utils;

namespace SR2MP.Handlers.Internal;

[PacketHandler((byte)PacketType.Close, HandlerType.Client)]
internal sealed class CloseHandler : BasePacketHandler<ClosePacket>
{
    protected override bool Handle(ClosePacket packet, IPEndPoint? clientEp)
    {
        SrLogger.LogMessage("Server closed, disconnecting!");

        // Sent a few times; the first one disconnects.
        if (!Main.Client.IsConnected)
            return false;

        Main.Client.Disconnect();

        // The chat (which says why) can be closed.
        MultiplayerUI.ShowConnectionAlert(SR2MP.Client.SR2MPClient.HostClosedAlert,
            "The host closed the connection. You left the world.", false, 15);
        return false;
    }
}