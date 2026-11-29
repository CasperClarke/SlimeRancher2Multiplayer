using System.Net;
using SR2MP.Handlers.Internal;
using SR2MP.Packets.Gadget;
using SR2MP.Packets.Utils;
using SR2MP.Shared.Managers;

namespace SR2MP.Handlers.Gadget;

[PacketHandler((byte)PacketType.SlimeballGoal)]
internal sealed class SlimeballGoalHandler : BasePacketHandler<SlimeballGoalPacket>
{
    protected override bool Handle(SlimeballGoalPacket packet, IPEndPoint? _)
    {
        NetworkToyManager.ApplyGoal(packet);
        return true;
    }
}

[PacketHandler((byte)PacketType.Seesaw)]
internal sealed class SeesawHandler : BasePacketHandler<SeesawPacket>
{
    protected override bool Handle(SeesawPacket packet, IPEndPoint? _)
    {
        NetworkToyManager.ApplySeesaw(packet);
        return true;
    }
}
