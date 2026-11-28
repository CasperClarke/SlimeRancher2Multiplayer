using HarmonyLib;
using Il2CppMonomiPark.SlimeRancher.Caretaker;
using Il2CppMonomiPark.SlimeRancher.DataModel;
using SR2MP.Packets.Sanctuary;

namespace SR2MP.Patches.Sanctuary;

internal static class CaretakerSync
{
    private static CaretakerSpawnerModel? Model => GameState ? GameState._caretakerSpawnerModel : null;

    private static CaretakerSpawnerDirector? FindDirector()
    {
        foreach (var director in Resources.FindObjectsOfTypeAll<CaretakerSpawnerDirector>())
        {
            if (director && director.gameObject.scene.IsValid())
                return director;
        }

        return null;
    }

    internal static CaretakerPacket CreatePacket()
    {
        var model = Model;
        if (model == null)
            return new CaretakerPacket();

        return new CaretakerPacket
        {
            SpawnerId = model.CurrentSpawnerId ?? string.Empty,
            PoseId = model.CurrentPoseId ?? string.Empty,
            ExpireTime = model.CurrPoseExpireTime,
            IsFirstSpawn = model.IsFirstCaretakerSpawn,
            IsSecondSpawn = model.IsSecondCaretakerSpawn
        };
    }

    internal static void SendCurrent()
    {
        if (HandlingPacket || (!Main.Server.IsRunning && !Main.Client.IsJoined))
            return;

        try
        {
            Main.SendToAllOrServer(CreatePacket());
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Failed to send character position: {ex.Message}");
        }
    }

    /// <summary>Applies another player's pick. Sets HandlingPacket itself.</summary>
    internal static void Apply(CaretakerPacket packet)
    {
        var model = Model;
        if (model == null || string.IsNullOrEmpty(packet.SpawnerId))
            return;

        HandlingPacket = true;
        try
        {
            var director = FindDirector();
            var spawners = director ? director!._caretakerSpawners : null;

            if (spawners != null && (model.CurrentSpawnerId != packet.SpawnerId || model.CurrentPoseId != packet.PoseId))
            {
                CaretakerSpawner? target = null;
                if (spawners != null)
                {
                    foreach (var spawner in spawners)
                    {
                        if (!spawner)
                            continue;

                        if (spawner.Id == packet.SpawnerId)
                            target = spawner;
                        else
                            spawner.Despawn();
                    }
                }

                var pose = target ? FindPose(target!, packet.PoseId) : null;
                if (target && pose)
                {
                    target!.Despawn();
                    director!.Spawn(target, pose, false);
                }
            }

            model.CurrentSpawnerId = packet.SpawnerId;
            model.CurrentPoseId = packet.PoseId;
            model.CurrPoseExpireTime = packet.ExpireTime;
            model.IsFirstCaretakerSpawn = packet.IsFirstSpawn;
            model.IsSecondCaretakerSpawn = packet.IsSecondSpawn;
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Failed to move character: {ex.Message}");
        }
        finally
        {
            HandlingPacket = false;
        }
    }

    private static CaretakerPoseType? FindPose(CaretakerSpawner spawner, string poseId)
    {
        bool Matches(CaretakerPoseType? pose) =>
            pose && (pose!.ReferenceId == poseId || pose._persistenceId == poseId);

        if (Matches(spawner.OverrideFirstSpawnPose))
            return spawner.OverrideFirstSpawnPose;
        if (Matches(spawner.OverrideSecondSpawnPose))
            return spawner.OverrideSecondSpawnPose;

        if (spawner.PoseTypes != null)
        {
            foreach (var pose in spawner.PoseTypes)
            {
                if (Matches(pose))
                    return pose;
            }
        }

        return null;
    }
}

[HarmonyPatch(typeof(CaretakerSpawnerDirector), nameof(CaretakerSpawnerDirector.Spawn))]
internal static class OnCaretakerSpawned
{
    public static void Postfix() => CaretakerSync.SendCurrent();
}
