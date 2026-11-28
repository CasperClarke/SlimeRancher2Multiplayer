using Il2CppMonomiPark.SlimeRancher.DataModel;
using Il2CppMonomiPark.SlimeRancher.Event;

namespace SR2MP.Shared.Managers;

internal static class NetworkGordoSlimeManager
{
    private static readonly HashSet<string> PoppedGordoSlimeIds = new();
    private static readonly HashSet<string> RewardsGivenIds = new();

    private static StringEventProducer? burstEventProducer;

    // Gordos whose last piece of food was eaten here (LocalFinishers) or on another player's game
    // (RemoteFinishers). Only the game that fed the last piece gives out the rewards.
    private static readonly HashSet<string> LocalFinishers = new();
    private static readonly HashSet<string> RemoteFinishers = new();

    internal static void MarkPopped(string id) => PoppedGordoSlimeIds.Add(id);

    // These sets describe one world. Without clearing them, gordos popped in one session stayed hidden
    // and gave no rewards in the next world joined or hosted in the same game run.
    internal static void Reset()
    {
        PoppedGordoSlimeIds.Clear();
        RewardsGivenIds.Clear();
        LocalFinishers.Clear();
        RemoteFinishers.Clear();
    }

    internal static void MarkLocalFinisher(string id) => LocalFinishers.Add(id);

    internal static bool IsLocalFinisher(string id) => LocalFinishers.Contains(id);

    internal static void MarkRemoteFinisher(string id) => RemoteFinishers.Add(id);

    internal static bool IsRemoteFinisher(string id) => RemoteFinishers.Contains(id);

    internal static bool HasGivenRewards(string id) => RewardsGivenIds.Contains(id);

    internal static void MarkRewarded(string id) => RewardsGivenIds.Add(id);

    internal static void ApplyState(string id, GordoModel model)
    {
        if (!model.gameObj) return;

        var gordoSlimeComponent = model.gameObj.GetComponent<GordoEat>();
        if (!gordoSlimeComponent) return;

        gordoSlimeComponent.SetModel(model);

        if (!PoppedGordoSlimeIds.Contains(id)) return;

        RaiseBurstEvent(id);
        model.gameObj.SetActive(false);
    }
    
    internal static void ReapplyOnSpawn(GordoEat gordoSlime)
    {
        if (!Main.Server.IsRunning && !Main.Client.IsConnected) return;

        burstEventProducer ??= gordoSlime._onBurstEvent;

        if (!PoppedGordoSlimeIds.Contains(gordoSlime.Id)) return;
        
        RaiseBurstEvent(gordoSlime.Id);
        gordoSlime.gameObject.SetActive(false);
    }
    
    internal static void RaiseBurstEvent(string id)
        => NetworkEventManager.RaiseLocallyOnce(burstEventProducer?.KeyPrefix ?? GordoBurstEventKey, id);
    
    internal static void MarkPoppedInModel(GordoModel model)
    {
        if (model == null || model.HasPopped()) return;

        model.GordoEatenCount = GordoEat.ALREADY_BURST_FLAG;
    }
    
    internal static string? ResolveGordoSlimeId(GordoModel model)
    {
        if (model.gameObj)
        {
            var gordoSlime = model.gameObj.GetComponent<GordoEat>();
            if (gordoSlime != null && !string.IsNullOrEmpty(gordoSlime.Id))
                return gordoSlime.Id;
        }

        foreach (var pair in GameState.gordos)
        {
            if (pair.value.Equals(model))
                return pair.key;
        }

        return null;
    }
}
