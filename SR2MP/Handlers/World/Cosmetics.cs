using System.Net;
using SR2MP.Handlers.Internal;
using SR2MP.Packets.Utils;
using SR2MP.Packets.World;
using SR2MP.Patches.World;

namespace SR2MP.Handlers.World;

[PacketHandler((byte)PacketType.RanchPalette)]
internal sealed class RanchPaletteHandler : BasePacketHandler<RanchPalettePacket>
{
    protected override bool Handle(RanchPalettePacket packet, IPEndPoint? _)
    {
        HandlingPacket = true;
        try
        {
            CosmeticsSync.ApplyPalette(packet.TargetId, packet.PaletteId);
        }
        finally
        {
            HandlingPacket = false;
        }

        return true;
    }
}

[PacketHandler((byte)PacketType.SlimeAppearance)]
internal sealed class SlimeAppearanceHandler : BasePacketHandler<SlimeAppearancePacket>
{
    protected override bool Handle(SlimeAppearancePacket packet, IPEndPoint? _)
    {
        HandlingPacket = true;
        try
        {
            CosmeticsSync.ApplyAppearance(packet.Change, packet.SlimeId, packet.SaveSet);
        }
        finally
        {
            HandlingPacket = false;
        }

        return true;
    }
}

[PacketHandler((byte)PacketType.InitialCosmetics, HandlerType.Client)]
internal sealed class InitialCosmeticsHandler : BasePacketHandler<InitialCosmeticsPacket>
{
    protected override bool Handle(InitialCosmeticsPacket packet, IPEndPoint? _)
    {
        CosmeticsSync.ApplyInitial(packet);
        return false;
    }
}
