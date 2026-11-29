using System.Net;
using SR2MP.Handlers.Internal;
using SR2MP.Packets.Pedia;
using SR2MP.Packets.Utils;

namespace SR2MP.Handlers.SlimePedia;

[PacketHandler((byte)PacketType.PediaPopup)]
internal sealed class PediaPopupHandler : BasePacketHandler<PediaPopupPacket>
{
    protected override bool Handle(PediaPopupPacket packet, IPEndPoint? _)
    {
        var lookup = GameContext.Instance.AutoSaveDirector._saveReferenceTranslation._pediaEntryLookup;
        if (string.IsNullOrEmpty(packet.ID) || !lookup.TryGetValue(packet.ID, out var entry) || !entry)
        {
            SrLogger.LogDebug($"Pedia entry {packet.ID} is unknown here; notification skipped");
            return true;
        }

        var pedia = SceneContext.Instance ? SceneContext.Instance.PediaDirector : null;
        if (!pedia)
            return true;

        HandlingPacket = true;
        try
        {
            // The unlock arrives first, but if it somehow hasn't, unlocking with a popup shows the
            // same notification.
            if (pedia!.IsUnlocked(entry))
                pedia.ShowPopupIfUnlocked(entry);
            else
                pedia.Unlock(entry, true);
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Failed to show Pedia notification {packet.ID}: {ex.Message}");
        }
        finally
        {
            HandlingPacket = false;
        }

        return true;
    }
}
