using System.Text;
using HarmonyLib;
using Il2CppMonomiPark.SlimeRancher.DataModel;
using Il2CppMonomiPark.SlimeRancher.Persist;
using SR2MP.Shared.Utils;

namespace SR2MP.Patches.General;

/// <summary>
/// One gadget model the game cannot write (a NullReferenceException inside PullGadget) makes the whole save
/// fail, and nothing is written at all. This names the gadget and what it is missing in the log, and leaves
/// just that gadget out of the save so the rest of the world still saves.
/// </summary>
[HarmonyPatch(typeof(GameModelPullHelpers), nameof(GameModelPullHelpers.PullGadget))]
internal static class GadgetSaveGuard
{
    // Entries PullGadget failed on during the current PullWorld; removed from the world's list afterwards.
    internal static readonly List<IntPtr> Skipped = new();

    // The full description is logged once per gadget, then one short line per save.
    private static readonly HashSet<long> Described = new();

    public static Exception? Finalizer(Exception? __exception, PlacedGadgetV07 gadget, GadgetModel model)
    {
        if (__exception == null)
            return null;

        try
        {
            if (gadget != null)
                Skipped.Add(gadget.Pointer);

            var actorId = model != null ? model.actorId.Value : -1;
            if (Described.Add(actorId))
            {
                SrLogger.LogWarning($"Save: gadget {actorId} could not be saved and was left out of this save. "
                                    + $"{Describe(model)}\n{__exception}");
            }
            else
            {
                SrLogger.LogWarning($"Save: gadget {actorId} still cannot be saved, left out again.");
            }
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Save: failed to describe a gadget that could not be saved: {ex.Message}");
        }

        return null;
    }

    private static string Describe(GadgetModel? model)
    {
        if (model == null)
            return "The model is null.";

        var text = new StringBuilder();
        Add(text, "kind", () => model.GetIl2CppType().Name);
        Add(text, "type", () => model.ident ? model.ident.name : "NULL");
        Add(text, "scene", () => model.sceneGroup ? model.sceneGroup.name : "NULL");
        Add(text, "position", () => model.lastPosition.ToString());
        Add(text, "pre-placed", () => model._isPrePlaced.ToString());
        Add(text, "stacked ids", () => model._stackedGadgetsIds == null ? "NULL" : model._stackedGadgetsIds.Count.ToString());

        var station = model.TryCast<DroneStationGadgetModel>();
        if (station != null)
        {
            Add(text, "drone type", () => station._type.ToString());
            Add(text, "task", () =>
            {
                var task = station._taskData;
                if (task == null)
                    return "NULL";

                var target = task.TargetIdentType ? task.TargetIdentType.name : "NULL";
                return $"{task.SourceType} -> {task.SinkType}, target {task.TargetType} {target}";
            });
            Add(text, "zones", () => station.Zones == null ? "NULL" : station.Zones.Count.ToString());
            Add(text, "extraction queue", () => station._cloudPendingExtractionQueue == null
                ? "NULL"
                : station._cloudPendingExtractionQueue.Count.ToString());
            Add(text, "energy deplete time", () => station._energyDepleteTime == null ? "NULL" : station._energyDepleteTime.Value.ToString("F0"));
            Add(text, "drone at station", () => station._isDroneAtStation == null ? "NULL" : station._isDroneAtStation.Value.ToString());
            Add(text, "program", () =>
            {
                var program = station._program;
                if (program == null)
                    return "NULL";

                var next = program._nextResourceType ? program._nextResourceType.name : "NULL";
                return $"{program._State_k__BackingField}, next {next} at {program._nextResourceTime:F0}";
            });
            Add(text, "initialized", () => station.Initialized.ToString());
        }

        if (model.TryCast<WarpDepotModel>(out var depot))
        {
            Add(text, "depot ammo", () => depot.ammo == null ? "NULL" : "set");
            Add(text, "primary", () => depot.isPrimary.ToString());
            Add(text, "linked to", () => depot.linkedModel == null ? "NULL" : depot.linkedModel.actorId.Value.ToString());
        }
        else if (model.TryCast<LinkedCannonModel>(out var cannon))
            Add(text, "cannon ammo", () => cannon.Ammo == null ? "NULL" : "set");

        return text.ToString();
    }

    // Each field on its own, so one that throws does not hide the rest.
    private static void Add(StringBuilder text, string name, Func<string> value)
    {
        string shown;
        try
        {
            shown = value();
        }
        catch (Exception ex)
        {
            shown = $"<{ex.GetType().Name}>";
        }

        text.Append(text.Length == 0 ? string.Empty : ", ").Append(name).Append(": ").Append(shown);
    }
}

[HarmonyPatch(typeof(GameModelPullHelpers), nameof(GameModelPullHelpers.PullWorld))]
internal static class GadgetSaveGuardWorld
{
    public static void Prefix() => GadgetSaveGuard.Skipped.Clear();

    // A gadget PullGadget gave up on is only partly filled in; it is taken out rather than saved half-written.
    public static void Postfix(WorldV09 world)
    {
        if (GadgetSaveGuard.Skipped.Count == 0)
            return;

        try
        {
            var placed = world?.PlacedGadgets;
            if (placed == null)
                return;

            var removed = 0;
            for (var i = placed.Count - 1; i >= 0; i--)
            {
                var entry = placed[i];
                if (entry != null && GadgetSaveGuard.Skipped.Contains(entry.Pointer))
                {
                    placed.RemoveAt(i);
                    removed++;
                }
            }

            SrLogger.LogWarning($"Save: {GadgetSaveGuard.Skipped.Count} gadget(s) failed to save, {removed} half-written entr(ies) removed; the rest of the world was saved.");
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Save: could not remove gadgets that failed to save: {ex.Message}");
        }
        finally
        {
            GadgetSaveGuard.Skipped.Clear();
        }
    }
}
