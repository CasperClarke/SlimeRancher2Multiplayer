namespace SR2MP.Shared.Utils;

/// <summary>
/// Counts the ownership claims (ActorTransfer packets) this game sends, by the code that sent them,
/// and writes one line a minute while any were sent. Each claim is a reliable packet, so a flood of
/// them fills the resend queue during a network outage; this says which rule is sending them.
/// </summary>
internal static class OwnershipClaimStats
{
    private const float ReportInterval = 60f;

    private static readonly object Gate = new();
    private static readonly Dictionary<string, (int Count, HashSet<long> Actors)> Sites = new();
    private static float windowStart = -1f;

    /// <summary>A short name for the code that claimed: the caller's file and method, or a given label.</summary>
    internal static string Site(string callerFile, string callerMember)
    {
        if (string.IsNullOrEmpty(callerMember))
            return callerFile;

        // Built on another machine the path can use either separator.
        var slash = Math.Max(callerFile.LastIndexOf('/'), callerFile.LastIndexOf('\\'));
        var file = slash >= 0 ? callerFile[(slash + 1)..] : callerFile;
        if (file.EndsWith(".cs", StringComparison.Ordinal))
            file = file[..^3];

        return $"{file}.{callerMember}";
    }

    internal static void Count(string site, long actorId)
    {
        var now = UnityEngine.Time.realtimeSinceStartup;
        string? report = null;

        lock (Gate)
        {
            if (windowStart < 0f)
                windowStart = now;

            if (!Sites.TryGetValue(site, out var entry))
                entry = (0, new HashSet<long>());

            entry.Actors.Add(actorId);
            Sites[site] = (entry.Count + 1, entry.Actors);

            if (now - windowStart >= ReportInterval)
            {
                report = BuildReport(now - windowStart);
                Sites.Clear();
                windowStart = now;
            }
        }

        if (report != null)
            SrLogger.LogMessage(report);
    }

    private static string BuildReport(float seconds)
    {
        var total = 0;
        var parts = new List<string>();

        foreach (var (site, entry) in Sites.OrderByDescending(pair => pair.Value.Count))
        {
            total += entry.Count;
            parts.Add($"{site} {entry.Count} ({entry.Actors.Count} actors)");
        }

        return $"Ownership claims sent in the last {seconds:0} s: {total} ({total / Math.Max(seconds, 1f):0.0}/s): {string.Join(", ", parts)}";
    }
}
