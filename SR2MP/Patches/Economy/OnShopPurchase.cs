using HarmonyLib;
using Il2CppMonomiPark.SlimeRancher.DataModel;
using Il2CppMonomiPark.SlimeRancher.Economy;
using Il2CppMonomiPark.SlimeRancher.Shop;
using Il2CppMonomiPark.SlimeRancher.Shop.Runtime;
using SR2MP.Packets.Economy;

namespace SR2MP.Patches.Economy;

/// <summary>
/// Shop stock is picked from the synced game time, so every player already sees the same items.
/// What differs is how many of each limited item has been bought, which this mirrors.
/// </summary>
internal static class ShopPurchaseSync
{
    internal static ShopDataModel? Model =>
        SceneContext.Instance ? SceneContext.Instance.PlayerState?._model?.ShopData : null;

    private static ShopDataItemInfo MakeItemInfo(string itemId, int unlockType)
    {
        var uniqueId = new ShopItemId(itemId);
        return new ShopDataItemInfo(ref uniqueId, (AcquireGadgetType)unlockType);
    }

    /// <summary>
    /// Gets the purchases tracked for a category, matching what the game does itself:
    /// a different seed means the shop has restocked, so the old purchases no longer count.
    /// </summary>
    private static ShopDataPurchaseSet? GetOrCreateSet(ShopDataModel model, string categoryId, int seed)
    {
        var sets = model._shopPurchasesByCategory;
        if (sets == null)
            return null;

        if (sets.TryGetValue(categoryId, out var set) && set != null)
        {
            if (set.Seed != seed)
                set.ClearPurchases(seed);

            return set;
        }

        set = new ShopDataPurchaseSet
        {
            _categoryIdentifier = categoryId,
            _seed = seed,
            _purchases = new CppCollections.List<ShopDataPurchaseEntry>()
        };
        sets.Add(categoryId, set);

        return set;
    }

    /// <summary>Applies a purchase made by another player. Call with HandlingPacket set.</summary>
    internal static void ApplyPurchase(string categoryId, int seed, string itemId, int unlockType, int count)
    {
        var model = Model;
        if (model == null || string.IsNullOrEmpty(categoryId) || string.IsNullOrEmpty(itemId) || count <= 0)
            return;

        var set = GetOrCreateSet(model, categoryId, seed);
        if (set == null)
            return;

        var itemInfo = MakeItemInfo(itemId, unlockType);
        set.AddPurchase(ref itemInfo, count);
    }

    /// <summary>Replaces a category's purchases with the host's. Call with HandlingPacket set.</summary>
    internal static void ApplyCategory(InitialShopPurchasesPacket.Category category)
    {
        var model = Model;
        if (model == null || string.IsNullOrEmpty(category.CategoryId))
            return;

        var set = GetOrCreateSet(model, category.CategoryId, category.Seed);
        if (set == null)
            return;

        set.ClearPurchases(category.Seed);

        foreach (var purchase in category.Purchases)
        {
            if (string.IsNullOrEmpty(purchase.ItemId) || purchase.Count <= 0)
                continue;

            var itemInfo = MakeItemInfo(purchase.ItemId, purchase.UnlockType);
            set.AddPurchase(ref itemInfo, purchase.Count);
        }
    }

    internal static List<InitialShopPurchasesPacket.Category> GetAll()
    {
        var categories = new List<InitialShopPurchasesPacket.Category>();
        var sets = Model?._shopPurchasesByCategory;
        if (sets == null)
            return categories;

        foreach (var pair in sets)
        {
            var set = pair.Value;
            if (set == null || string.IsNullOrEmpty(pair.Key))
                continue;

            var category = new InitialShopPurchasesPacket.Category
            {
                CategoryId = pair.Key,
                Seed = set.Seed
            };

            if (set.Purchases != null)
            {
                foreach (var entry in set.Purchases)
                {
                    var itemId = entry?.UniqueId.Id;
                    if (entry == null || string.IsNullOrEmpty(itemId) || entry.Count <= 0)
                        continue;

                    category.Purchases.Add(new InitialShopPurchasesPacket.Purchase
                    {
                        ItemId = itemId!,
                        UnlockType = (int)entry.UnlockType,
                        Count = entry.Count
                    });
                }
            }

            categories.Add(category);
        }

        return categories;
    }
}

// Don't patch ShopDataModel.TrackItemPurchase instead: it takes two non-blittable structs by
// reference ("in"), and Il2CppInterop's Harmony trampoline misreads those, which crashed the game
// outright on every purchase. This caller only takes a class and plain values, so it's safe to patch.
[HarmonyPatch(typeof(ShopDirector), nameof(ShopDirector.TrackItemPurchased))]
internal static class OnShopPurchase
{
    public static void Postfix(ShopRuntimeItem item, int count)
    {
        if (HandlingPacket || count <= 0 || item == null)
            return;

        if (!Main.Server.IsRunning && !Main.Client.IsConnected)
            return;

        try
        {
            var category = item.OwningCategory;
            var categoryId = category?.DescriptionAsset?.AssetGuid;
            var itemId = item.UniqueId?.Id;

            if (category == null || string.IsNullOrEmpty(categoryId) || string.IsNullOrEmpty(itemId))
            {
                SrLogger.LogWarning($"Shop purchase not shared: couldn't identify it (category '{categoryId}', item '{itemId}').");
                return;
            }

            // Use the seed the game just recorded the purchase under, so the other side resets the same way.
            var seed = category.LastSeedUsed;
            var sets = ShopPurchaseSync.Model?._shopPurchasesByCategory;
            if (sets != null && sets.TryGetValue(categoryId, out var set) && set != null)
                seed = set.Seed;

            Main.SendToAllOrServer(new ShopPurchasePacket
            {
                CategoryId = categoryId!,
                Seed = seed,
                ItemId = itemId!,
                UnlockType = (int)item.UnlockType,
                Count = count
            });

            SrLogger.LogMessage($"Shop purchase shared: {count}x {itemId}.");
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Failed to send shop purchase: {ex.Message}");
        }
    }
}
