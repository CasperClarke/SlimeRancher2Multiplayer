using HarmonyLib;
using Il2CppMonomiPark.SlimeRancher.DataModel;
using Il2CppMonomiPark.SlimeRancher.Labyrinth;
using SR2MP.Packets.Labyrinth;

namespace SR2MP.Patches.Labyrinth;

/// <summary>
/// These fields appear at random when a player walks past their spawner, and the roll
/// happens on that player's game only. Whoever rolls shares the result, and the cooldown
/// so the other player doesn't get a second roll. The despawn time travels with it,
/// so both games remove the field at the same synced world time.
/// </summary>
internal static class StabilizingFieldSync
{
    internal readonly record struct Snapshot(bool HasSpawned, double NextTriggerTime, double DespawnAtWorldTime);

    internal static Snapshot? Take(StabilizingFieldSpawner spawner)
    {
        var model = spawner ? spawner._model : null;
        return model == null ? null : new Snapshot(model.HasSpawned, model.NextTriggerTime, model.DespawnAtWorldTime);
    }

    internal static void SendIfChanged(StabilizingFieldSpawner spawner, Snapshot? before)
    {
        if (HandlingPacket || before == null)
            return;

        if (!Main.Server.IsRunning && !Main.Client.IsJoined)
            return;

        var model = spawner ? spawner._model : null;
        if (model == null || string.IsNullOrEmpty(model.Id))
            return;

        var after = new Snapshot(model.HasSpawned, model.NextTriggerTime, model.DespawnAtWorldTime);
        if (after == before.Value)
            return;

        try
        {
            Main.SendToAllOrServer(new StabilizingFieldPacket { Fields = { ToState(model) } });
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Failed to send field state: {ex.Message}");
        }
    }

    private static StabilizingFieldState ToState(StabilizingFieldSpawnerModel model) => new()
    {
        SpawnerId = model.Id,
        HasSpawned = model.HasSpawned,
        NextTriggerTime = model.NextTriggerTime,
        DespawnAtWorldTime = model.DespawnAtWorldTime
    };

    internal static StabilizingFieldPacket CreateInitialPacket()
    {
        var packet = new StabilizingFieldPacket();

        try
        {
            var models = GameState ? GameState._stabilizingFieldSpawners : null;
            if (models == null)
                return packet;

            foreach (var pair in models)
            {
                if (pair.Value != null && !string.IsNullOrEmpty(pair.Key))
                    packet.Fields.Add(ToState(pair.Value));
            }
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Failed to collect field states for sync: {ex.Message}");
        }

        return packet;
    }

    /// <summary>Applies field states from another player. Sets HandlingPacket itself.</summary>
    internal static void Apply(List<StabilizingFieldState> fields)
    {
        var gameModel = GameState;
        if (!gameModel || fields.Count == 0)
            return;

        var models = gameModel._stabilizingFieldSpawners;
        if (models == null)
            return;

        var loaded = new Dictionary<string, StabilizingFieldSpawner>();
        foreach (var spawner in Resources.FindObjectsOfTypeAll<StabilizingFieldSpawner>())
        {
            var id = spawner && spawner.gameObject.scene.IsValid() ? spawner._model?.Id : null;
            if (!string.IsNullOrEmpty(id))
                loaded[id!] = spawner;
        }

        HandlingPacket = true;
        try
        {
            foreach (var state in fields)
            {
                if (string.IsNullOrEmpty(state.SpawnerId))
                    continue;

                if (!models.TryGetValue(state.SpawnerId, out var model) || model == null)
                    model = gameModel.InitializeStabilizingFieldModel(state.SpawnerId);

                if (model == null)
                    continue;

                model.NextTriggerTime = state.NextTriggerTime;
                model.DespawnAtWorldTime = state.DespawnAtWorldTime;

                if (loaded.TryGetValue(state.SpawnerId, out var spawner))
                {
                    try
                    {
                        var hasField = (bool)spawner._attachedStabilizingField;

                        if (state.HasSpawned && !hasField)
                            spawner.Spawn(false);
                        else if (!state.HasSpawned && hasField)
                            spawner.DespawnAttached();
                    }
                    catch (Exception ex)
                    {
                        SrLogger.LogDebug($"Failed to update field {state.SpawnerId}: {ex.Message}");
                    }
                }

                // Not in a loaded area: the spawner picks this up when it loads.
                model.HasSpawned = state.HasSpawned;
            }
        }
        finally
        {
            HandlingPacket = false;
        }
    }
}

[HarmonyPatch(typeof(StabilizingFieldSpawner), nameof(StabilizingFieldSpawner.OnTriggerEnter))]
internal static class OnStabilizingFieldTrigger
{
    public static void Prefix(StabilizingFieldSpawner __instance, out StabilizingFieldSync.Snapshot? __state)
        => __state = StabilizingFieldSync.Take(__instance);

    public static void Postfix(StabilizingFieldSpawner __instance, StabilizingFieldSync.Snapshot? __state)
        => StabilizingFieldSync.SendIfChanged(__instance, __state);
}

[HarmonyPatch(typeof(StabilizingFieldSpawner), nameof(StabilizingFieldSpawner.MaybeSpawn))]
internal static class OnStabilizingFieldMaybeSpawn
{
    public static void Prefix(StabilizingFieldSpawner __instance, out StabilizingFieldSync.Snapshot? __state)
        => __state = StabilizingFieldSync.Take(__instance);

    public static void Postfix(StabilizingFieldSpawner __instance, StabilizingFieldSync.Snapshot? __state)
        => StabilizingFieldSync.SendIfChanged(__instance, __state);
}

[HarmonyPatch(typeof(StabilizingFieldSpawner), nameof(StabilizingFieldSpawner.StabilizerOnObjStabilized))]
internal static class OnStabilizingFieldExtended
{
    public static void Prefix(StabilizingFieldSpawner __instance, out StabilizingFieldSync.Snapshot? __state)
        => __state = StabilizingFieldSync.Take(__instance);

    public static void Postfix(StabilizingFieldSpawner __instance, StabilizingFieldSync.Snapshot? __state)
        => StabilizingFieldSync.SendIfChanged(__instance, __state);
}
