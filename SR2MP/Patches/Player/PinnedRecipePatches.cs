using HarmonyLib;
using Il2CppMonomiPark.SlimeRancher.RecipePinning;
using SR2MP.Shared.Managers;

namespace SR2MP.Patches.Player;

/// <summary>
/// Pinning or unpinning a crafting recipe (also the automatic unpin after crafting it). A client
/// tells the host, which keeps it for that player. See <see cref="PinnedRecipeManager"/>.
/// </summary>
[HarmonyPatch(typeof(PinnedRecipeDirector))]
internal static class PinnedRecipePatches
{
    [HarmonyPostfix]
    [HarmonyPatch(nameof(PinnedRecipeDirector.MonomiPark_SlimeRancher_RecipePinning_IPinnedRecipeManager_SetPinnedRecipe))]
    public static void SetPostfix() => Report();

    [HarmonyPostfix]
    [HarmonyPatch(nameof(PinnedRecipeDirector.MonomiPark_SlimeRancher_RecipePinning_IPinnedRecipeManager_RemovePinnedRecipe))]
    public static void RemovePostfix() => Report();

    private static void Report()
    {
        try
        {
            PinnedRecipeManager.OnChanged();
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Could not report your pinned recipe: {ex.Message}");
        }
    }
}
