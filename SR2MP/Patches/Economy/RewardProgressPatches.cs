using HarmonyLib;
using Il2CppMonomiPark.SlimeRancher.DataModel;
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
