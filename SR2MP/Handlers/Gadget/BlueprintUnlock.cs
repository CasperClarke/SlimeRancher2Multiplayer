using System.Net;
using SR2MP.Handlers.Internal;
using SR2MP.Packets.Gadget;
using SR2MP.Packets.Utils;
using SR2MP.Patches.Gadget;

namespace SR2MP.Handlers.Gadget;

[PacketHandler((byte)PacketType.BlueprintUnlock)]
internal sealed class BlueprintUnlockHandler : BasePacketHandler<BlueprintUnlockPacket>
{
    protected override bool Handle(BlueprintUnlockPacket packet, IPEndPoint? _)
    {
        HandlingPacket = true;

        try
        {
            BlueprintSync.Unlock(packet.GadgetId, true);
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Failed to apply blueprint unlock: {ex.Message}");
        }
        finally
        {
            HandlingPacket = false;
        }

        return true;
    }
}

[PacketHandler((byte)PacketType.InitialBlueprints, HandlerType.Client)]
internal sealed class InitialBlueprintsHandler : BasePacketHandler<InitialBlueprintsPacket>
{
    protected override bool Handle(InitialBlueprintsPacket packet, IPEndPoint? _)
    {
        HandlingPacket = true;

        try
        {
            foreach (var gadgetId in packet.GadgetIds)
            {
                try
                {
                    BlueprintSync.Unlock(gadgetId, false);
                }
                catch (Exception ex)
                {
                    SrLogger.LogDebug($"Failed to apply initial blueprint {gadgetId}: {ex.Message}");
                }
            }
        }
        finally
        {
            HandlingPacket = false;
        }

        return false;
    }
}
