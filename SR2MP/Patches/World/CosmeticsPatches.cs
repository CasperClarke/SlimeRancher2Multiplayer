using HarmonyLib;
using Il2CppMonomiPark.SlimeRancher.DataModel;
using Il2CppMonomiPark.SlimeRancher.Ranch;
using SR2MP.Packets.World;

namespace SR2MP.Patches.World;

/// <summary>
/// Ranch colour schemes (owned and applied) and slime appearances live in each player's own save,
/// so changes on one game never reached the other. The vacpack's colour stays per player.
/// </summary>
internal static class CosmeticsSync
{
    private static bool IsOnline => Main.Server.IsRunning || Main.Client.IsJoined;

    private static PaletteDirector? Palettes => SceneContext.Instance ? SceneContext.Instance.PaletteDirector : null;
    private static SlimeAppearanceDirector? Appearances => SceneContext.Instance ? SceneContext.Instance.SlimeAppearanceDirector : null;

    private static Dictionary<string, Palette>? palettesById;
    private static Dictionary<string, PaletteTarget>? targetsById;

    #region Palettes

    internal static bool IsSharedTarget(PaletteTarget? target)
        => target && target!.TryCast<VacPaletteTarget>() == null;

    internal static Palette? FindPalette(string id)
    {
        if (string.IsNullOrEmpty(id))
            return null;

        if (palettesById == null || !palettesById.TryGetValue(id, out var cached) || !cached)
        {
            palettesById = new Dictionary<string, Palette>();
            foreach (var palette in Resources.FindObjectsOfTypeAll<Palette>())
            {
                if (palette && !string.IsNullOrEmpty(palette.ReferenceId))
                    palettesById[palette.ReferenceId] = palette;
            }
        }

        return palettesById.TryGetValue(id, out var found) ? found : null;
    }

    private static PaletteTarget? FindTarget(string id)
    {
        if (string.IsNullOrEmpty(id))
            return null;

        if (targetsById == null || !targetsById.TryGetValue(id, out var cached) || !cached)
        {
            targetsById = new Dictionary<string, PaletteTarget>();
            foreach (var target in Resources.FindObjectsOfTypeAll<PaletteTarget>())
            {
                if (target && !string.IsNullOrEmpty(target.ReferenceId))
                    targetsById[target.ReferenceId] = target;
            }
        }

        return targetsById.TryGetValue(id, out var found) ? found : null;
    }

    internal static void SendPalette(PaletteTarget? target, Palette? palette)
    {
        if (HandlingPacket || !IsOnline || !palette)
            return;

        if (target != null && !IsSharedTarget(target))
            return;

        try
        {
            Main.SendToAllOrServer(new RanchPalettePacket
            {
                TargetId = target ? target!.ReferenceId ?? string.Empty : string.Empty,
                PaletteId = palette!.ReferenceId ?? string.Empty
            });
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Failed to send ranch colours: {ex.Message}");
        }
    }

    /// <summary>Call with HandlingPacket set.</summary>
    internal static void ApplyPalette(string targetId, string paletteId)
    {
        var director = Palettes;
        var palette = FindPalette(paletteId);
        if (!director || !palette)
            return;

        if (!director!.IsOwned(palette))
            director.SetOwned(palette);

        if (string.IsNullOrEmpty(targetId))
            return;

        var target = FindTarget(targetId);
        if (!IsSharedTarget(target))
            return;

        if (director.GetPaletteForTarget(target) != palette)
            director.SetPalette(target, palette);
    }

    #endregion

    #region Slime appearances

    private static SlimeDefinition? FindSlime(string id)
    {
        if (string.IsNullOrEmpty(id))
            return null;

        foreach (var type in ActorManager.ActorTypes.Values)
        {
            if (type && type.ReferenceId == id)
                return type.TryCast<SlimeDefinition>();
        }

        return null;
    }

    internal static void SendAppearance(SlimeAppearanceChange change, SlimeDefinition? slime, SlimeAppearance? appearance)
    {
        if (HandlingPacket || !IsOnline || !slime)
            return;

        try
        {
            Main.SendToAllOrServer(new SlimeAppearancePacket
            {
                Change = change,
                SlimeId = slime!.ReferenceId ?? string.Empty,
                SaveSet = appearance ? (int)appearance!.SaveSet : 0
            });
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Failed to send slime appearance: {ex.Message}");
        }
    }

    /// <summary>Call with HandlingPacket set.</summary>
    internal static void ApplyAppearance(SlimeAppearanceChange change, string slimeId, int saveSet)
    {
        var director = Appearances;
        var slime = FindSlime(slimeId);
        if (!director || !slime)
            return;

        if (change == SlimeAppearanceChange.StyleDiscovered)
        {
            var discoveries = director!.secretStyleDiscoveriesModel;
            if (discoveries != null && !discoveries.IsDiscovered(slime))
                discoveries.Discover(slime);
            return;
        }

        var appearance = slime!.GetAppearanceForSet((SlimeAppearance.AppearanceSaveSet)saveSet);
        if (!appearance)
            return;

        if (change == SlimeAppearanceChange.Unlocked)
        {
            if (!director!.IsAppearanceUnlocked(slime, appearance))
                director.UnlockAppearance(slime, appearance);
        }
        else if (director!.GetChosenSlimeAppearance(slime) != appearance)
        {
            director.UpdateChosenSlimeAppearance(slime, appearance);
        }
    }

    #endregion

    #region Join

    internal static InitialCosmeticsPacket CreateInitialPacket()
    {
        var packet = new InitialCosmeticsPacket();

        try
        {
            var palettes = Palettes;
            var applied = palettes ? palettes!._model?._appliedPalettes : null;
            if (applied != null)
            {
                foreach (var pair in applied)
                {
                    if (!IsSharedTarget(pair.Key) || !pair.Value)
                        continue;

                    packet.AppliedPalettes.Add(new AppliedPalette
                    {
                        TargetId = pair.Key.ReferenceId ?? string.Empty,
                        PaletteId = pair.Value.ReferenceId ?? string.Empty
                    });
                }
            }

            var owned = palettes ? palettes!._paletteInventoryModel?._ownedPalettes : null;
            if (owned != null)
            {
                foreach (var pair in owned)
                {
                    var id = pair.Value ? pair.Value.ReferenceId : pair.Key;
                    if (!string.IsNullOrEmpty(id))
                        packet.OwnedPalettes.Add(id!);
                }
            }
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Failed to collect ranch colours for sync: {ex.Message}");
        }

        try
        {
            var appearances = Appearances;
            var selections = appearances ? appearances!.appearanceSelections : null;
            if (selections != null)
            {
                var states = new Dictionary<string, SlimeAppearanceState>();

                SlimeAppearanceState Get(SlimeDefinition slime)
                {
                    var id = slime.ReferenceId ?? string.Empty;
                    if (!states.TryGetValue(id, out var state))
                        states[id] = state = new SlimeAppearanceState { SlimeId = id };
                    return state;
                }

                if (selections._unlocks != null)
                {
                    foreach (var pair in selections._unlocks)
                    {
                        if (!pair.Key || pair.Value == null)
                            continue;

                        var state = Get(pair.Key);
                        foreach (var appearance in pair.Value)
                        {
                            if (appearance)
                                state.UnlockedSets.Add((int)appearance.SaveSet);
                        }
                    }
                }

                if (selections._selections != null)
                {
                    foreach (var pair in selections._selections)
                    {
                        if (!pair.Key || !pair.Value)
                            continue;

                        var state = Get(pair.Key);
                        state.HasChosen = true;
                        state.ChosenSet = (int)pair.Value.SaveSet;
                    }
                }

                packet.Appearances.AddRange(states.Values.Where(s => !string.IsNullOrEmpty(s.SlimeId)));
            }

            var discovered = appearances ? appearances!.secretStyleDiscoveriesModel?.discoveredSecretStyles : null;
            if (discovered != null)
            {
                foreach (var type in discovered)
                {
                    if (type && !string.IsNullOrEmpty(type.ReferenceId))
                        packet.DiscoveredStyles.Add(type.ReferenceId);
                }
            }
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Failed to collect slime appearances for sync: {ex.Message}");
        }

        return packet;
    }

    internal static void ApplyInitial(InitialCosmeticsPacket packet)
    {
        HandlingPacket = true;
        try
        {
            foreach (var id in packet.OwnedPalettes)
                TryApply(() => ApplyPalette(string.Empty, id));

            foreach (var applied in packet.AppliedPalettes)
                TryApply(() => ApplyPalette(applied.TargetId, applied.PaletteId));

            foreach (var state in packet.Appearances)
            {
                foreach (var set in state.UnlockedSets)
                    TryApply(() => ApplyAppearance(SlimeAppearanceChange.Unlocked, state.SlimeId, set));

                if (state.HasChosen)
                    TryApply(() => ApplyAppearance(SlimeAppearanceChange.Chosen, state.SlimeId, state.ChosenSet));
            }

            foreach (var id in packet.DiscoveredStyles)
                TryApply(() => ApplyAppearance(SlimeAppearanceChange.StyleDiscovered, id, 0));
        }
        finally
        {
            HandlingPacket = false;
        }
    }

    private static void TryApply(Action apply)
    {
        try { apply(); }
        catch (Exception ex) { SrLogger.LogDebug($"Failed to apply a cosmetic: {ex.Message}"); }
    }

    #endregion
}

[HarmonyPatch(typeof(PaletteDirector), nameof(PaletteDirector.SetPalette))]
internal static class OnRanchPaletteApplied
{
    public static void Postfix(PaletteTarget target, Palette palette) => CosmeticsSync.SendPalette(target, palette);
}

[HarmonyPatch(typeof(PaletteInventoryModel), nameof(PaletteInventoryModel.SetOwned))]
internal static class OnRanchPaletteOwned
{
    public static void Postfix(Palette palette, bool __result)
    {
        if (__result)
            CosmeticsSync.SendPalette(null, palette);
    }
}

[HarmonyPatch(typeof(SlimeAppearanceDirector), nameof(SlimeAppearanceDirector.UnlockAppearance))]
internal static class OnSlimeAppearanceUnlocked
{
    public static void Postfix(SlimeDefinition slimeDefinition, SlimeAppearance appearance)
        => CosmeticsSync.SendAppearance(SlimeAppearanceChange.Unlocked, slimeDefinition, appearance);
}

[HarmonyPatch(typeof(SlimeAppearanceDirector), nameof(SlimeAppearanceDirector.UpdateChosenSlimeAppearance))]
internal static class OnSlimeAppearanceChosen
{
    public static void Postfix(SlimeDefinition definition, SlimeAppearance newChosenAppearance)
        => CosmeticsSync.SendAppearance(SlimeAppearanceChange.Chosen, definition, newChosenAppearance);
}

[HarmonyPatch(typeof(SecretStyleDiscoveriesModel), nameof(SecretStyleDiscoveriesModel.Discover))]
internal static class OnSlimeStyleDiscovered
{
    public static void Postfix(SlimeDefinition slimeDefinition, bool __result)
    {
        if (__result)
            CosmeticsSync.SendAppearance(SlimeAppearanceChange.StyleDiscovered, slimeDefinition, null);
    }
}
