using Il2CppMonomiPark.SlimeRancher.DataModel;

namespace SR2MP.Shared.Managers;

internal static partial class NetworkGadgetManager
{
    private static void EnsureWarpDepotLinked(WarpDepotModel? warpDepotModel)
    {
        if (warpDepotModel == null || warpDepotModel.linkedModel != null)
            return;

        try
        {
            var partnerModel = warpDepotModel.GetLinkedGadget()?.TryCast<WarpDepotModel>();
            if (partnerModel != null)
                LinkWarpDepotModels(warpDepotModel, partnerModel);
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Failed to link warp depot {warpDepotModel.actorId.Value}: {ex.Message}");
        }
    }

    /// <summary>
    /// The game marks the first depot of a pair as primary when it is placed; a depot created from the network
    /// never gets that. A depot still waiting for its partner must be primary, or saving the world throws on it.
    /// Call after linking: a depot with no partner yet is the first of its pair.
    /// </summary>
    internal static void MarkUnpairedDepotPrimary(GadgetModel? model)
    {
        var depot = model?.TryCast<WarpDepotModel>();
        if (depot == null)
            return;

        try
        {
            if (depot.linkedModel == null && depot.GetLinkedGadget() == null)
                depot.isPrimary = true;
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Failed to check warp depot {depot.actorId.Value} for a partner: {ex.Message}");
        }
    }

    private static void LinkWarpDepotModels(WarpDepotModel a, WarpDepotModel b)
    {
        // Fancy, I know
        a.linkedModel = b;
        b.linkedModel ??= a;
    }
}
