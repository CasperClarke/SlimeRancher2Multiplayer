using HarmonyLib;
using SR2MP.Packets.World;

namespace SR2MP.Patches.World;

/// <summary>
/// Zone resets (crates, hidden items, ginger) are random and spawn real actors, so only the host
/// runs them. The spawned actors reach the client through the normal actor sync, which stops
/// both players from rolling their own set and doubling up.
/// </summary>
internal static class ZoneResetGate
{
    internal static bool IsClient => Main.Client.IsConnected && !Main.Server.IsRunning;
}

[HarmonyPatch(typeof(ZoneDirector), nameof(ZoneDirector.ResetCrates))]
internal static class ZoneResetCratesGate
{
    public static bool Prefix() => !ZoneResetGate.IsClient;
}

[HarmonyPatch(typeof(ZoneDirector), nameof(ZoneDirector.ResetAuxItems))]
internal static class ZoneResetAuxItemsGate
{
    public static bool Prefix() => !ZoneResetGate.IsClient;
}

[HarmonyPatch(typeof(ZoneDirector), nameof(ZoneDirector.ResetGingerPatches))]
internal static class ZoneResetGingerGate
{
    public static bool Prefix() => !ZoneResetGate.IsClient;
}

/// <summary>
/// Phasing resources hop between sites at random. The host picks; the client mirrors the
/// host's set of occupied sites.
/// </summary>
internal static class PhaseSiteSync
{
    private const float CheckInterval = 1f;

    private static float nextCheck;
    private static string lastSignature = string.Empty;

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

    internal static void ResetSignature() => lastSignature = string.Empty;

    /// <summary>Host only: send the site set if it changed since the last check.</summary>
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

    /// <summary>Client only. Rebuilds loaded sites to match the host and stores the set for later loads.</summary>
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

        // Keep the saved set identical to the host's, so zones loaded later place objects the same way.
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

        var toClear = new List<PhaseSite>();
        foreach (var site in occupied)
        {
            if (site && !wanted.Contains(site.Id))
                toClear.Add(site);
        }

        var toFill = new List<PhaseSite>();
        foreach (var site in available)
        {
            if (site && wanted.Contains(site.Id))
                toFill.Add(site);
        }

        foreach (var site in toClear)
        {
            var obj = site.PhaseableObject;
            director.ClearSite(site);
            if (obj)
                Destroyer.Destroy(obj.gameObject, "SR2MP.PhaseSiteSync");
        }

        foreach (var site in toFill)
            director.PlacePhaseObject(site);
    }
}

[HarmonyPatch(typeof(PhaseSiteDirector), nameof(PhaseSiteDirector.Update))]
internal static class PhaseSiteDirectorUpdate
{
    public static bool Prefix() => !ZoneResetGate.IsClient;

    public static void Postfix()
    {
        if (Main.Server.IsRunning)
            PhaseSiteSync.HostTick();
    }
}
