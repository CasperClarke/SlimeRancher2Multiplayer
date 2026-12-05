using Il2CppMonomiPark.SlimeRancher.Drone;
using SR2MP.Packets.Loading;
using SR2MP.Packets.World;

namespace SR2MP.Shared.Managers;

internal static partial class NetworkDroneManager
{
    // Explorer-drone resource spots are shared by checking them for changes, not by patching
    // DiscoverableResourceDataStore.UpdateResourceData: that takes a non-blittable struct by
    // reference, and a Harmony patch on such a method crashes the game inside the .NET runtime.

    // What each spot looked like last time, by scene and slot, and which scenes have a baseline.
    private static readonly Dictionary<(int Scene, int Index), string> ResourceSnapshot = new();
    private static readonly Dictionary<int, int> BaselinedScenes = new(); // scene -> slot count
    private static int resourceScanCursor;
    private static float nextResourceScan;
    private static bool resourceSessionActive;

    // One scene is checked per step, so the cost is spread out over frames.
    private const float ResourceScanStep = 0.25f;

    /// <summary>Called every frame on the main thread. Sends the drone resource spots that changed here.</summary>
    internal static void TickResources()
    {
        if (!Main.Server.IsRunning && !Main.Client.IsConnected)
        {
            if (resourceSessionActive)
                ClearResourceSnapshot();

            return;
        }

        resourceSessionActive = true;

        var now = UnityEngine.Time.realtimeSinceStartup;
        if (now < nextResourceScan)
            return;

        nextResourceScan = now + ResourceScanStep;

        var scenes = NetworkSceneManager.GetAllSceneGroups().ToList();
        if (scenes.Count == 0)
            return;

        resourceScanCursor = (resourceScanCursor + 1) % scenes.Count;
        var (sceneId, group) = scenes[resourceScanCursor];

        try
        {
            ScanSceneResources(sceneId, group?.DiscoverableResources);
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Failed to check drone resources for scene {sceneId}: {ex.Message}");
        }
    }

    private static void ScanSceneResources(int sceneId, DiscoverableResourceDataStore? store)
    {
        var data = store?._resourceData;
        var count = data?.Length ?? 0;

        // First look at a scene, or the game refilled it (loading it, or the host's spots on join):
        // take what is there as the baseline without sending anything.
        if (!BaselinedScenes.TryGetValue(sceneId, out var knownCount) || knownCount != count)
        {
            BaselinedScenes[sceneId] = count;
            for (var i = 0; i < count; i++)
                ResourceSnapshot[(sceneId, i)] = Signature(CreateEntry(data![i]));

            return;
        }

        var changed = new List<(int Index, DroneResourcePacket.DroneResourceEntry Entry, string Signature)>();

        for (var i = 0; i < count; i++)
        {
            var entry = CreateEntry(data![i]);
            var signature = Signature(entry);

            if (!ResourceSnapshot.TryGetValue((sceneId, i), out var previous) || previous != signature)
                changed.Add((i, entry, signature));
        }

        foreach (var (index, _, signature) in changed)
            ResourceSnapshot[(sceneId, index)] = signature;

        // Drones change a few spots at a time. Most of a scene changing at once is the game
        // reloading its spots, which every player does on their own, so it isn't sent.
        if (changed.Count > 8 && changed.Count * 4 > count)
            return;

        foreach (var (index, entry, _) in changed)
        {
            Main.SendToAllOrServer(new DroneResourcePacket
            {
                Scene = sceneId,
                Index = index,
                Entry = entry
            });
        }
    }

    /// <summary>Records a spot another player changed, so it isn't sent back to them.</summary>
    internal static void NoteResourceApplied(int sceneId, DiscoverableResourceDataStore store, int index)
    {
        var data = store._resourceData;
        if (data == null || index < 0 || index >= data.Length)
            return;

        if (!BaselinedScenes.TryGetValue(sceneId, out var knownCount) || knownCount != data.Length)
            return; // The next check takes a fresh baseline anyway.

        ResourceSnapshot[(sceneId, index)] = Signature(CreateEntry(data[index]));
    }

    private static void ClearResourceSnapshot()
    {
        ResourceSnapshot.Clear();
        BaselinedScenes.Clear();
        resourceSessionActive = false;
    }

    private static string Signature(DroneResourcePacket.DroneResourceEntry entry)
    {
        if (!entry.Valid)
            return "-";

        return $"{entry.Id}|{entry.Location}|{entry.OffsetLocation}|{string.Join(",", entry.TypeIds)}";
    }

    internal static InitialDroneResourcesPacket CreateInitialPacket()
    {
        var packet = new InitialDroneResourcesPacket();

        foreach (var (sceneId, group) in NetworkSceneManager.GetAllSceneGroups())
        {
            try
            {
                var store = group?.DiscoverableResources;
                var data = store?._resourceData;
                if (data == null || data.Length == 0)
                    continue;

                var scene = new InitialDroneResourcesPacket.SceneEntries { Scene = sceneId };

                foreach (var slot in data)
                    scene.Entries.Add(CreateEntry(slot));

                packet.Scenes.Add(scene);
            }
            catch (Exception ex)
            {
                SrLogger.LogDebug($"Failed to get drone resources for scene {sceneId}: {ex.Message}");
            }
        }

        return packet;
    }

    internal static DroneResourcePacket.DroneResourceEntry CreateEntry(DiscoverableResourceData? data)
    {
        if (data?._initialized != true)
            return new DroneResourcePacket.DroneResourceEntry();

        var entry = new DroneResourcePacket.DroneResourceEntry
        {
            Valid = true,
            Id = data._id ?? string.Empty,
            Location = data._location,
            OffsetLocation = data._offsetLocation
        };

        var types = data._identifiableTypes;
        if (types != null)
        {
            foreach (var type in types)
            {
                if (type != null)
                    entry.TypeIds.Add(NetworkActorManager.GetPersistentID(type));
            }
        }

        return entry;
    }

    internal static void ApplyInitialResources(InitialDroneResourcesPacket packet)
    {
        foreach (var scene in packet.Scenes)
        {
            try
            {
                var store = NetworkSceneManager.GetSceneGroup(scene.Scene)?.DiscoverableResources;
                if (store == null)
                    continue;

                var data = new CppCollections.List<DiscoverableResourceData>(scene.Entries.Count);

                foreach (var entry in scene.Entries)
                    data.Add(ToResourceData(entry));

                store.SetAllDiscoverableResourceData(data);

                // These are the host's, not changes made here: take them as the new baseline.
                BaselinedScenes.Remove(scene.Scene);
            }
            catch (Exception ex)
            {
                SrLogger.LogWarning($"Failed to apply discoverable resources for scene {scene.Scene}: {ex.Message}");
            }
        }
    }

    internal static DiscoverableResourceData ToResourceData(DroneResourcePacket.DroneResourceEntry entry)
    {
        var types = new CppCollections.List<IdentifiableType>();

        foreach (var typeId in entry.TypeIds)
        {
            if (ActorManager.ActorTypes.TryGetValue(typeId, out var type) && type != null)
                types.Add(type);
        }

        var data = new DiscoverableResourceData(entry.Id, entry.Location, entry.OffsetLocation, types)
        {
            _initialized = entry.Valid
        };

        return data;
    }
}
