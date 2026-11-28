using System.Collections;
using HarmonyLib;
using SR2MP.Packets.World;

namespace SR2MP.Patches.World;

/// <summary>
/// Zone resets (crates, hidden items, ginger) run every time a zone loads and again at fixed
/// world-time intervals. Each player's game would roll its own set, so exactly one machine runs
/// each zone's reset and the spawned actors reach everyone through the normal actor sync:
/// <list type="bullet">
/// <item>Loading a zone: reset only if nobody else already has it loaded (otherwise keep theirs).</item>
/// <item>Timed reset: among the players who have the zone loaded, the host goes first, then the
/// lowest player id.</item>
/// </list>
/// </summary>
internal static class ZoneOwnership
{
    private sealed class RemoteState
    {
        public bool IsHost;
        public HashSet<string> Zones = new(StringComparer.Ordinal);
    }

    private static readonly Dictionary<string, RemoteState> Remote = new();
    private static readonly Dictionary<string, int> LocalCounts = new(StringComparer.Ordinal);

    /// <summary>Set while ZoneDirector.OnSceneGroupLoaded runs, to tell its resets apart from timed ones.</summary>
    internal static bool InSceneLoad;

    private static bool InMultiplayer => Main.Server.IsRunning || Main.Client.IsConnected;

    internal static string? ZoneId(ZoneDirector director)
    {
        try
        {
            var zone = director ? director.Zone : null;
            return zone ? zone!.ReferenceId : null;
        }
        catch
        {
            return null;
        }
    }

    internal static void OnDirectorLoaded(ZoneDirector director)
    {
        var id = ZoneId(director);
        if (string.IsNullOrEmpty(id))
            return;

        LocalCounts.TryGetValue(id!, out var count);
        LocalCounts[id!] = count + 1;
        if (count == 0)
            BroadcastLocal();
    }

    internal static void OnDirectorUnloaded(ZoneDirector director)
    {
        var id = ZoneId(director);
        if (string.IsNullOrEmpty(id) || !LocalCounts.TryGetValue(id!, out var count))
            return;

        if (count <= 1)
        {
            LocalCounts.Remove(id!);
            BroadcastLocal();
        }
        else
        {
            LocalCounts[id!] = count - 1;
        }
    }

    internal static ZoneLoadStatePacket CreateLocalPacket(bool wantsReply = false) => new()
    {
        PlayerId = LocalID,
        IsHost = Main.Server.IsRunning,
        WantsReply = wantsReply,
        Zones = LocalCounts.Keys.ToList()
    };

    /// <summary>Host only: every other player's known state, for a joining client.</summary>
    internal static List<ZoneLoadStatePacket> CreateRemotePackets()
        => Remote.Select(pair => new ZoneLoadStatePacket
        {
            PlayerId = pair.Key,
            IsHost = pair.Value.IsHost,
            Zones = pair.Value.Zones.ToList()
        }).ToList();

    private static void BroadcastLocal()
    {
        if (!InMultiplayer || HandlingPacket)
            return;

        try
        {
            Main.SendToAllOrServer(CreateLocalPacket());
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Failed to send zone load state: {ex.Message}");
        }
    }

    internal static void Apply(ZoneLoadStatePacket packet)
    {
        if (string.IsNullOrEmpty(packet.PlayerId) || packet.PlayerId == LocalID)
            return;

        Remote[packet.PlayerId] = new RemoteState
        {
            IsHost = packet.IsHost,
            Zones = new HashSet<string>(packet.Zones, StringComparer.Ordinal)
        };

        if (packet.WantsReply && !Main.Server.IsRunning)
        {
            try { Main.SendToAllOrServer(CreateLocalPacket()); }
            catch (Exception ex) { SrLogger.LogDebug($"Failed to reply with zone load state: {ex.Message}"); }
        }
    }

    internal static void Clear() => Remote.Clear();

    /// <summary>Other players still in the session, whether they are the host, and the zones they have loaded.</summary>
    internal static IEnumerable<(string Id, bool IsHost, HashSet<string> Zones)> OtherPlayers()
        => Remote
            .Where(pair => PlayerManager.CheckPlayerExists(pair.Key))
            .Select(pair => (pair.Key, pair.Value.IsHost, pair.Value.Zones));

    /// <summary>Whether this machine should run the reset that is about to happen in this zone.</summary>
    internal static bool ShouldRunReset(ZoneDirector director)
    {
        if (!InMultiplayer)
            return true;

        var id = ZoneId(director);
        if (string.IsNullOrEmpty(id))
            return true;

        var others = Remote
            .Where(pair => pair.Value.Zones.Contains(id!) && PlayerManager.CheckPlayerExists(pair.Key))
            .ToList();

        if (others.Count == 0)
            return true;

        // Someone is already in this zone: keep the crates and ginger they have.
        if (InSceneLoad)
            return false;

        if (Main.Server.IsRunning)
            return true;

        if (others.Any(pair => pair.Value.IsHost))
            return false;

        return others.All(pair => string.CompareOrdinal(LocalID, pair.Key) < 0);
    }
}

[HarmonyPatch(typeof(ZoneDirector), nameof(ZoneDirector.Awake))]
internal static class ZoneDirectorAwake
{
    public static void Postfix(ZoneDirector __instance) => ZoneOwnership.OnDirectorLoaded(__instance);
}

[HarmonyPatch(typeof(ZoneDirector), nameof(ZoneDirector.OnDestroy))]
internal static class ZoneDirectorDestroy
{
    public static void Prefix(ZoneDirector __instance) => ZoneOwnership.OnDirectorUnloaded(__instance);
}

[HarmonyPatch(typeof(ZoneDirector), nameof(ZoneDirector.OnSceneGroupLoaded))]
internal static class ZoneDirectorSceneLoaded
{
    public static void Prefix() => ZoneOwnership.InSceneLoad = true;

    public static void Postfix(ZoneDirector __instance)
    {
        // Evaluated with InSceneLoad still set, so this matches what the reset gates decided.
        var keptOthers = !ZoneOwnership.ShouldRunReset(__instance);
        ZoneOwnership.InSceneLoad = false;

        // Another player kept their ginger; show it here too.
        if (keptOthers)
            GingerSync.ShowCurrent(__instance);
    }

    public static Exception? Finalizer(Exception? __exception)
    {
        ZoneOwnership.InSceneLoad = false;
        return __exception;
    }
}

[HarmonyPatch(typeof(ZoneDirector), nameof(ZoneDirector.ResetCrates))]
internal static class ZoneResetCratesGate
{
    public static bool Prefix(ZoneDirector __instance) => ZoneOwnership.ShouldRunReset(__instance);
}

[HarmonyPatch(typeof(ZoneDirector), nameof(ZoneDirector.ResetAuxItems))]
internal static class ZoneResetAuxItemsGate
{
    public static bool Prefix(ZoneDirector __instance) => ZoneOwnership.ShouldRunReset(__instance);
}

[HarmonyPatch(typeof(ZoneDirector), nameof(ZoneDirector.ResetGingerPatches))]
internal static class ZoneResetGingerGate
{
    public static bool Prefix(ZoneDirector __instance, out bool __state)
    {
        __state = ZoneOwnership.ShouldRunReset(__instance);
        return __state;
    }

    public static void Postfix(ZoneDirector __instance, bool __state)
    {
        if (__state)
            GingerSync.SendReset(__instance);
    }
}

/// <summary>
/// The ginger itself is an actor and syncs on its own. This shows the patch it grows from and
/// attaches the ginger to it on the other players' machines, the same as on the machine that grew it.
/// </summary>
internal static class GingerSync
{
    private const int Attempts = 10;
    private const float RetryDelay = 0.5f;

    /// <summary>Patch id to the ginger actor growing there.</summary>
    private static readonly Dictionary<string, long> Grown = new(StringComparer.Ordinal);

    private static bool InMultiplayer => Main.Server.IsRunning || Main.Client.IsConnected;

    private static long GingerActorId(GingerPatchNode node)
    {
        var body = node.SpawnJoint ? node.SpawnJoint.connectedBody : null;
        if (!body)
            return 0;

        var actor = body!.GetComponent<IdentifiableActor>();
        return actor ? actor.GetActorId().Value : 0;
    }

    internal static void SendReset(ZoneDirector director)
    {
        if (!InMultiplayer || HandlingPacket)
            return;

        try
        {
            var packet = new GingerPatchesPacket();
            foreach (var node in director._gingerPatches)
            {
                if (node)
                    packet.Patches.Add(node.Id);
            }

            foreach (var node in director._currentGingerPatchNodes)
            {
                var actorId = node ? GingerActorId(node) : 0;
                if (actorId != 0)
                    packet.Grown.Add(new GingerPatchEntry { PatchId = node.Id, ActorId = actorId });
            }

            Record(packet);
            Main.SendToAllOrServer(packet);
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Failed to send ginger patches: {ex.Message}");
        }
    }

    private static void Record(GingerPatchesPacket packet)
    {
        foreach (var id in packet.Patches)
            Grown.Remove(id);
        foreach (var entry in packet.Grown)
            Grown[entry.PatchId] = entry.ActorId;
    }

    internal static GingerPatchesPacket CreateInitialPacket() => new()
    {
        Patches = Grown.Keys.ToList(),
        Grown = Grown.Select(pair => new GingerPatchEntry { PatchId = pair.Key, ActorId = pair.Value }).ToList()
    };

    internal static void Apply(GingerPatchesPacket packet)
    {
        Record(packet);

        var touched = new HashSet<string>(packet.Patches, StringComparer.Ordinal);
        foreach (var entry in packet.Grown)
            touched.Add(entry.PatchId);

        // The ginger actors are spawned a frame after this packet is sent, so give them time to arrive.
        StartCoroutine(ShowWhenReady(touched));
    }

    internal static void ShowCurrent(ZoneDirector director)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in director._gingerPatches)
        {
            if (node)
                ids.Add(node.Id);
        }

        StartCoroutine(ShowWhenReady(ids));
    }

    private static IEnumerator ShowWhenReady(HashSet<string> patchIds)
    {
        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            var pending = false;
            var last = attempt == Attempts;

            foreach (var node in FindNodes(patchIds))
            {
                try
                {
                    if (!Show(node, last))
                        pending = true;
                }
                catch (Exception ex)
                {
                    SrLogger.LogDebug($"Failed to show ginger patch: {ex.Message}");
                }
            }

            if (!pending)
                yield break;

            yield return new WaitForSeconds(RetryDelay);
        }
    }

    private static IEnumerable<GingerPatchNode> FindNodes(HashSet<string> patchIds)
    {
        var result = new List<GingerPatchNode>();
        foreach (var node in UnityEngine.Object.FindObjectsOfType<GingerPatchNode>())
        {
            if (node && patchIds.Contains(node.Id))
                result.Add(node);
        }
        return result;
    }

    /// <summary>Returns false while the ginger actor for a grown patch hasn't arrived yet.</summary>
    private static bool Show(GingerPatchNode node, bool giveUp)
    {
        if (!Grown.TryGetValue(node.Id, out var actorId))
        {
            if (!node.SpawnJoint || !node.SpawnJoint.connectedBody)
                node.HidePatch();
            return true;
        }

        // Already attached (Grow would destroy whatever is attached, so never call it twice).
        if (node.SpawnJoint && node.SpawnJoint.connectedBody)
            return true;

        if (!ActorManager.Actors.TryGetValue(actorId, out var model)
            || !model.TryGetNetworkComponent(out var networkActor)
            || !networkActor)
        {
            if (giveUp)
                node.HidePatch();
            return giveUp;
        }

        HandlingPacket = true;
        try
        {
            node.Grow(networkActor.gameObject);
        }
        finally
        {
            HandlingPacket = false;
        }

        return true;
    }
}

/// <summary>
/// Phasing resources hop between phase sites at random. The host picks; the client replays each
/// move the same way the game does it, so nothing is destroyed or rebuilt.
/// </summary>
internal static class PhaseSiteSync
{
    private const float CheckInterval = 1f;

    private static float nextCheck;
    private static string lastSignature = string.Empty;

    internal static bool IsClient => Main.Client.IsConnected && !Main.Server.IsRunning;

    private static Il2CppMonomiPark.SlimeRancher.DataModel.WorldModel? WorldModel =>
        SceneContext.Instance && SceneContext.Instance.TimeDirector
            ? SceneContext.Instance.TimeDirector._worldModel
            : null;

    private static List<string> CurrentSites()
    {
        var result = new List<string>();
        var set = WorldModel?.occupiedPhaseSites;
        if (set == null)
            return result;

        foreach (var id in set)
        {
            if (!string.IsNullOrEmpty(id))
                result.Add(id);
        }

        result.Sort(StringComparer.Ordinal);
        return result;
    }

    internal static PhaseSitesPacket CreatePacket() => new() { OccupiedSites = CurrentSites() };

    /// <summary>Host: report a move as the game makes it.</summary>
    internal static void OnPlaced(PhaseSiteDirector director, PhaseSite target, PhaseableObject obj)
    {
        if (HandlingPacket || !Main.Server.IsRunning || Main.Server.GetClientCount == 0 || !target || !obj)
            return;

        PhaseSite? source = null;
        foreach (var site in director.OccupiedPhaseSites)
        {
            if (site && site != target && site.PhaseableObject == obj)
            {
                source = site;
                break;
            }
        }

        if (source == null)
            return;

        Main.Server.SendToAll(new PhaseMovePacket { FromSite = source.Id, ToSite = target.Id });
    }

    /// <summary>Host only: a safety net that sends the full site set if it changed by any other means.</summary>
    internal static void HostTick()
    {
        if (!Main.Server.IsRunning || Main.Server.GetClientCount == 0)
            return;

        var now = UnityEngine.Time.unscaledTime;
        if (now < nextCheck)
            return;
        nextCheck = now + CheckInterval;

        var sites = CurrentSites();
        var signature = string.Join("|", sites);
        if (signature == lastSignature)
            return;

        lastSignature = signature;
        Main.Server.SendToAll(new PhaseSitesPacket { OccupiedSites = sites });
    }

    /// <summary>Same steps as the game's own move: phase out, place, clear the old site, phase in.</summary>
    private static bool Move(PhaseSiteDirector director, PhaseSite source, PhaseSite target)
    {
        var obj = source.PhaseableObject;
        if (!obj)
            return false;

        obj.PhaseOut();
        director.PlacePhaseObject(target, obj);
        director.ClearSite(source);
        obj.PhaseIn();
        return true;
    }

    private static PhaseSite? FindSite(PhaseSiteDirector director, string id, bool occupied)
    {
        var list = occupied ? director.OccupiedPhaseSites : director.AvailablePhaseSites;
        if (list == null)
            return null;

        foreach (var site in list)
        {
            if (site && site.Id == id)
                return site;
        }

        return null;
    }

    /// <summary>Client: replay one move.</summary>
    internal static void ApplyMove(string from, string to)
    {
        var moved = false;
        foreach (var director in UnityEngine.Object.FindObjectsOfType<PhaseSiteDirector>())
        {
            var source = FindSite(director, from, true);
            var target = FindSite(director, to, false);
            if (source == null || target == null)
                continue;

            moved = Move(director, source, target);
            break;
        }

        if (moved)
            return;

        // That area isn't loaded here: just record it so it loads in the right place.
        var set = WorldModel?.occupiedPhaseSites;
        if (set == null)
            return;

        set.Remove(from);
        set.Add(to);
    }

    /// <summary>Client: match the host's full site set (on join, or as a safety net).</summary>
    internal static void Apply(List<string> hostSites)
    {
        var model = WorldModel;
        if (model == null)
            return;

        var wanted = new HashSet<string>(hostSites, StringComparer.Ordinal);

        foreach (var director in UnityEngine.Object.FindObjectsOfType<PhaseSiteDirector>())
        {
            try
            {
                ReconcileDirector(director, wanted);
            }
            catch (Exception ex)
            {
                SrLogger.LogDebug($"Failed to reconcile phase sites: {ex.Message}");
            }
        }

        // Keep the saved set identical to the host's, so areas loaded later place objects the same way.
        var set = model.occupiedPhaseSites;
        if (set == null)
            return;

        set.Clear();
        foreach (var id in wanted)
            set.Add(id);
    }

    private static void ReconcileDirector(PhaseSiteDirector director, HashSet<string> wanted)
    {
        var occupied = director.OccupiedPhaseSites;
        var available = director.AvailablePhaseSites;
        if (occupied == null || available == null)
            return;

        var extra = new List<PhaseSite>();
        foreach (var site in occupied)
        {
            if (site && !wanted.Contains(site.Id))
                extra.Add(site);
        }

        var missing = new List<PhaseSite>();
        foreach (var site in available)
        {
            if (site && wanted.Contains(site.Id))
                missing.Add(site);
        }

        // Move existing objects wherever possible, exactly like a normal phase.
        var pairs = Math.Min(extra.Count, missing.Count);
        for (var i = 0; i < pairs; i++)
            Move(director, extra[i], missing[i]);

        // Counts only differ if the two saves disagreed before joining.
        for (var i = pairs; i < missing.Count; i++)
            director.PlacePhaseObject(missing[i]);

        for (var i = pairs; i < extra.Count; i++)
        {
            var obj = extra[i].PhaseableObject;
            director.ClearSite(extra[i]);
            if (obj)
                Destroyer.Destroy(obj.gameObject, "SR2MP.PhaseSiteSync");
        }
    }
}

[HarmonyPatch(typeof(PhaseSiteDirector), nameof(PhaseSiteDirector.Update))]
internal static class PhaseSiteDirectorUpdate
{
    public static bool Prefix() => !PhaseSiteSync.IsClient;

    public static void Postfix()
    {
        if (Main.Server.IsRunning)
            PhaseSiteSync.HostTick();
    }
}

[HarmonyPatch(typeof(PhaseSiteDirector), nameof(PhaseSiteDirector.PlacePhaseObject),
    typeof(PhaseSite), typeof(PhaseableObject))]
internal static class PhaseSiteDirectorPlace
{
    public static void Prefix(PhaseSiteDirector __instance, PhaseSite site, PhaseableObject phasingObject)
        => PhaseSiteSync.OnPlaced(__instance, site, phasingObject);
}
