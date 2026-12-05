using System.Collections;
using System.Net;
using System.Text;
using System.Text.Json;
using MelonLoader.Utils;
using Il2CppMonomiPark.SlimeRancher.Player;
using SR2MP.Packets.Player;
using Unity.Mathematics;

namespace SR2MP.Shared.Managers;

/// <summary>
/// Keeps each joining player's vacpack on the host, per host save, so it no longer depends
/// on which save file they joined with.
///
/// Clients send their vacpack to the host whenever it changes (at most every <see cref="SendInterval"/> seconds).
/// The host writes it to UserData/SR2MP/Inventories/&lt;host save&gt;/&lt;player id&gt;.json and sends it back when
/// that player joins again. Clients only start sending after the host's copy has been applied,
/// so the save they joined with can never overwrite it.
///
/// Every change gets a higher revision. The joining player also keeps the last vacpack they had in
/// each host's world (UserData/SR2MP/Inventories/_joined/&lt;host save&gt;.json). When the connection
/// dropped, what they picked up in the last seconds before it never reached the host, and joining
/// again put the host's older copy back. Now the newer of the two is kept.
/// </summary>
internal static class PlayerInventoryManager
{
    private const float SendInterval = 2f;

    // Sent again this often even when nothing changed: a copy lost while the connection was down
    // was otherwise never sent again until the vacpack changed.
    private const float ResendInterval = 10f;

    // Give the rest of the join sync (vacpack upgrades in particular) time to apply first.
    private const float ApplyDelay = 1.5f;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    // Client state
    private static bool restored;
    private static string? lastSentSignature;
    private static float nextSendTime;
    private static float nextResendTime;
    private static int revision;
    private static string joinedSaveKey = string.Empty;

    /// <summary>The vacpack a joining player last had in a host's world, kept here between connections.</summary>
    internal sealed class JoinedCopy
    {
        public int Revision { get; set; }
        public List<InventorySlot> Slots { get; set; } = new();
    }

    // Host save -> last vacpack this game had there.
    private static readonly Dictionary<string, JoinedCopy> JoinedCopies = new();

    // Host state: save -> player id -> stored copy
    private static readonly Dictionary<string, Dictionary<string, JoinedCopy>> Stored = new();

    private static Dictionary<string, IdentifiableType>? typesByReferenceId;

    #region Client

    /// <summary>Called when connecting, so nothing is sent until the host's copy has arrived.</summary>
    internal static void ResetClient()
    {
        restored = false;
        lastSentSignature = null;
        nextSendTime = 0f;
        nextResendTime = 0f;
    }

    /// <summary>Called every frame by the local player.</summary>
    internal static void Tick()
    {
        if (Main.Server.IsRunning)
            return;

        if (!Main.Client.IsJoined)
        {
            restored = false;
            lastSentSignature = null;
            return;
        }

        if (!restored || UnityEngine.Time.unscaledTime < nextSendTime)
            return;

        nextSendTime = UnityEngine.Time.unscaledTime + SendInterval;

        try
        {
            var slots = ReadLocalSlots();
            if (slots == null)
                return;

            var signature = Signature(slots);
            var changed = signature != lastSentSignature;

            if (!changed && UnityEngine.Time.unscaledTime < nextResendTime)
                return;

            if (changed)
            {
                // The first send after joining is what was applied on join, not a change.
                if (lastSentSignature != null)
                    revision++;

                lastSentSignature = signature;
                KeepJoinedCopy(slots);
            }

            nextResendTime = UnityEngine.Time.unscaledTime + ResendInterval;
            Main.SendToAllOrServer(new PlayerInventoryPacket { Slots = slots, Revision = revision });
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Failed to send vacpack contents: {ex.Message}");
        }
    }

    internal static void ApplyInitial(InitialPlayerInventoryPacket packet)
        => StartCoroutine(ApplyInitialDelayed(packet));

    private static IEnumerator ApplyInitialDelayed(InitialPlayerInventoryPacket packet)
    {
        var applyAt = UnityEngine.Time.unscaledTime + ApplyDelay;
        while (UnityEngine.Time.unscaledTime < applyAt)
            yield return null;

        joinedSaveKey = packet.SaveKey ?? string.Empty;
        revision = packet.HasData ? packet.Revision : 0;

        try
        {
            var kept = LoadJoinedCopy(joinedSaveKey);

            // Newer than the host's: changes made just before the connection dropped never reached it.
            if (kept != null && kept.Revision > (packet.HasData ? packet.Revision : -1))
            {
                ApplyLocalSlots(kept.Slots);
                revision = kept.Revision;
                SrLogger.LogMessage(
                    $"Kept your vacpack from before the connection dropped (revision {kept.Revision}); the host's copy was older ({(packet.HasData ? packet.Revision.ToString() : "none")}).");
            }
            else if (packet.HasData)
            {
                ApplyLocalSlots(packet.Slots);
                SrLogger.LogMessage("Restored your vacpack from the host.");
            }
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Failed to restore vacpack from the host: {ex.Message}");
        }
        finally
        {
            restored = true;
            lastSentSignature = null;
            nextSendTime = 0f;
            nextResendTime = 0f;
        }
    }

    private static void KeepJoinedCopy(List<InventorySlot> slots)
    {
        if (string.IsNullOrEmpty(joinedSaveKey))
            return;

        var copy = new JoinedCopy { Revision = revision, Slots = slots };
        JoinedCopies[joinedSaveKey] = copy;

        // On disk as well, so it survives the game closing or crashing.
        try
        {
            var path = JoinedCopyPath(joinedSaveKey);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            var tempPath = path + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(copy, JsonOptions));
            File.Move(tempPath, path, true);
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Could not keep a copy of the vacpack: {ex.Message}");
        }
    }

    private static JoinedCopy? LoadJoinedCopy(string saveKey)
    {
        if (string.IsNullOrEmpty(saveKey))
            return null;

        if (JoinedCopies.TryGetValue(saveKey, out var cached))
            return cached;

        try
        {
            var path = JoinedCopyPath(saveKey);
            if (!File.Exists(path))
                return null;

            var copy = JsonSerializer.Deserialize<JoinedCopy>(File.ReadAllText(path));
            if (copy?.Slots == null)
                return null;

            JoinedCopies[saveKey] = copy;
            return copy;
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Could not read the kept vacpack: {ex.Message}");
            return null;
        }
    }

    private static string JoinedCopyPath(string saveKey)
        => Path.Combine(MelonEnvironment.UserDataDirectory, "SR2MP", "Inventories", "_joined", Sanitize(saveKey) + ".json");

    private static AmmoSlotManager? LocalAmmo =>
        SceneContext.Instance && SceneContext.Instance.PlayerState ? SceneContext.Instance.PlayerState.Ammo : null;

    private static List<InventorySlot>? ReadLocalSlots()
    {
        var slots = LocalAmmo?._ammoModel?.Slots;
        if (slots == null)
            return null;

        var result = new List<InventorySlot>(slots.Count);

        for (var i = 0; i < slots.Count; i++)
        {
            var slot = slots[i];
            var empty = slot == null || slot._count <= 0 || !slot._id;

            if (empty)
            {
                result.Add(new InventorySlot());
                continue;
            }

            var emotions = slot!.Emotions;
            result.Add(new InventorySlot
            {
                ItemId = slot._id.ReferenceId ?? string.Empty,
                Count = slot._count,
                Radiant = slot.Radiant,
                Emotions = new[] { emotions.x, emotions.y, emotions.z, emotions.w }
            });
        }

        return result;
    }

    private static void ApplyLocalSlots(List<InventorySlot> stored)
    {
        var ammo = LocalAmmo;
        var model = ammo?._ammoModel;
        var slots = model?.Slots;
        if (slots == null)
            return;

        HandlingPacket = true;

        try
        {
            for (var i = 0; i < slots.Count; i++)
            {
                var slot = slots[i];
                if (slot == null)
                    continue;

                var data = i < stored.Count ? stored[i] : null;
                var type = data != null && data.Count > 0 ? FindType(data.ItemId) : null;

                if (type == null)
                {
                    slot._id = null;
                    slot._count = 0;
                    slot.Radiant = false;
                }
                else
                {
                    slot._id = type;
                    slot._count = data!.Count;
                    slot.Radiant = data.Radiant;

                    var e = data.Emotions ?? Array.Empty<float>();
                    slot.Emotions = new float4(
                        e.Length > 0 ? e[0] : 0f,
                        e.Length > 1 ? e[1] : 0f,
                        e.Length > 2 ? e[2] : 0f,
                        e.Length > 3 ? e[3] : 0f);
                }

                try { model!.OnOnAmmoChanged(slot); }
                catch { /* only refreshes the HUD */ }
            }
        }
        finally
        {
            HandlingPacket = false;
        }
    }

    private static IdentifiableType? FindType(string referenceId)
    {
        if (string.IsNullOrEmpty(referenceId))
            return null;

        if (typesByReferenceId == null || !typesByReferenceId.TryGetValue(referenceId, out var cached) || !cached)
        {
            typesByReferenceId = new Dictionary<string, IdentifiableType>();
            foreach (var type in ActorManager.ActorTypes.Values)
            {
                if (type && !string.IsNullOrEmpty(type.ReferenceId))
                    typesByReferenceId[type.ReferenceId] = type;
            }
        }

        if (typesByReferenceId.TryGetValue(referenceId, out var found))
            return found;

        SrLogger.LogWarning($"Unknown vacpack item '{referenceId}', leaving that slot empty.");
        return null;
    }

    private static string Signature(List<InventorySlot> slots)
    {
        var builder = new StringBuilder();
        foreach (var slot in slots)
        {
            builder.Append(slot.ItemId).Append(':').Append(slot.Count).Append(':').Append(slot.Radiant ? 1 : 0);
            foreach (var emotion in slot.Emotions)
                builder.Append(':').Append(MathF.Round(emotion, 2));
            builder.Append('|');
        }

        return builder.ToString();
    }

    #endregion

    #region Host

    /// <summary>Sends a joining player the vacpack stored for them in this save (always sent, so they know when to start syncing).</summary>
    internal static void SendInitial(string playerId, IPEndPoint endPoint)
    {
        var packet = new InitialPlayerInventoryPacket { SaveKey = CurrentSaveKey() };

        try
        {
            var stored = Load(playerId);
            if (stored != null)
            {
                packet.HasData = true;
                packet.Revision = stored.Revision;
                packet.Slots = stored.Slots;
            }
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Failed to load stored vacpack for {playerId}: {ex.Message}");
        }

        Main.Server.SendToClient(packet, endPoint);
    }

    internal static void Store(string playerId, List<InventorySlot> slots, int slotsRevision)
    {
        if (string.IsNullOrEmpty(playerId))
            return;

        // A copy resent after a newer one already arrived.
        List<InventorySlot>? previous = null;
        try
        {
            var current = Load(playerId);
            if (current != null && slotsRevision < current.Revision)
                return;

            if (current != null && slotsRevision == current.Revision)
                previous = current.Slots;
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Could not read the stored vacpack for {playerId}: {ex.Message}");
        }

        var save = CurrentSaveKey();
        if (!Stored.TryGetValue(save, out var players))
            Stored[save] = players = new Dictionary<string, JoinedCopy>();

        var copy = new JoinedCopy { Revision = slotsRevision, Slots = slots };
        players[playerId] = copy;

        // The periodic resend of an unchanged vacpack: nothing new to write.
        if (previous != null && Signature(previous) == Signature(slots))
            return;

        try
        {
            var path = FilePath(save, playerId);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            var tempPath = path + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(copy, JsonOptions));
            File.Move(tempPath, path, true);
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Failed to save vacpack for {playerId}: {ex.Message}");
        }
    }

    private static JoinedCopy? Load(string playerId)
    {
        var save = CurrentSaveKey();
        if (Stored.TryGetValue(save, out var players) && players.TryGetValue(playerId, out var cached))
            return cached;

        var path = FilePath(save, playerId);
        if (!File.Exists(path))
            return null;

        var json = File.ReadAllText(path);
        JoinedCopy? copy;

        // Files from before revisions were kept hold just the slots.
        if (json.TrimStart().StartsWith("["))
        {
            var slots = JsonSerializer.Deserialize<List<InventorySlot>>(json);
            copy = slots == null ? null : new JoinedCopy { Revision = 0, Slots = slots };
        }
        else
        {
            copy = JsonSerializer.Deserialize<JoinedCopy>(json);
        }

        if (copy?.Slots == null)
            return null;

        if (!Stored.TryGetValue(save, out players))
            Stored[save] = players = new Dictionary<string, JoinedCopy>();

        players[playerId] = copy;
        return copy;
    }

    internal static string CurrentSaveKey()
    {
        try
        {
            var director = GameContext.Instance.AutoSaveDirector;
            var metadata = director._currentGameMetadata;

            if (metadata != null && metadata.HasValue && !string.IsNullOrEmpty(metadata.Value.GameName))
                return metadata.Value.GameName;

            var saveName = director.CurrentSaveGameName();
            if (!string.IsNullOrEmpty(saveName))
                return saveName;
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Could not read the current save's name: {ex.Message}");
        }

        return "unknown_save";
    }

    private static string FilePath(string save, string playerId)
        => Path.Combine(MelonEnvironment.UserDataDirectory, "SR2MP", "Inventories", Sanitize(save), Sanitize(playerId) + ".json");

    internal static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }

    #endregion
}
