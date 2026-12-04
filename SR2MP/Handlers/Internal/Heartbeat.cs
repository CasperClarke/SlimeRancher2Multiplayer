using System.Net;
using SR2MP.Packets;
using SR2MP.Packets.Utils;

namespace SR2MP.Handlers.Internal;

// A player's game checking that the host still takes its packets, after some were lost. It is sent
// reliably, so the acknowledgement (sent when it arrives) is the answer; nothing else to do.
[PacketHandler((byte)PacketType.Heartbeat, HandlerType.Server)]
internal sealed class HeartbeatHandler : BasePacketHandler<EmptyPacket>
{
    protected override bool Handle(EmptyPacket packet, IPEndPoint? clientEp) => false;
}
