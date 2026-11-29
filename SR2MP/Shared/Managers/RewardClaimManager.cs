using System.Net;
using Il2CppMonomiPark.SlimeRancher.Prestige;
using SR2MP.Packets.Economy;

namespace SR2MP.Shared.Managers;

/// <summary>
/// Late-game rewards are given out by the host, so one completed reward pays out exactly once.
///
/// Progress toward a reward is shared, so two players can each hand in the last item at the same
/// moment and each game would see the reward completed by its own deposit. Now the host decides:
/// it keeps, per reward, how many times it has been given out this session. The host gives out a
/// reward its own deposit completed straight away; a client asks, naming the count as it saw it,
/// and the host accepts only a claim whose count is still current. Either way the host then tells
/// every client who got it: that player's game pays it out, and every other game moves its reward
/// track on without paying out. A claim that lost is answered by the winner's announcement.
/// </summary>
internal static class RewardClaimManager
{
    // Times each reward was given out this session, the same on every game.
    private static readonly Dictionary<string, int> Counts = new();

    // Client: rewards claimed and not yet decided.
    private static readonly HashSet<string> Pending = new();

    // Set while a grant the host decided runs, so it is let through.
    private static bool granting;

    private static bool InMultiplayer => Main.Server.IsRunning || Main.Client.IsConnected;

    static RewardClaimManager()
    {
        Main.Server.OnServerStarted += Reset;
        Main.Client.OnDisconnected  += Reset;
    }

    private static int CountOf(string id) => Counts.TryGetValue(id, out var count) ? count : 0;

    internal static void Reset()
    {
        Counts.Clear();
        Pending.Clear();
        granting = false;
    }

    /// <summary>RewardTrackViewModel.GrantReward prefix: whether the reward is given out here now.</summary>
    internal static bool OnGrant(RewardTrackViewModel track)
    {
        if (!InMultiplayer || granting)
            return true;

        // Another player's progress completed it here: wait for the host's word instead.
        if (HandlingPacket)
            return false;

        var id = track.CurrentRewardId;
        if (string.IsNullOrEmpty(id))
            return true;

        if (Main.Server.IsRunning)
        {
            Announce(id, LocalID);
            return true;
        }

        if (Pending.Add(id))
        {
            Main.SendToAllOrServer(new RewardClaimPacket
            {
                Kind = RewardClaimKind.Claim,
                RewardId = id,
                Count = CountOf(id)
            });
        }

        return false;
    }

    /// <summary>Host: a client's deposit completed a reward.</summary>
    internal static void HandleClaim(RewardClaimPacket packet, string playerId)
    {
        if (string.IsNullOrEmpty(packet.RewardId))
            return;

        if (packet.Count != CountOf(packet.RewardId))
        {
            SrLogger.LogDebug($"Reward {packet.RewardId} was already given out; {playerId}'s claim lost.");
            return;
        }

        Announce(packet.RewardId, playerId);
        Grant(packet.RewardId, payOut: false);
    }

    private static void Announce(string id, string winnerId)
    {
        var count = CountOf(id) + 1;
        Counts[id] = count;

        Main.Server.SendToAll(new RewardClaimPacket
        {
            Kind = RewardClaimKind.Granted,
            RewardId = id,
            Count = count,
            WinnerId = winnerId
        });
    }

    /// <summary>Client: the host gave a reward out.</summary>
    internal static void HandleGranted(RewardClaimPacket packet)
    {
        if (string.IsNullOrEmpty(packet.RewardId))
            return;

        Counts[packet.RewardId] = packet.Count;
        Pending.Remove(packet.RewardId);
        Grant(packet.RewardId, payOut: packet.WinnerId == Main.Client.PlayerId);
    }

    /// <summary>
    /// Runs the game's own grant on the reward track showing this reward: paid out here for the
    /// winner, only moved on for everyone else. Nothing to do where the track is not loaded.
    /// </summary>
    private static void Grant(string id, bool payOut)
    {
        var kiosk = RewardsKiosk.Instance;
        var tracks = kiosk ? kiosk._viewModel?.RewardTracks : null;
        if (tracks == null)
            return;

        foreach (var track in tracks)
        {
            if (track == null || track.CurrentRewardId != id)
                continue;

            var wasHandling = HandlingPacket;
            HandlingPacket = !payOut;
            granting = true;

            try
            {
                track.GrantReward();
            }
            catch (Exception ex)
            {
                SrLogger.LogWarning($"Could not give out reward {id}: {ex.Message}");
            }
            finally
            {
                granting = false;
                HandlingPacket = wasHandling;
            }

            return;
        }
    }

    internal static void SendInitial(IPEndPoint endPoint)
    {
        var packet = new RewardClaimPacket { Kind = RewardClaimKind.Counts };
        foreach (var entry in Counts)
            packet.Counts.Add(new RewardClaimPacket.Entry { RewardId = entry.Key, Count = entry.Value });

        Main.Server.SendToClient(packet, endPoint);
    }

    internal static void ApplyInitial(RewardClaimPacket packet)
    {
        Counts.Clear();
        Pending.Clear();
        foreach (var entry in packet.Counts)
        {
            if (!string.IsNullOrEmpty(entry.RewardId))
                Counts[entry.RewardId] = entry.Count;
        }
    }
}
