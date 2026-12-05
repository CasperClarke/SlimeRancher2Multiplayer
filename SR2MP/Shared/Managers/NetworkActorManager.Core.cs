using System.Collections;
using Il2CppMonomiPark.SlimeRancher.DataModel;
using SR2MP.Components.Actor;
using SR2MP.Packets.Actor;

namespace SR2MP.Shared.Managers;

internal sealed partial class NetworkActorManager
{
    public readonly Dictionary<long, IdentifiableModel> Actors = new();

    /// <summary>
    /// True once a joining client has received and applied the host's actors (slimes, items, gadgets).
    /// Until then the client still has the actors of the save it joined with, whose ids can match
    /// completely different actors on the host, so it must not tell anyone about spawns, destroys,
    /// ownership or positions.
    /// </summary>
    internal static bool InitialActorsLoaded { get; set; }

    /// <summary>
    /// Whether this game may send actor changes (spawn, destroy, ownership, position) to others.
    /// </summary>
    internal static bool CanSendActorChanges =>
        Main.Server.IsRunning || (Main.Client.IsConnected && InitialActorsLoaded);
    public readonly Dictionary<int, IdentifiableType> ActorTypes = new();

    /// <summary>
    /// Last known owner of each actor, by actor id. The NetworkActor components that normally hold
    /// this are thrown away and recreated whenever a zone loads or the host's world is applied, and
    /// actors in zones that aren't loaded here have none at all. Without this, a player who joined,
    /// resynced or walked through a portal believed nobody owned anything and took every actor
    /// nearby, including the item another player was carrying.
    /// </summary>
    internal static readonly Dictionary<long, string> KnownOwners = new();

    /// <summary>
    /// Radiant look of slimes that exist here only as data (their zone is not loaded on this
    /// machine), by actor id. Applied when the slime is built, and sent on to joining players.
    /// </summary>
    internal static readonly Dictionary<long, SR2MP.Packets.Actor.ActorAppearanceType> PendingRadiancy = new();

    internal static void RememberOwner(long actorId, string? ownerId)
    {
        if (actorId == 0)
            return;

        if (string.IsNullOrEmpty(ownerId))
            KnownOwners.Remove(actorId);
        else
            KnownOwners[actorId] = ownerId;
    }

    /// <summary>
    /// The owner of every actor this game knows about, for a player who is joining or resyncing.
    /// </summary>
    internal Dictionary<long, string> CollectOwners()
    {
        var owners = new Dictionary<long, string>(KnownOwners);

        foreach (var (id, model) in Actors)
        {
            try
            {
                if (model == null || !model.TryGetNetworkComponent(out var netActor))
                    continue;

                var owner = netActor.LocallyOwned ? LocalID : netActor.CurrentOwnerId;

                if (!string.IsNullOrEmpty(owner))
                    owners[id] = owner;
            }
            catch { /* ignored */ }
        }

        return owners;
    }

    /// <summary>
    /// Multiplayer ended (server closed or we disconnected). Actors other players were simulating
    /// are frozen on our side and nobody will move them anymore, so take them all back.
    /// </summary>
    internal void ReleaseAllToLocal()
    {
        KnownOwners.Clear();
        ClearDeferredWorldChanges();

        foreach (var model in Actors.Values.ToArray())
        {
            try
            {
                if (model == null || !model.TryGetNetworkComponent(out var netActor))
                    continue;

                netActor.CurrentOwnerId = string.Empty;
                netActor.LocallyOwned = true;
            }
            catch { /* ignored */ }
        }
    }

    public static int GetPersistentID(IdentifiableType type)
        => GameContext.Instance.AutoSaveDirector._saveReferenceTranslation.GetPersistenceId(type);

    internal void Initialize(GameContext context)
    {
        ActorTypes.Clear();
        Actors.Clear();

        foreach (var type in context.AutoSaveDirector._saveReferenceTranslation._identifiableTypeLookup)
            ActorTypes.TryAdd(GetPersistentID(type.value), type.value);

        ActorTypes[-1] = null!;

        StartCoroutine(ZoneLoadingLoop());
        StartCoroutine(OwnUnownedSlimesLoop());
    }

    private IEnumerator OwnUnownedSlimesLoop()
    {
        while (true)
        {
            yield return new WaitForSeconds(2f);

            try
            {
                NetworkTangleManager.Tick();
            }
            catch (Exception ex)
            {
                SrLogger.LogDebug($"Tangle tick failed: {ex.Message}");
            }

            if (!Main.Server.IsRunning && !Main.Client.IsConnected)
                continue;

            if (!SystemContext.Instance.SceneLoader.IsCurrentSceneGroupGameplay())
                continue;

            if (SceneContext.Instance?.player == null)
                continue;

            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            TakeOwnershipOfNearby(true);
            SR2MP.Shared.Utils.MainThreadDispatcher.NoteWork($"checking {Actors.Count} actors for unowned slimes nearby", started);
        }
    }

    private IEnumerator ZoneLoadingLoop()
    {
        while (true)
        {
            yield return new WaitForSceneGroupLoad(false);
            yield return new WaitForSceneGroupLoad();

            if (!Main.Server.IsRunning && !Main.Client.IsConnected)
                continue;

            if (!SystemContext.Instance.SceneLoader.IsCurrentSceneGroupGameplay())
                continue;

            var gameModel = SceneContext.Instance?.GameModel;
            if (!gameModel)
                continue;

            SR2MP.Shared.Utils.SceneLoadTrace.FlushHandledDuringLoad();
            SR2MP.Shared.Utils.SceneLoadTrace.Record(
                $"Zone loaded: {SystemContext.Instance.SceneLoader.CurrentSceneGroup?.name ?? "?"}, rebuilding actors ({Actors.Count} known, {DeferredWorldChanges.Count} held-back changes)");

            var rebuildStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                var counts = RebuildActorsForCurrentScene(gameModel!);
                SR2MP.Shared.Utils.MainThreadDispatcher.NoteWork("rebuilding the actors of a zone that just loaded", rebuildStarted);
                SR2MP.Shared.Utils.SceneLoadTrace.Record($"Actors rebuilt ({Actors.Count} known; {counts})");
            }
            catch (Exception ex)
            {
                // This loop must survive: if it stops, nothing in a newly loaded zone is synced for
                // the rest of the session.
                HandlingPacket = false;
                SR2MP.Shared.Utils.SceneLoadTrace.Record($"Rebuilding actors failed: {ex.Message}");
                SrLogger.LogError($"Rebuilding actors after a zone load failed: {ex}");
            }

            try
            {
                TakeOwnershipOfNearby();
            }
            catch (Exception ex)
            {
                SrLogger.LogError($"Taking ownership after a zone load failed: {ex}");
            }
        }
    }

    private RebuildCounts RebuildActorsForCurrentScene(GameModel gameModel)
    {
        var scene = SystemContext.Instance.SceneLoader.CurrentSceneGroup;

        // Copy first: destroying and building objects below can change the game's table.
        var models = new List<ActorModel>();
        foreach (var actor in gameModel.identifiables)
        {
            var value = actor.value;
            if (value == null || value.ident == null || value.ident.IsPlayer)
                continue;

            var actorModel = value.TryCast<ActorModel>();
            if (actorModel != null)
                models.Add(actorModel);
        }

        // The game has just built an object from its model for every actor of this zone. Those
        // objects only lack a NetworkActor: the game builds them with InstantiateActorFromModel,
        // which the spawn patch does not see. Building them again from the same model gave the
        // same objects at 1-2 ms each, and froze the game for 0.8-1.9 s on every zone load.
        // So keep them, and only build the actors that have no object (spawned over the network
        // while this zone was not loaded) and remove the objects that should not be here.
        var result = new RebuildCounts();
        foreach (var model in models)
        {
            try
            {
                var obj = model.GetGameObject();
                var belongsHere = model.sceneGroup == scene
                                  && model.ident.prefab
                                  // A ringtail kept by its statue has no object until the statue turns back.
                                  && model.TryCast<SlimeModel>()?.isStatue != true;

                if (obj)
                {
                    if (belongsHere)
                    {
                        AttachNetworkActor(model, obj, false);
                        result.Kept++;
                        continue;
                    }

                    // As before: an object of another zone, a statue's slime or an actor without a
                    // prefab is not rebuilt here.
                    Object.Destroy(obj);
                    Actors.Remove(model.actorId.Value);
                    result.Removed++;
                    continue;
                }

                if (!belongsHere)
                    continue;

                HandlingPacket = true;
                try
                {
                    obj = InstantiationHelpers.InstantiateActorFromModel(model);
                }
                finally
                {
                    HandlingPacket = false;
                }

                if (!obj)
                    continue;

                AttachNetworkActor(model, obj, true);
                result.Built++;
            }
            catch (Exception ex)
            {
                if (result.Failures++ < 5)
                    SrLogger.LogWarning($"Could not rebuild an actor after a zone load: {ex.Message}");
            }
        }

        if (result.Failures > 5)
            SrLogger.LogWarning($"{result.Failures} actors could not be rebuilt after the zone load.");

        return result;
    }

    internal struct RebuildCounts
    {
        public int Kept;
        public int Built;
        public int Removed;
        public int Failures;

        public override string ToString()
            => $"{Kept} kept, {Built} built, {Removed} removed, {Failures} failed";
    }

    /// <summary>
    /// Makes an actor's object in the zone that just loaded a networked actor. An object that already
    /// has a NetworkActor (spawned here or over the network since the load ended) keeps its owner and
    /// movement state.
    /// </summary>
    private void AttachNetworkActor(ActorModel model, GameObject obj, bool justBuilt)
    {
        var networkComponent = obj.GetComponent<NetworkActor>();
        var added = !networkComponent;
        if (added)
            networkComponent = obj.AddComponent<NetworkActor>();

        if (added || justBuilt)
        {
            networkComponent.previousPosition = model.lastPosition;
            networkComponent.nextPosition     = model.lastPosition;
            networkComponent.previousRotation = model.lastRotation;
            networkComponent.nextRotation     = model.lastRotation;
        }

        Actors[model.actorId.Value] = model;

        if (PendingRadiancy.TryGetValue(model.actorId.Value, out var radiancy))
        {
            var slime = model.TryCast<SlimeModel>();
            if (slime == null || ApplyRadiancy(slime, radiancy))
                PendingRadiancy.Remove(model.actorId.Value);
        }
    }

    /// <summary>
    /// Keeps this game's id counter above an id that arrived from the network, when that id is in
    /// this player's own range. Otherwise the game can later hand out the same id again, and
    /// registering two actors under one id fails inside the game's own loading code.
    /// </summary>
    internal static void ReserveActorId(long id)
    {
        try
        {
            var provider = GameState?._actorIdProvider;
            if (provider == null)
                return;

            var next = provider._nextActorId;
            if (id < next || id / ActorIdOffset != next / ActorIdOffset)
                return;

            provider._nextActorId = id + 1;
        }
        catch
        {
            // ignored
        }
    }

    // Actor spawns and destroys that arrived while this game was loading a zone. The game fills
    // its actor table over several frames during a load; changing that table underneath it can
    // make the load fail, and a failed load sends the player back to the main menu.
    private static readonly Queue<Action> DeferredWorldChanges = new();
    private static float deferredSince;
    private const float MaxDeferSeconds = 60f;
    private const int MaxDeferredChanges = 20000;

    private static bool IsSceneLoading()
    {
        try
        {
            var loader = SystemContext.Instance != null ? SystemContext.Instance.SceneLoader : null;
            return loader != null && loader.IsSceneLoadInProgress;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Queues <paramref name="apply"/> if a zone is loading. Returns false when the caller should apply it now.
    /// </summary>
    internal static bool DeferDuringSceneLoad(Action apply)
    {
        if (!IsSceneLoading())
        {
            // Keep the order: anything still queued goes first.
            RunDeferredWorldChanges(true);
            return false;
        }

        if (DeferredWorldChanges.Count == 0)
            deferredSince = UnityEngine.Time.realtimeSinceStartup;

        DeferredWorldChanges.Enqueue(apply);
        return true;
    }

    internal static void RunDeferredWorldChanges(bool force = false)
    {
        if (DeferredWorldChanges.Count == 0)
            return;

        if (!force && IsSceneLoading()
            && UnityEngine.Time.realtimeSinceStartup - deferredSince < MaxDeferSeconds
            && DeferredWorldChanges.Count < MaxDeferredChanges)
            return;

        while (DeferredWorldChanges.TryDequeue(out var apply))
        {
            try
            {
                apply();
            }
            catch (Exception ex)
            {
                SrLogger.LogError($"A queued actor change failed: {ex.Message}");
            }
            finally
            {
                HandlingPacket = false;
            }
        }
    }

    internal static void ClearDeferredWorldChanges() => DeferredWorldChanges.Clear();

    internal static int DeferredWorldChangeCount => DeferredWorldChanges.Count;

    internal static bool IsSceneLoadingNow => IsSceneLoading();

    internal static bool IsPlayerActor(ActorId id)
    {
        try
        {
            return GameState.TryGetIdentifiableModel(id, out var model)
                   && model != null && model.ident != null && model.ident.IsPlayer;
        }
        catch
        {
            return false;
        }
    }

    private static bool ActorIDAlreadyInUse(ActorId id)
        => SceneContext.Instance?.GameModel?.TryGetIdentifiableModel(id, out _) ?? false;

    public static long GetHighestActorIdInRange(long min, long max)
    {
        var result = min;
        foreach (var actor in GameState.identifiables)
        {
            var id = actor.value.actorId.Value;
            if (id < min || id >= max)
                continue;
            if (id > result)
                result = id;
        }

        return result;
    }
    
    // How much closer than its owner we must be to take an actor from a player who is still simulating
    // it. Both games see slightly different positions (the other avatar and the actor lag a little),
    // so without a margin two players at about the same distance could still trade it back and forth.
    private const float FarOwnerTakeOverMargin = 30f;

    private static float HorizontalDistance(Vector3 a, Vector3 b)
    {
        var dx = a.x - b.x;
        var dz = a.z - b.z;
        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    internal void TakeOwnershipOfNearby(bool onlyUnownedSlimes = false)
    {
        if (!CanSendActorChanges)
            return;

        var boundsSize = new Vector3(600, 1250, 600);
        var ownershipBoundsSize = new Vector3(200, 1250, 200);
        var localPosition = SceneContext.Instance.player.transform.position;
        var bounds = new Bounds(localPosition, boundsSize);

        foreach (var actor in Actors.Values.ToArray())
        {
            try
            {
                if (actor == null)
                    continue;

                if (!bounds.Contains(actor.lastPosition))
                    continue;

                if (!actor.TryGetNetworkComponent(out var netActor))
                    continue;

                // A tangle bud hanging on another player's stalk: only picking it takes it over.
                if (!netActor.LocallyOwned && NetworkTangleManager.IsHangingBud(netActor.ActorId.Value))
                    continue;

                netActor.EnsureOwnerInfo();

                // Not running here (its object is switched off): we would own it without moving it,
                // and its owner, hearing nothing from us, would take it back a few seconds later.
                if (!netActor.isActiveAndEnabled)
                    continue;

                var site = "nearby (zone load)";

                if (!onlyUnownedSlimes)
                {
                    // Already ours, and everyone was told: claiming it again only adds a reliable packet
                    // per actor on every zone load.
                    if (netActor.LocallyOwned
                        && KnownOwners.TryGetValue(netActor.ActorId.Value, out var knownOwner)
                        && knownOwner == LocalID)
                        continue;

                    // Never take an actor from another player who is actively simulating it (they may be carrying it).
                    if (netActor.IsActivelyOwnedByOtherPlayer)
                        continue;

                    // Asleep on our side: we would own it without simulating it, and it would sit frozen
                    // for whoever is actually near it. It is claimed when it wakes up here.
                    var regionMember = netActor.RegionMember ? netActor.RegionMember : netActor.GetComponent<Il2CppMonomiPark.SlimeRancher.Regions.RegionMember>();
                    if (regionMember && regionMember!._hibernating)
                        continue;
                }

                if (onlyUnownedSlimes)
                {
                    if (netActor.LocallyOwned)
                        continue;

                    if (netActor.RegionMember?._hibernating == true)
                        continue;

                    var ownerId = netActor.CurrentOwnerId;
                    var ownerExists = !string.IsNullOrEmpty(ownerId) && PlayerManager.CheckPlayerExists(ownerId);

                    // Plorts without a live owner used to be destroyed here, and the destroy was broadcast,
                    // which wiped plorts loaded from the save (they have no owner yet) for everyone.
                    // Taking them over like any other unowned actor is enough.

                    site = !ownerExists ? "nearby (owner gone)"
                         : !netActor.OwnerRecentlyHeard ? "nearby (owner silent)"
                         : "nearby (owner far)";

                    if (ownerExists
                        && netActor.OwnerRecentlyHeard
                        && PlayerObjects.TryGetValue(ownerId, out var playerObj)
                        && playerObj)
                    {
                        var ownerPosition = playerObj.transform.position;
                        if (new Bounds(ownerPosition, ownershipBoundsSize).Contains(actor.lastPosition))
                            continue;

                        // The owner is a way off but still simulating it. Take it only if we are clearly
                        // closer. Both games run this every 2 s, so with both players more than 100 m
                        // from a group of actors, each game took every one of them from the other on
                        // every pass: about 100 claims a second each way during quiet play.
                        if (HorizontalDistance(localPosition, actor.lastPosition) + FarOwnerTakeOverMargin
                            >= HorizontalDistance(ownerPosition, actor.lastPosition))
                            continue;
                    }
                }

                var actorId = netActor.ActorId;
                if (actorId.Value == 0)
                    continue;

                var packet = new ActorTransferPacket { ActorId = actorId, OwnerId = LocalID };
                ApplyOwnership(packet);
                Main.SendToAllOrServer(packet);
                SR2MP.Shared.Utils.OwnershipClaimStats.Count(site, actorId.Value);
            }
            catch { /* ignored */ }
        }
    }
    
    internal void AssignOwnershipOfUnowned()
    {
        if (!CanSendActorChanges)
            return;

        if (SceneContext.Instance?.player == null)
            return;

        var bounds = new Vector3(600, 1250, 600);

        var allPlayers = new List<(string PlayerId, Vector3 Position)>
        {
            (LocalID, SceneContext.Instance.player.transform.position)
        };

        foreach (var (playerId, playerObject) in PlayerObjects)
        {
            if (playerObject)
                allPlayers.Add((playerId, playerObject.transform.position));
        }

        foreach (var actor in Actors.Values.ToArray())
        {
            try
            {
                if (actor == null)
                    continue;

                if (!actor.TryGetNetworkComponent(out var netActor))
                    continue;

                // A tangle bud hanging on another player's stalk: only picking it takes it over.
                if (!netActor.LocallyOwned && NetworkTangleManager.IsHangingBud(netActor.ActorId.Value))
                    continue;

                netActor.EnsureOwnerInfo();

                if (netActor.LocallyOwned || netActor.CurrentOwnerId == LocalID || PlayerManager.CheckPlayerExists(netActor.CurrentOwnerId))
                    continue;

                var actorId = netActor.ActorId;
                if (actorId.Value == 0)
                    continue;

                var position = actor.lastPosition;
                string? newOwner = null;
                var bestDistance = float.MaxValue;

                foreach (var (playerId, playerPosition) in allPlayers)
                {
                    if (!new Bounds(playerPosition, bounds).Contains(position))
                        continue;

                    var distance = (playerPosition - position).sqrMagnitude;

                    if (distance >= bestDistance)
                        continue;

                    bestDistance = distance;
                    newOwner = playerId;
                }

                if (newOwner == null)
                    continue;

                var packet = new ActorTransferPacket { ActorId = actorId, OwnerId = newOwner };
                ApplyOwnership(packet);
                Main.SendToAllOrServer(packet);
                SR2MP.Shared.Utils.OwnershipClaimStats.Count("assign unowned", actorId.Value);
            }
            catch { /* ignored */ }
        }
    }

    public static T[] GetAllOfType<T>() where T : IdentifiableModel
    {
        var result = new List<T>();

        var identifiables = sceneContext?.GameModel?.identifiables;

        if (identifiables == null)
            return result.ToArray();

        foreach (var ident in identifiables)
        {
            var casted = ident.value.TryCast<T>(); 
            if (casted != null)
                result.Add(casted);
        }
        return result.ToArray();
    }
    
}