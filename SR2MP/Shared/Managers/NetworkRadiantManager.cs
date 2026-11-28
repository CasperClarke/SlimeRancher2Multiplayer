using System.Collections;
using System.Net;
using Il2CppMonomiPark.SlimeRancher.Persist;
using Il2CppMonomiPark.SlimeRancher.Slime;
using SR2MP.Packets.Slime;

namespace SR2MP.Shared.Managers;

/// <summary>
/// Keeps the world's record of rare glowing slimes the same on every game.
///
/// Whichever game spawns a slime draws from that slime type's pool to decide whether it glows,
/// whichever player catches one counts it, and whichever game loses one queues it to come back.
/// Each of those already happens on one game only, so the change is simply shared: pools by their
/// new state, catches as catches (so both players' catches count toward the world's total), and the
/// lost queue as a whole. The host sends its full record on join; a client shares nothing before
/// that arrives, so the save it joined with can never overwrite the host's record.
/// </summary>
internal static class NetworkRadiantManager
{
    // Client: the host's record has been applied.
    private static bool synced;

    // The pool states this game last shared or received, by slime type.
    private static readonly Dictionary<int, (int Current, int Spawn, int Size)> LastBags = new();

    private static RadiantSlimeDirector? Director
        => SceneContext.Instance ? SceneContext.Instance.RadiantSlimeDirector : null;

    private static RadiantSlimesModel? Model
    {
        get
        {
            var director = Director;
            return director ? director!.RadiantSlimesModel : null;
        }
    }

    private static bool CanSend
        => !HandlingPacket && (Main.Server.IsRunning || (Main.Client.IsJoined && synced));

    internal static void ResetClient()
    {
        synced = false;
        LastBags.Clear();
    }

    #region Sending

    /// <summary>
    /// Shares every pool whose state changed. <paramref name="hostOnly"/> is for changes every game
    /// makes by itself (resizing pools when an area opens): only the host's result counts there.
    /// </summary>
    internal static void SendChangedBags(bool hostOnly = false)
    {
        if (!CanSend)
            return;

        var bags = Model?.RadiantShuffleBags;
        if (bags == null)
            return;

        var changed = new List<RadiantSlimesPacket.Bag>();

        foreach (var entry in bags)
        {
            var type = entry.Key;
            var bag = entry.Value;
            if (!type || bag == null)
                continue;

            var id = NetworkActorManager.GetPersistentID(type);
            var state = (bag.CurrentIndex, bag.RadiantSpawnIndex, bag.Size);
            if (LastBags.TryGetValue(id, out var last) && last == state)
                continue;

            LastBags[id] = state;
            changed.Add(new RadiantSlimesPacket.Bag
            {
                TypeId = id,
                CurrentIndex = state.CurrentIndex,
                RadiantSpawnIndex = state.RadiantSpawnIndex,
                Size = state.Size
            });
        }

        // A client still records what it has, so its next draw only shares that one pool.
        if (changed.Count == 0 || (hostOnly && !Main.Server.IsRunning))
            return;

        Main.SendToAllOrServer(new RadiantSlimesPacket
        {
            Contents = RadiantSlimesPacket.Parts.Bags,
            Bags = changed
        });
    }

    internal static Dictionary<int, int>? SnapshotCounts()
    {
        if (!CanSend)
            return null;

        var counts = Model?.RadiantsCollected;
        if (counts == null)
            return null;

        var result = new Dictionary<int, int>();
        foreach (var entry in counts)
        {
            if (entry.Key)
                result[NetworkActorManager.GetPersistentID(entry.Key)] = entry.Value;
        }

        return result;
    }

    /// <summary>Shares the catches made since <paramref name="before"/>.</summary>
    internal static void SendNewCatches(Dictionary<int, int>? before)
    {
        if (before == null || !CanSend)
            return;

        var model = Model;
        var counts = model?.RadiantsCollected;
        if (counts == null)
            return;

        var caught = new List<RadiantSlimesPacket.Count>();
        foreach (var entry in counts)
        {
            if (!entry.Key)
                continue;

            var id = NetworkActorManager.GetPersistentID(entry.Key);
            before.TryGetValue(id, out var old);
            if (entry.Value > old)
                caught.Add(new RadiantSlimesPacket.Count { TypeId = id, Amount = entry.Value - old });
        }

        if (caught.Count == 0)
            return;

        Main.SendToAllOrServer(new RadiantSlimesPacket
        {
            Contents = RadiantSlimesPacket.Parts.Collected,
            Counts = caught,
            LastCollectedTime = model!.LastTimeRadiantCollected
        });
    }

    internal static void SendLostQueue()
    {
        if (!CanSend)
            return;

        var model = Model;
        if (model == null)
            return;

        Main.SendToAllOrServer(new RadiantSlimesPacket
        {
            Contents = RadiantSlimesPacket.Parts.LostQueue,
            LostQueue = ReadLostQueue(model),
            LastLostRespawnTime = model.LastTimeLostRadiantRespawned
        });
    }

    /// <summary>Shares the lost queue a frame later, once the game has finished bringing one back.</summary>
    internal static void SendLostQueueNextFrame()
    {
        if (CanSend)
            StartCoroutine(SendLostQueueDelayed());
    }

    private static IEnumerator SendLostQueueDelayed()
    {
        yield return null;
        SendLostQueue();
    }

    /// <summary>The host's full record, for a joining player.</summary>
    internal static void SendInitial(IPEndPoint endPoint)
    {
        var model = Model;
        if (model == null)
            return;

        var packet = new RadiantSlimesPacket
        {
            Contents = RadiantSlimesPacket.Parts.Bags | RadiantSlimesPacket.Parts.Totals | RadiantSlimesPacket.Parts.LostQueue,
            LastCollectedTime = model.LastTimeRadiantCollected,
            SanctuaryBoost = model.ApplySanctuaryUnlockedRadiantBoost,
            LostQueue = ReadLostQueue(model),
            LastLostRespawnTime = model.LastTimeLostRadiantRespawned
        };

        var bags = model.RadiantShuffleBags;
        if (bags != null)
        {
            foreach (var entry in bags)
            {
                if (!entry.Key || entry.Value == null)
                    continue;

                var id = NetworkActorManager.GetPersistentID(entry.Key);
                var bag = entry.Value;
                packet.Bags.Add(new RadiantSlimesPacket.Bag
                {
                    TypeId = id,
                    CurrentIndex = bag.CurrentIndex,
                    RadiantSpawnIndex = bag.RadiantSpawnIndex,
                    Size = bag.Size
                });
                LastBags[id] = (bag.CurrentIndex, bag.RadiantSpawnIndex, bag.Size);
            }
        }

        var counts = model.RadiantsCollected;
        if (counts != null)
        {
            foreach (var entry in counts)
            {
                if (entry.Key)
                    packet.Counts.Add(new RadiantSlimesPacket.Count
                    {
                        TypeId = NetworkActorManager.GetPersistentID(entry.Key),
                        Amount = entry.Value
                    });
            }
        }

        Main.Server.SendToClient(packet, endPoint);
    }

    private static List<RadiantSlimesPacket.Lost> ReadLostQueue(RadiantSlimesModel model)
    {
        var result = new List<RadiantSlimesPacket.Lost>();
        var ids = model.LostRadiantIdQueue?.ToArray();
        var times = model.LostRadiantTimeQueue?.ToArray();
        if (ids == null)
            return result;

        for (var i = 0; i < ids.Length; i++)
        {
            result.Add(new RadiantSlimesPacket.Lost
            {
                TypeId = ids[i] ? NetworkActorManager.GetPersistentID(ids[i]) : -1,
                Time = times != null && i < times.Length ? times[i] : 0d
            });
        }

        return result;
    }

    #endregion

    #region Receiving

    /// <summary>Applies another game's change. Sets HandlingPacket itself.</summary>
    internal static void Apply(RadiantSlimesPacket packet)
    {
        var director = Director;
        var model = Model;
        if (!director || model == null)
        {
            SrLogger.LogDebug("Glowing slime record arrived before this game had one; skipped.");
            return;
        }

        var wasHandling = HandlingPacket;
        HandlingPacket = true;

        try
        {
            if ((packet.Contents & RadiantSlimesPacket.Parts.Bags) != 0)
                ApplyBags(model, packet.Bags);

            if ((packet.Contents & RadiantSlimesPacket.Parts.Totals) != 0)
                ApplyTotals(model, packet);
            else if ((packet.Contents & RadiantSlimesPacket.Parts.Collected) != 0)
                ApplyCatches(director!, model, packet);

            if ((packet.Contents & RadiantSlimesPacket.Parts.LostQueue) != 0)
                ApplyLostQueue(model, packet);

            if ((packet.Contents & RadiantSlimesPacket.Parts.Totals) != 0 && !Main.Server.IsRunning)
            {
                synced = true;
                SrLogger.LogDebug("Received the host's glowing slime record.");
            }
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Could not apply the glowing slime record: {ex.Message}");
        }
        finally
        {
            HandlingPacket = wasHandling;
        }
    }

    private static void ApplyBags(RadiantSlimesModel model, List<RadiantSlimesPacket.Bag> bags)
    {
        var dictionary = model.RadiantShuffleBags;
        if (dictionary == null)
            return;

        foreach (var bag in bags)
        {
            if (!ActorManager.ActorTypes.TryGetValue(bag.TypeId, out var type) || !type)
                continue;

            dictionary[type] = new RadiantShuffleBag(bag.CurrentIndex, bag.RadiantSpawnIndex, bag.Size);
            LastBags[bag.TypeId] = (bag.CurrentIndex, bag.RadiantSpawnIndex, bag.Size);
        }
    }

    private static void ApplyTotals(RadiantSlimesModel model, RadiantSlimesPacket packet)
    {
        var counts = model.RadiantsCollected;
        if (counts != null)
        {
            counts.Clear();
            foreach (var count in packet.Counts)
            {
                if (ActorManager.ActorTypes.TryGetValue(count.TypeId, out var type) && type)
                    counts[type] = count.Amount;
            }
        }

        model.LastTimeRadiantCollected = packet.LastCollectedTime;
        model.ApplySanctuaryUnlockedRadiantBoost = packet.SanctuaryBoost;
    }

    // Through the game's own registration, so the catch counts everywhere a catch counts.
    private static void ApplyCatches(RadiantSlimeDirector director, RadiantSlimesModel model, RadiantSlimesPacket packet)
    {
        foreach (var count in packet.Counts)
        {
            if (!ActorManager.ActorTypes.TryGetValue(count.TypeId, out var type) || !type)
                continue;

            for (var i = 0; i < count.Amount; i++)
                director.RegisterNewRadiantAsCollected(type, packet.LastCollectedTime);
        }

        model.LastTimeRadiantCollected = Math.Max(model.LastTimeRadiantCollected, packet.LastCollectedTime);
    }

    private static void ApplyLostQueue(RadiantSlimesModel model, RadiantSlimesPacket packet)
    {
        var ids = model.LostRadiantIdQueue;
        var times = model.LostRadiantTimeQueue;
        if (ids == null || times == null)
            return;

        ids.Clear();
        times.Clear();

        foreach (var lost in packet.LostQueue)
        {
            if (!ActorManager.ActorTypes.TryGetValue(lost.TypeId, out var type) || !type)
                continue;

            ids.Enqueue(type);
            times.Enqueue(lost.Time);
        }

        model.LastTimeLostRadiantRespawned = packet.LastLostRespawnTime;
    }

    #endregion
}
