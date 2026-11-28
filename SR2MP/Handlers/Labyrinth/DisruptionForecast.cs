using System.Net;
using SR2MP.Handlers.Internal;
using SR2MP.Packets.Labyrinth;
using SR2MP.Packets.Utils;
using SR2MP.Patches.Labyrinth;

namespace SR2MP.Handlers.Labyrinth;

[PacketHandler((byte)PacketType.DisruptionForecast, HandlerType.Client)]
internal sealed class DisruptionForecastHandler : BasePacketHandler<DisruptionForecastPacket>
{
    protected override bool Handle(DisruptionForecastPacket packet, IPEndPoint? _)
    {
        DisruptionForecastSync.Apply(packet);
        return false;
    }
}
