using System.Net;
using SR2MP.Handlers.Internal;
using SR2MP.Packets.Slime.Ringtail;
using SR2MP.Packets.Utils;
using SR2MP.Patches.Slime.Ringtail;

namespace SR2MP.Handlers.Slime;

[PacketHandler((byte)PacketType.RingtailStatue)]
internal sealed class RingtailStatueHandler : BasePacketHandler<RingtailStatuePacket>
{
    protected override bool Handle(RingtailStatuePacket packet, IPEndPoint? _)
    {
        RingtailStatueSync.Apply(packet);
        return true;
    }
}
