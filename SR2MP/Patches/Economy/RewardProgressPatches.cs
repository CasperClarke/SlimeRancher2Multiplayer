using HarmonyLib;
using Il2CppMonomiPark.SlimeRancher.DataModel;
using Il2CppMonomiPark.SlimeRancher.Prestige;
using SR2MP.Components.Actor;
using SR2MP.Packets.Economy;

namespace SR2MP.Patches.Economy;

/// <summary>Shares the progress handed in toward late-game rewards, which each save tracked on its own.</summary>
internal static class RewardProgressSync
{
    private static EndGameRewardsDataModel? Model =>
        SceneContext.Instance ? SceneContext.Instance.PlayerState?._model?.EndGameRewards : null;

    private static IdentifiableType? FindItem(string id)
    {
        if (string.IsNullOrEmpty(id))
            return null;

        foreach (var type in ActorManager.ActorTypes.Values)
        {
            if (type && type.ReferenceId == id)
                return type;
        }

        return null;
    }

    internal static void Send(RewardProgressChange change, string? rewardId, IdentifiableType? item, int count)
    {
        if (HandlingPacket || string.IsNullOrEmpty(rewardId))
            return;

        if (!Main.Server.IsRunning && !Main.Client.IsJoined)
            return;

        try
        {
            Main.SendToAllOrServer(new RewardProgressPacket
            {
                Change = change,
                RewardId = rewardId!,
                ItemId = item ? item!.ReferenceId ?? string.Empty : string.Empty,
                Count = count
            });
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Failed to send reward progress: {ex.Message}");
        }
    }

    /// <summary>Call with HandlingPacket set.</summary>
    internal static void Apply(RewardProgressChange change, string rewardId, string itemId, int count)
    {
        OnRewardPayout.LastRemoteProgress = UnityEngine.Time.time;

        var model = Model;
        if (model == null || string.IsNullOrEmpty(rewardId))
            return;

        if (change == RewardProgressChange.ClearReward)
        {
            model.ClearRewardProgress(rewardId);
            return;
        }

        var item = FindItem(itemId);
        if (!item)
            return;

        if (change == RewardProgressChange.ClearItem)
            model.ClearItemProgress(rewardId, item);
        else if (model.GetItemProgressOrDefault(rewardId, item) != count)
            model.SetItemProgress(rewardId, item, count);
    }

    internal static InitialRewardProgressPacket CreateInitialPacket()
    {
        var packet = new InitialRewardProgressPacket();

        try
        {
            var rewards = Model?.RewardsProgress;
            if (rewards == null)
                return packet;

            foreach (var pair in rewards)
            {
                if (string.IsNullOrEmpty(pair.Key) || pair.Value?.CountsCollected == null)
                    continue;

                var state = new RewardProgressState { RewardId = pair.Key };
                foreach (var count in pair.Value.CountsCollected)
                {
                    if (count.Key && !string.IsNullOrEmpty(count.Key.ReferenceId))
                        state.Items.Add(new RewardItemCount { ItemId = count.Key.ReferenceId, Count = count.Value });
                }

                packet.Rewards.Add(state);
            }
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Failed to collect reward progress for sync: {ex.Message}");
        }

        return packet;
    }

    internal static void ApplyInitial(InitialRewardProgressPacket packet)
    {
        var model = Model;
        if (model == null)
            return;

        HandlingPacket = true;
        try
        {
            // Drop progress the host doesn't have, then take the host's.
            var hostRewards = new HashSet<string>(packet.Rewards.Select(r => r.RewardId));
            var localRewards = new List<string>();
            if (model.RewardsProgress != null)
            {
                foreach (var pair in model.RewardsProgress)
                    localRewards.Add(pair.Key);
            }

            foreach (var id in localRewards)
            {
                if (!hostRewards.Contains(id))
                    model.ClearRewardProgress(id);
            }

            foreach (var reward in packet.Rewards)
            {
                foreach (var item in reward.Items)
                {
                    try { Apply(RewardProgressChange.SetItem, reward.RewardId, item.ItemId, item.Count); }
                    catch (Exception ex) { SrLogger.LogDebug($"Failed to apply reward progress: {ex.Message}"); }
                }
            }
        }
        finally
        {
            HandlingPacket = false;
        }
    }
}

[HarmonyPatch(typeof(EndGameRewardsDataModel), nameof(EndGameRewardsDataModel.SetItemProgress))]
internal static class OnRewardItemProgress
{
    public static void Postfix(string rewardId, IdentifiableType identifiableType, int countCollected)
        => RewardProgressSync.Send(RewardProgressChange.SetItem, rewardId, identifiableType, countCollected);
}

[HarmonyPatch(typeof(EndGameRewardsDataModel), nameof(EndGameRewardsDataModel.ClearItemProgress))]
internal static class OnRewardItemCleared
{
    public static void Postfix(string rewardId, IdentifiableType identifiableType)
        => RewardProgressSync.Send(RewardProgressChange.ClearItem, rewardId, identifiableType, 0);
}

[HarmonyPatch(typeof(EndGameRewardsDataModel), nameof(EndGameRewardsDataModel.ClearRewardProgress))]
internal static class OnRewardCleared
{
    public static void Postfix(string rewardId, bool __result)
    {
        if (__result)
            RewardProgressSync.Send(RewardProgressChange.ClearReward, rewardId, null, 0);
    }
}

/// <summary>
/// Every game sees the same item fly into the late-game deposit, so only the game that simulates
/// the item hands it in. Otherwise one item would count once per player, now that progress is shared.
/// </summary>
[HarmonyPatch(typeof(ResourceDepositor), nameof(ResourceDepositor.OnTriggerEnter))]
internal static class OnRewardDeposit
{
    internal static float LastLocalDeposit = float.NegativeInfinity;

    public static bool Prefix(Collider otherCollider)
    {
        if (!Main.Server.IsRunning && !Main.Client.IsConnected)
            return true;

        try
        {
            var networkActor = otherCollider ? otherCollider.GetComponentInParent<NetworkActor>() : null;
            if (networkActor && !networkActor!.LocallyOwned)
                return false;

            LastLocalDeposit = UnityEngine.Time.time;
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Reward deposit check failed: {ex.Message}");
        }

        return true;
    }
}

/// <summary>
/// The rewards come out only where the deposit that completed them happened. Progress written from
/// another player's packet must not pay out a second time here, also when the payout runs a little
/// later than the packet (from an animation).
/// </summary>
[HarmonyPatch(typeof(RewardsKiosk), nameof(RewardsKiosk.DispenseRewards))]
internal static class OnRewardPayout
{
    private const float RemoteWindowSeconds = 10f;

    internal static float LastRemoteProgress = float.NegativeInfinity;

    public static bool Prefix(string rewardTrackId)
    {
        if (!Main.Server.IsRunning && !Main.Client.IsConnected)
            return true;

        if (HandlingPacket)
            return false;

        var now = UnityEngine.Time.time;
        if (now - LastRemoteProgress <= RemoteWindowSeconds && LastRemoteProgress > OnRewardDeposit.LastLocalDeposit)
        {
            SrLogger.LogDebug($"Held back reward payout {rewardTrackId}: another player's deposit completed it");
            return false;
        }

        return true;
    }
}
