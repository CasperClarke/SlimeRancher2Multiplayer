using System.Net;
using SR2MP.Handlers.Internal;
using SR2MP.Packets.Economy;
using SR2MP.Packets.Utils;
using SR2MP.Patches.Economy;

namespace SR2MP.Handlers.Currency;

[PacketHandler((byte)PacketType.ShopPurchase)]
internal sealed class ShopPurchaseHandler : BasePacketHandler<ShopPurchasePacket>
{
    protected override bool Handle(ShopPurchasePacket packet, IPEndPoint? _)
    {
        HandlingPacket = true;

        try
        {
            ShopPurchaseSync.ApplyPurchase(packet.CategoryId, packet.Seed, packet.ItemId, packet.UnlockType, packet.Count);
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Failed to apply shop purchase: {ex.Message}");
        }
        finally
        {
            HandlingPacket = false;
        }

        return true;
    }
}

[PacketHandler((byte)PacketType.InitialShopPurchases, HandlerType.Client)]
internal sealed class InitialShopPurchasesHandler : BasePacketHandler<InitialShopPurchasesPacket>
{
    protected override bool Handle(InitialShopPurchasesPacket packet, IPEndPoint? _)
    {
        HandlingPacket = true;

        try
        {
            foreach (var category in packet.Categories)
            {
                try
                {
                    ShopPurchaseSync.ApplyCategory(category);
                }
                catch (Exception ex)
                {
                    SrLogger.LogDebug($"Failed to apply initial shop purchases: {ex.Message}");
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
