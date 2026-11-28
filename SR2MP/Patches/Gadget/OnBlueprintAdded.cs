using HarmonyLib;
using SR2MP.Packets.Gadget;

namespace SR2MP.Patches.Gadget;

/// <summary>
/// Gadget blueprints are shared: whoever unlocks one (from a character's gift, a pod or the shop)
/// unlocks it for everyone.
/// </summary>
internal static class BlueprintSync
{
    private static readonly Dictionary<string, GadgetDefinition> GadgetsById = new();

    internal static GadgetDefinition? Find(string gadgetId)
    {
        if (string.IsNullOrEmpty(gadgetId))
            return null;

        if (GadgetsById.TryGetValue(gadgetId, out var cached) && cached)
            return cached;

        GadgetsById.Clear();
        foreach (var gadget in Resources.FindObjectsOfTypeAll<GadgetDefinition>())
        {
            if (gadget && !string.IsNullOrEmpty(gadget.ReferenceId))
                GadgetsById[gadget.ReferenceId] = gadget;
        }

        return GadgetsById.TryGetValue(gadgetId, out var found) ? found : null;
    }

    /// <summary>Unlocks a blueprint received from another player. Call with HandlingPacket set.</summary>
    internal static void Unlock(string gadgetId, bool notify)
    {
        var director = SceneContext.Instance ? SceneContext.Instance.GadgetDirector : null;
        var gadget = Find(gadgetId);

        if (!director || !gadget)
            return;

        if (!director!.HasBlueprint(gadget))
            director.AddBlueprint(gadget, notify);
    }

    internal static List<string> GetUnlocked()
    {
        var unlocked = new List<string>();
        var model = SceneContext.Instance ? SceneContext.Instance.GadgetDirector?._model : null;
        if (model == null)
            return unlocked;

        foreach (var gadget in model.blueprints)
        {
            if (gadget && !string.IsNullOrEmpty(gadget.ReferenceId))
                unlocked.Add(gadget.ReferenceId);
        }

        return unlocked;
    }
}

[HarmonyPatch(typeof(GadgetDirector), nameof(GadgetDirector.AddBlueprint))]
internal static class OnBlueprintAdded
{
    public static void Postfix(GadgetDefinition blueprint, bool __result)
    {
        if (!__result || HandlingPacket)
            return;

        if (!Main.Server.IsRunning && !Main.Client.IsConnected)
            return;

        try
        {
            if (!blueprint || string.IsNullOrEmpty(blueprint.ReferenceId))
                return;

            Main.SendToAllOrServer(new BlueprintUnlockPacket { GadgetId = blueprint.ReferenceId });
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Failed to send blueprint unlock: {ex.Message}");
        }
    }
}
