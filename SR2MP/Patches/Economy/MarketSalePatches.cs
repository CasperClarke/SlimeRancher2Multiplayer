using HarmonyLib;
using Il2CppMonomiPark.SlimeRancher.Economy;
using SR2MP.Components.Actor;
using SR2MP.Packets.Economy;
using SR2MP.Packets.FX;
using SR2MP.Shared.Managers;

namespace SR2MP.Patches.Economy;

/// <summary>
/// Selling at the plort market. Every game sees the plort fall into the market, so each ran the sale:
/// money was added twice (or raced) and the plort was destroyed twice. Only the game that owns the
/// plort sells it now; the others see the sale effect and the plort's removal through packets.
/// A client's sale is reported to the host, whose count sets the next day's prices.
/// </summary>
[HarmonyPatch(typeof(ScorePlort))]
internal static class MarketSalePatches
{
    private static bool InMultiplayer => Main.Server.IsRunning || Main.Client.IsConnected;

    [HarmonyPrefix, HarmonyPatch(nameof(ScorePlort.OnTriggerEnter))]
    public static bool OnTriggerEnterPrefix(Collider col)
    {
        if (!InMultiplayer || HandlingPacket || !col)
            return true;

        var networkActor = col.GetComponentInParent<NetworkActor>();
        return !networkActor || networkActor.LocallyOwned;
    }

    [HarmonyPostfix, HarmonyPatch(nameof(ScorePlort.Deposit))]
    public static void DepositPostfix(
        ScorePlort __instance,
        ScorePlort.DepositResponse __result,
        bool wasDepositedByDrone,
        bool skipVisualsAndAudio)
    {
        if (!InMultiplayer || HandlingPacket || skipVisualsAndAudio || __result == null || __result.Deposits <= 0)
            return;

        try
        {
            var position = __instance.transform.position;
            Main.SendToAllOrServer(new WorldFXPacket
            {
                FX = WorldFXPacket.WorldFXType.SellPlort,
                Position = position
            });
            Main.SendToAllOrServer(new WorldFXPacket
            {
                FX = wasDepositedByDrone
                    ? WorldFXPacket.WorldFXType.SellPlortDroneSound
                    : WorldFXPacket.WorldFXType.SellPlortSound,
                Position = position
            });
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Could not share a market sale effect: {ex.Message}");
        }
    }
}

[HarmonyPatch(typeof(PlortEconomyDirector), nameof(PlortEconomyDirector.RegisterSold))]
internal static class OnPlortSold
{
    public static void Postfix(IdentifiableType id, int count, int price)
    {
        if (HandlingPacket || !Main.Client.IsConnected || !id)
            return;

        try
        {
            Main.Client.SendPacket(new PlortSoldPacket
            {
                Ident = NetworkActorManager.GetPersistentID(id),
                Count = count,
                Price = price
            });
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Could not report a plort sale to the host: {ex.Message}");
        }
    }
}
