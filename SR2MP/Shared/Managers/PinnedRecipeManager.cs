using System.Collections;
using System.Net;
using Il2CppMonomiPark.SlimeRancher.Persist;
using Il2CppMonomiPark.SlimeRancher.RecipePinning;
using MelonLoader.Utils;
using SR2MP.Packets.Player;

namespace SR2MP.Shared.Managers;

/// <summary>
/// The crafting recipe pinned to the screen is personal: each player keeps their own.
///
/// The host's pin lives in its own save as usual. A client's pin is kept on the host per host save
/// (UserData/SR2MP/PinnedRecipes/&lt;save&gt;/&lt;player id&gt;.txt), so it does not depend on which save
/// file the client joined with. On join the host sends it back and the client pins it again; after
/// that the client reports every change.
/// </summary>
internal static class PinnedRecipeManager
{
    // Give the rest of the join sync time to settle first, as for the vacpack.
    private const float ApplyDelay = 1.5f;

    // Client: the host's copy has been applied, so changes may be reported.
    private static bool restored;

    // Host: save -> player id -> recipe id ("" for nothing pinned)
    private static readonly Dictionary<string, Dictionary<string, string>> Stored = new();

    private static PinnedRecipeDirector? Director
        => SceneContext.Instance ? SceneContext.Instance.PinnedRecipeDirector : null;

    private static string CurrentId()
    {
        var recipe = SceneContext.Instance ? SceneContext.Instance.PlayerState?._model?.PinnedRecipe : null;
        if (recipe == null)
            return string.Empty;

        var provider = recipe.TryCast<IReferenceIdProvider>();
        return provider?.ReferenceId ?? string.Empty;
    }

    #region Client

    internal static void ResetClient() => restored = false;

    /// <summary>This player pinned or unpinned a recipe. Clients tell the host.</summary>
    internal static void OnChanged()
    {
        if (Main.Server.IsRunning || !Main.Client.IsJoined || !restored || HandlingPacket)
            return;

        Main.SendToAllOrServer(new PinnedRecipePacket { RecipeId = CurrentId() });
    }

    internal static void ApplyInitial(PinnedRecipePacket packet)
        => StartCoroutine(ApplyInitialDelayed(packet.HasStored, packet.RecipeId));

    private static IEnumerator ApplyInitialDelayed(bool hasStored, string id)
    {
        var applyAt = UnityEngine.Time.unscaledTime + ApplyDelay;
        while (UnityEngine.Time.unscaledTime < applyAt)
            yield return null;

        if (hasStored)
        {
            try
            {
                Pin(id);
            }
            catch (Exception ex)
            {
                SrLogger.LogWarning($"Could not restore your pinned recipe: {ex.Message}");
            }
        }

        restored = true;

        // Without a kept copy, the pin from the save this player joined with becomes theirs.
        try
        {
            Main.SendToAllOrServer(new PinnedRecipePacket { RecipeId = CurrentId() });
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Could not report your pinned recipe: {ex.Message}");
        }
    }

    private static void Pin(string id)
    {
        var director = Director;
        if (!director || CurrentId() == id)
            return;

        var wasHandling = HandlingPacket;
        HandlingPacket = true;

        try
        {
            if (string.IsNullOrEmpty(id))
            {
                director!.MonomiPark_SlimeRancher_RecipePinning_IPinnedRecipeManager_RemovePinnedRecipe();
                return;
            }

            var recipe = director!.RecipeFactory?.RecipeForReferenceId(id);
            if (recipe == null)
            {
                SrLogger.LogDebug($"Pinned recipe {id} is not known here; left unpinned.");
                return;
            }

            director.MonomiPark_SlimeRancher_RecipePinning_IPinnedRecipeManager_SetPinnedRecipe(recipe);
        }
        finally
        {
            HandlingPacket = wasHandling;
        }
    }

    #endregion

    #region Host

    /// <summary>Sends a joining player the pin kept for them in this save (always sent).</summary>
    internal static void SendInitial(string playerId, IPEndPoint endPoint)
    {
        var packet = new PinnedRecipePacket { Initial = true };

        try
        {
            var stored = Load(playerId);
            packet.HasStored = stored != null;
            packet.RecipeId = stored ?? string.Empty;
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Could not load the pinned recipe kept for {playerId}: {ex.Message}");
        }

        Main.Server.SendToClient(packet, endPoint);
    }

    /// <summary>Keeps a client's pin. Never touches the host's own.</summary>
    internal static void Store(string playerId, string id)
    {
        if (string.IsNullOrEmpty(playerId))
            return;

        id ??= string.Empty;

        try
        {
            if (Load(playerId) == id)
                return;
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Could not read the pinned recipe kept for {playerId}: {ex.Message}");
        }

        Cache(playerId, id);

        try
        {
            var path = FilePath(PlayerInventoryManager.CurrentSaveKey(), playerId);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            var tempPath = path + ".tmp";
            File.WriteAllText(tempPath, id);
            File.Move(tempPath, path, true);
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Could not save the pinned recipe for {playerId}: {ex.Message}");
        }
    }

    // Null when nothing is kept for this player yet.
    private static string? Load(string playerId)
    {
        var save = PlayerInventoryManager.CurrentSaveKey();
        if (Stored.TryGetValue(save, out var players) && players.TryGetValue(playerId, out var cached))
            return cached;

        var path = FilePath(save, playerId);
        if (!File.Exists(path))
            return null;

        var id = File.ReadAllText(path).Trim();
        Cache(playerId, id);
        return id;
    }

    private static void Cache(string playerId, string id)
    {
        var save = PlayerInventoryManager.CurrentSaveKey();
        if (!Stored.TryGetValue(save, out var players))
            Stored[save] = players = new Dictionary<string, string>();

        players[playerId] = id;
    }

    private static string FilePath(string save, string playerId)
        => Path.Combine(MelonEnvironment.UserDataDirectory, "SR2MP", "PinnedRecipes",
            PlayerInventoryManager.Sanitize(save), PlayerInventoryManager.Sanitize(playerId) + ".txt");

    #endregion
}
