using System.Collections;
using System.Net;
using System.Text.Json;
using Il2CppMonomiPark.SlimeRancher.DataModel;
using Il2CppMonomiPark.SlimeRancher.World.ResearchDrone;
using MelonLoader.Utils;
using SR2MP.Packets.World;

namespace SR2MP.Shared.Managers;

/// <summary>
/// Research drone logs are personal: each player sees as read only the logs they read themselves.
///
/// The host's own reads live in its world as usual and are never changed by anyone else. A client's
/// reads are kept on the host per host save (UserData/SR2MP/ResearchDrones/&lt;save&gt;/&lt;player id&gt;.json),
/// so they do not depend on which save file the client joined with. On join the host sends them,
/// the client marks those logs read, and then reports its full list and every new read after that.
/// </summary>
internal static class ResearchDroneManager
{
    // Give the rest of the join sync time to settle first, as for the vacpack.
    private const float ApplyDelay = 1.5f;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    // Client: the host's list has been applied, so reads may be reported.
    private static bool restored;

    // Host: save -> player id -> read log ids
    private static readonly Dictionary<string, Dictionary<string, HashSet<string>>> Stored = new();

    private static Il2CppSystem.Collections.Generic.Dictionary<string, ResearchDroneModel>? Models
    {
        get
        {
            try
            {
                return SceneContext.Instance && SceneContext.Instance.GameModel
                    ? SceneContext.Instance.GameModel.AllResearchDrones()
                    : null;
            }
            catch
            {
                return null;
            }
        }
    }

    #region Client

    internal static void ResetClient() => restored = false;

    /// <summary>A log was read on this game for the first time. Clients report it to the host.</summary>
    internal static void OnRead(ResearchDroneModel? model)
    {
        if (Main.Server.IsRunning || !Main.Client.IsJoined || !restored || model == null)
            return;

        var id = FindId(model);
        if (id == null)
            return;

        Main.SendToAllOrServer(new ResearchDronesPacket { ReadIds = new List<string> { id } });
    }

    internal static void ApplyInitial(ResearchDronesPacket packet)
        => StartCoroutine(ApplyInitialDelayed(packet.ReadIds));

    private static IEnumerator ApplyInitialDelayed(List<string> ids)
    {
        var applyAt = UnityEngine.Time.unscaledTime + ApplyDelay;
        while (UnityEngine.Time.unscaledTime < applyAt)
            yield return null;

        try
        {
            MarkRead(ids);
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Could not restore your research drone logs: {ex.Message}");
        }
        finally
        {
            restored = true;
        }

        // Logs this player read in the save they joined with count too.
        try
        {
            var all = ReadIds();
            if (all.Count > 0)
                Main.SendToAllOrServer(new ResearchDronesPacket { ReadIds = all });
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Could not report your research drone logs: {ex.Message}");
        }
    }

    private static void MarkRead(List<string> ids)
    {
        var gameModel = SceneContext.Instance ? SceneContext.Instance.GameModel : null;
        var models = Models;
        if (!gameModel || models == null || ids.Count == 0)
            return;

        var changed = new HashSet<IntPtr>();

        foreach (var id in ids)
        {
            if (string.IsNullOrEmpty(id))
                continue;

            // A drone in an area that has not loaded yet has no model; the game picks this one up
            // when the drone appears.
            if (!models.TryGetValue(id, out var model) || model == null)
                model = gameModel!.InitializeResearchDrone(id);

            if (model == null || model.read)
                continue;

            model.read = true;
            changed.Add(model.Pointer);
        }

        if (changed.Count == 0)
            return;

        // Drones already in the world only look at the model when they get it.
        foreach (var controller in UnityEngine.Object.FindObjectsOfType<ResearchDroneController>())
        {
            try
            {
                var model = controller ? controller._model : null;
                if (model != null && changed.Contains(model.Pointer))
                    controller!.SetModel(model);
            }
            catch (Exception ex)
            {
                SrLogger.LogDebug($"Could not refresh a research drone: {ex.Message}");
            }
        }

        SrLogger.LogMessage($"Restored {changed.Count} research drone log(s) you read before.");
    }

    private static List<string> ReadIds()
    {
        var result = new List<string>();
        var models = Models;
        if (models == null)
            return result;

        foreach (var entry in models)
        {
            if (entry.Value != null && entry.Value.read && !string.IsNullOrEmpty(entry.Key))
                result.Add(entry.Key);
        }

        return result;
    }

    private static string? FindId(ResearchDroneModel model)
    {
        var models = Models;
        if (models == null)
            return null;

        foreach (var entry in models)
        {
            if (entry.Value != null && entry.Value.Pointer == model.Pointer)
                return entry.Key;
        }

        return null;
    }

    #endregion

    #region Host

    /// <summary>Sends a joining player the logs stored for them in this save (always sent).</summary>
    internal static void SendInitial(string playerId, IPEndPoint endPoint)
    {
        var packet = new ResearchDronesPacket { Initial = true };

        try
        {
            packet.ReadIds = Load(playerId).ToList();
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Could not load the research drone logs stored for {playerId}: {ex.Message}");
        }

        Main.Server.SendToClient(packet, endPoint);
    }

    /// <summary>Adds logs a client read to what is stored for them. Never touches the host's world.</summary>
    internal static void Store(string playerId, List<string> ids)
    {
        if (string.IsNullOrEmpty(playerId) || ids.Count == 0)
            return;

        HashSet<string> read;
        try
        {
            read = Load(playerId);
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Could not read the research drone logs stored for {playerId}: {ex.Message}");
            read = new HashSet<string>();
            Cache(playerId, read);
        }

        var added = false;
        foreach (var id in ids)
        {
            if (!string.IsNullOrEmpty(id))
                added |= read.Add(id);
        }

        if (!added)
            return;

        try
        {
            var path = FilePath(PlayerInventoryManager.CurrentSaveKey(), playerId);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            var tempPath = path + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(read.OrderBy(x => x).ToList(), JsonOptions));
            File.Move(tempPath, path, true);
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Could not save the research drone logs for {playerId}: {ex.Message}");
        }
    }

    private static HashSet<string> Load(string playerId)
    {
        var save = PlayerInventoryManager.CurrentSaveKey();
        if (Stored.TryGetValue(save, out var players) && players.TryGetValue(playerId, out var cached))
            return cached;

        var read = new HashSet<string>();
        var path = FilePath(save, playerId);
        if (File.Exists(path))
        {
            var ids = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(path));
            if (ids != null)
                read.UnionWith(ids.Where(id => !string.IsNullOrEmpty(id)));
        }

        Cache(playerId, read);
        return read;
    }

    private static void Cache(string playerId, HashSet<string> read)
    {
        var save = PlayerInventoryManager.CurrentSaveKey();
        if (!Stored.TryGetValue(save, out var players))
            Stored[save] = players = new Dictionary<string, HashSet<string>>();

        players[playerId] = read;
    }

    private static string FilePath(string save, string playerId)
        => Path.Combine(MelonEnvironment.UserDataDirectory, "SR2MP", "ResearchDrones",
            PlayerInventoryManager.Sanitize(save), PlayerInventoryManager.Sanitize(playerId) + ".json");

    #endregion
}
