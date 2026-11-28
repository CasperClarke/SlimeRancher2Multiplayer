using System.Text;
using HarmonyLib;
using Il2CppMonomiPark.SlimeRancher.DataModel;
using Il2CppMonomiPark.SlimeRancher.Labyrinth;
using SR2MP.Packets.Labyrinth;

namespace SR2MP.Patches.Labyrinth;

/// <summary>
/// A late-game area changes on a schedule the game rolls at random, separately on each game.
/// The host's schedule wins: clients stop rolling their own while connected, and the host
/// sends its schedule on join and whenever it rolls more.
/// </summary>
internal static class DisruptionForecastSync
{
    private const float HostCheckInterval = 1f;

    private static float nextHostCheck;
    private static string? lastSentSignature;

    internal static bool IsClient => Main.Client.IsConnected && !Main.Server.IsRunning;

    private static PrismaDisruptionModel? Model
    {
        get
        {
            var director = SceneContext.Instance ? SceneContext.Instance.PrismaDirector : null;
            return director ? director!._model : null;
        }
    }

    #region Host

    /// <summary>Runs every frame on the host (from the game's own time update).</summary>
    internal static void HostTick()
    {
        if (!Main.Server.IsRunning || Main.Server.GetClientCount == 0)
        {
            lastSentSignature = null;
            return;
        }

        if (UnityEngine.Time.unscaledTime < nextHostCheck)
            return;

        nextHostCheck = UnityEngine.Time.unscaledTime + HostCheckInterval;

        try
        {
            var model = Model;
            if (model == null)
                return;

            var signature = Signature(model);
            if (signature == lastSentSignature)
                return;

            lastSentSignature = signature;
            Main.Server.SendToAll(CreatePacket(model));
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Failed to send area schedule: {ex.Message}");
        }
    }

    internal static DisruptionForecastPacket CreatePacket() =>
        Model is { } model ? CreatePacket(model) : new DisruptionForecastPacket();

    private static DisruptionForecastPacket CreatePacket(PrismaDisruptionModel model)
    {
        var packet = new DisruptionForecastPacket { ForecastedTime = model._forecastedTime };

        try
        {
            var areas = model._areaDatas;
            if (areas == null)
                return packet;

            foreach (var pair in areas)
            {
                var guid = pair.Key ? pair.Key.Guid : null;
                var data = pair.Value;
                if (string.IsNullOrEmpty(guid) || data == null)
                    continue;

                var area = new DisruptionAreaForecast
                {
                    AreaGuid = guid!,
                    ForecastUnlocked = data.ForecastUnlocked,
                    LastCompletionTime = data.LastCompletionTime
                };

                if (data.Forecast != null)
                {
                    foreach (var pattern in data.Forecast)
                    {
                        if (pattern == null)
                            continue;

                        var patternData = new DisruptionPatternData { EndTime = pattern.EndTime };
                        if (pattern.Entries != null)
                        {
                            foreach (var entry in pattern.Entries)
                            {
                                if (entry == null)
                                    continue;

                                patternData.StartTimes.Add(entry.StartTime);
                                patternData.Levels.Add((int)entry.Level);
                            }
                        }

                        area.Patterns.Add(patternData);
                    }
                }

                packet.Areas.Add(area);
            }
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Failed to collect area schedule for sync: {ex.Message}");
        }

        return packet;
    }

    private static string Signature(PrismaDisruptionModel model)
    {
        var builder = new StringBuilder();
        var areas = model._areaDatas;
        if (areas == null)
            return string.Empty;

        foreach (var pair in areas)
        {
            var data = pair.Value;
            if (data == null)
                continue;

            var forecast = data.Forecast;
            var count = forecast?.Count ?? 0;
            var lastEnd = count > 0 ? forecast![count - 1]?.EndTime ?? 0 : 0;
            var firstStart = count > 0 ? forecast![0]?.StartTime ?? 0 : 0;

            builder.Append(pair.Key ? pair.Key.Guid : "?")
                .Append(':').Append(data.ForecastUnlocked ? 1 : 0)
                .Append(':').Append(count)
                .Append(':').Append(firstStart)
                .Append(':').Append(lastEnd)
                .Append(':').Append(data.LastCompletionTime)
                .Append('|');
        }

        return builder.ToString();
    }

    #endregion

    #region Client

    /// <summary>Replaces the local schedule with the host's. Sets HandlingPacket itself.</summary>
    internal static void Apply(DisruptionForecastPacket packet)
    {
        var model = Model;
        var areas = model?._areaDatas;
        if (model == null || areas == null)
            return;

        var byGuid = new Dictionary<string, PrismaDisruptionModel.DisruptionAreaData>();
        foreach (var pair in areas)
        {
            if (pair.Key && pair.Value != null && !string.IsNullOrEmpty(pair.Key.Guid))
                byGuid[pair.Key.Guid] = pair.Value;
        }

        var now = SceneContext.Instance.TimeDirector.WorldTime();

        HandlingPacket = true;
        try
        {
            foreach (var area in packet.Areas)
            {
                if (!byGuid.TryGetValue(area.AreaGuid, out var data) || data.Forecast == null)
                    continue;

                var levelBefore = data.GetStateAtTime(now);

                data.Forecast.Clear();
                foreach (var patternData in area.Patterns)
                {
                    var entries = new CppCollections.List<DisruptionPatternEntry>();
                    var count = Math.Min(patternData.StartTimes.Count, patternData.Levels.Count);
                    for (var i = 0; i < count; i++)
                        entries.Add(new DisruptionPatternEntry(patternData.StartTimes[i], (DisruptionLevel)patternData.Levels[i]));

                    data.Forecast.Add(new DisruptionPattern(entries, patternData.EndTime));
                }

                data.ForecastUnlocked = area.ForecastUnlocked;
                data.LastCompletionTime = area.LastCompletionTime;

                // If the area should look different right now, make the game re-apply it on its next update,
                // otherwise just point it at the next scheduled change.
                if (data.GetStateAtTime(now) != levelBefore)
                    data.NextChangeTime = 0;
                else
                    data.CacheChangeTime(now);
            }

            model._forecastedTime = packet.ForecastedTime;
        }
        finally
        {
            HandlingPacket = false;
        }
    }

    #endregion
}

[HarmonyPatch(typeof(PrismaDisruptionModel), nameof(PrismaDisruptionModel.PopulateTimedForecasts))]
internal static class OnPopulateTimedForecasts
{
    // Clients use the host's schedule instead of rolling their own.
    public static bool Prefix() => !DisruptionForecastSync.IsClient;
}

[HarmonyPatch(typeof(PrismaDisruptionModel), nameof(PrismaDisruptionModel.PopulateInitialForecasts))]
internal static class OnPopulateInitialForecasts
{
    public static bool Prefix() => !DisruptionForecastSync.IsClient;
}

[HarmonyPatch(typeof(PrismaDirector), nameof(PrismaDirector.OnTimePassed))]
internal static class OnPrismaTimePassed
{
    public static void Postfix() => DisruptionForecastSync.HostTick();
}
