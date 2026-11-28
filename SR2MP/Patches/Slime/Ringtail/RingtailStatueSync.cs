using System.Collections;
using HarmonyLib;
using Il2CppMonomiPark.SlimeRancher.DataModel;
using SR2MP.Components.Actor;
using SR2MP.Packets.Slime.Ringtail;
using SR2MP.Shared.Managers;

namespace SR2MP.Patches.Slime.Ringtail;

/// <summary>
/// Ringtails turn to stone in daylight and back at night. The game hides the slime (keeping its
/// model, marked as a statue) and spawns a separate statue actor that remembers the slime's id.
/// Only the player who owns the actor makes the change. The statue reaches everyone through the
/// usual actor packets, and <see cref="RingtailStatuePacket"/> carries the rest: which slime the
/// statue keeps, so every game can hide it, save it with the statue, and bring the same slime back.
/// </summary>
internal static class RingtailStatueSync
{
    private static bool inBecomeStatue;
    private static IdentifiableType? ringtailType;

    private static bool InMultiplayer => Main.Server.IsRunning || Main.Client.IsConnected;

    private static bool IsOwnedHere(Component component)
    {
        var networkActor = component.GetComponentInParent<NetworkActor>();
        return !networkActor || networkActor.LocallyOwned;
    }

    #region Owner side

    [HarmonyPatch(typeof(TurnToStoneInDaylight), nameof(TurnToStoneInDaylight.BecomeStatue))]
    private static class BecomeStatuePatch
    {
        public static bool Prefix(TurnToStoneInDaylight __instance)
        {
            if (InMultiplayer && !HandlingPacket && !IsOwnedHere(__instance))
                return false;

            inBecomeStatue = true;
            return true;
        }

        public static Exception? Finalizer(Exception? __exception)
        {
            inBecomeStatue = false;
            return __exception;
        }
    }

    // Called inside BecomeStatue, after the statue is spawned and before the slime is removed.
    [HarmonyPatch(typeof(RingtailStatue), nameof(RingtailStatue.SetReferencedActorModel))]
    private static class SetReferencedActorModelPatch
    {
        public static void Postfix(RingtailStatue __instance, ActorModel actorModel)
        {
            if (!inBecomeStatue || !InMultiplayer || HandlingPacket)
                return;

            try
            {
                var slime = actorModel?.TryCast<SlimeModel>();
                if (slime == null)
                    return;

                var statueId = __instance._model != null
                    ? __instance._model.actorId
                    : __instance.GetComponent<IdentifiableActor>().GetActorId();

                // The game removes the slime's object but keeps its model for the statue. That must
                // not reach the others as the slime being destroyed, or their games delete the model.
                HideSlimeObject(slime);

                var packet = CreatePacket(RingtailStatueChange.Formed, statueId, slime);
                packet.Position = __instance.transform.position;
                packet.Rotation = __instance.transform.rotation;

                // After the statue's own spawn packet, which is sent on the next frame.
                StartCoroutine(SendAfterFrames(packet, 2));
            }
            catch (Exception ex)
            {
                SrLogger.LogWarning($"Could not share a ringtail turning to stone: {ex.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(RingtailStatue), nameof(RingtailStatue.Unstatue))]
    private static class UnstatuePatch
    {
        public static bool Prefix(RingtailStatue __instance, out long __state)
        {
            __state = 0;

            if (InMultiplayer && !HandlingPacket && !IsOwnedHere(__instance))
                return false;

            var model = __instance._model;
            if (model == null)
                return true;

            if (!TryGetKeptSlime(model.referencedActorId, out var slime))
            {
                // The game would throw here every frame in the shade. Statues saved without their
                // slime (by older builds of this mod) become a fresh ringtail instead.
                if (!HandlingPacket)
                    ReplaceWithFreshRingtail(__instance, model);
                return false;
            }

            if (!InMultiplayer || HandlingPacket)
                return true;

            try
            {
                // Sent before the game removes the statue, so the others still have it to turn back.
                var packet = CreatePacket(RingtailStatueChange.Revived, model.actorId, slime);
                packet.Position = __instance.transform.position;
                packet.Rotation = __instance.transform.rotation;
                Main.SendToAllOrServer(packet);
            }
            catch (Exception ex)
            {
                SrLogger.LogWarning($"Could not share a ringtail statue turning back: {ex.Message}");
            }

            __state = slime.actorId.Value;
            return true;
        }

        public static void Postfix(long __state)
        {
            if (__state == 0 || !TryGetKeptSlime(new ActorId(__state), out var slime))
                return;

            // The game brings the slime back with InstantiateActorFromModel, which the actor sync
            // does not see, so the revived slime is made a networked actor owned here.
            var gameObject = slime.GetGameObject();
            if (!gameObject)
                return;

            var networkActor = gameObject.GetOrAddComponent<NetworkActor>();
            networkActor.LocallyOwned = true;
            networkActor.CurrentOwnerId = LocalID;
            ActorManager.Actors[__state] = slime;
        }
    }

    [HarmonyPatch(typeof(RingtailStatue), nameof(RingtailStatue.OnDeath))]
    private static class OnDeathPatch
    {
        public static void Prefix(RingtailStatue __instance, out long __state)
            => __state = __instance._model != null ? __instance._model.referencedActorId.Value : 0;

        public static void Postfix(RingtailStatue __instance, long __state)
        {
            if (__state == 0 || !InMultiplayer || HandlingPacket)
                return;

            try
            {
                Main.SendToAllOrServer(new RingtailStatuePacket
                {
                    Change = RingtailStatueChange.Broken,
                    OwnerId = LocalID,
                    StatueId = __instance._model != null ? __instance._model.actorId : new ActorId(0),
                    SlimeId = new ActorId(__state),
                });
            }
            catch (Exception ex)
            {
                SrLogger.LogWarning($"Could not share a broken ringtail statue: {ex.Message}");
            }
        }
    }

    #endregion

    #region Receiving side

    internal static void Apply(RingtailStatuePacket packet)
    {
        switch (packet.Change)
        {
            case RingtailStatueChange.Formed:
                ApplyFormed(packet);
                break;
            case RingtailStatueChange.Revived:
                ApplyRevived(packet);
                break;
            case RingtailStatueChange.Broken:
                ApplyBroken(packet);
                break;
        }
    }

    private static void ApplyFormed(RingtailStatuePacket packet)
    {
        if (TryGetKeptSlime(packet.SlimeId, out var slime))
        {
            slime.isStatue = true;
            HideSlimeObject(slime);
        }

        // The statue may arrive a little later through its own spawn packet.
        StartCoroutine(LinkWhenStatueExists(packet));
    }

    private static IEnumerator LinkWhenStatueExists(RingtailStatuePacket packet)
    {
        for (var attempt = 0; attempt < 40; attempt++)
        {
            if (GameState && GameState.TryGetIdentifiableModel(packet.StatueId, out var model))
            {
                var statue = model.TryCast<StatueFormModel>();
                if (statue == null)
                    yield break;

                var slime = GetOrCreateKeptSlime(packet);
                if (slime == null)
                    yield break;

                slime.isStatue = true;
                HideSlimeObject(slime);
                statue.referencedActorId = slime.actorId;
                yield break;
            }

            yield return new WaitForSeconds(0.25f);
        }
    }

    private static void ApplyRevived(RingtailStatuePacket packet)
    {
        var slime = GetOrCreateKeptSlime(packet);
        if (slime == null)
            return;

        slime.lastPosition = packet.Position;
        slime.lastRotation = packet.Rotation;

        HandlingPacket = true;
        try
        {
            StatueFormModel? statue = null;
            if (GameState.TryGetIdentifiableModel(packet.StatueId, out var model))
                statue = model.TryCast<StatueFormModel>();

            var statueObject = statue?.GetGameObject();
            var ringtailStatue = statueObject ? statueObject!.GetComponent<RingtailStatue>() : null;

            if (statue != null && ringtailStatue)
            {
                // The game's own change: the same effect, the slime back, the statue removed.
                statue.referencedActorId = slime.actorId;
                ringtailStatue!.Unstatue();
                ActorManager.Actors.Remove(packet.StatueId.Value);
            }
            else if (!slime.GetGameObject())
            {
                slime.isStatue = false;
                InstantiationHelpers.InstantiateActorFromModel(slime.Cast<ActorModel>());
            }
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Could not turn a ringtail statue back: {ex.Message}");
        }
        finally
        {
            HandlingPacket = false;
        }

        var gameObject = slime.GetGameObject();
        if (!gameObject)
            return;

        var networkActor = gameObject.GetOrAddComponent<NetworkActor>();
        networkActor.LocallyOwned = false;
        networkActor.CachedLocallyOwned = false;
        networkActor.CurrentOwnerId = packet.OwnerId;
        networkActor.previousPosition = packet.Position;
        networkActor.nextPosition = packet.Position;
        networkActor.previousRotation = packet.Rotation;
        networkActor.nextRotation = packet.Rotation;
        ActorManager.Actors[packet.SlimeId.Value] = slime;
    }

    private static void ApplyBroken(RingtailStatuePacket packet)
    {
        if (!TryGetKeptSlime(packet.SlimeId, out var slime) || !slime.isStatue || slime.GetGameObject())
            return;

        HandlingPacket = true;
        try
        {
            GameState.identifiables.Remove(slime.actorId);
            if (GameState.identifiablesByIdent.TryGetValue(slime.ident, out var byIdent))
                byIdent.Remove(slime.Cast<IdentifiableModel>());
            GameState.DestroyIdentifiableModel(slime.Cast<IdentifiableModel>());
            ActorManager.Actors.Remove(packet.SlimeId.Value);
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Could not remove the slime kept by a broken statue: {ex.Message}");
        }
        finally
        {
            HandlingPacket = false;
        }
    }

    #endregion

    #region Helpers

    /// <summary>The links for every statue in the world, for a player who just joined.</summary>
    internal static List<RingtailStatuePacket> CreateInitialPackets()
    {
        var packets = new List<RingtailStatuePacket>();
        if (!GameState)
            return packets;

        foreach (var entry in GameState.identifiables)
        {
            var statue = entry.value.TryCast<StatueFormModel>();
            if (statue == null || !TryGetKeptSlime(statue.referencedActorId, out var slime))
                continue;

            var packet = CreatePacket(RingtailStatueChange.Formed, statue.actorId, slime);
            packet.Position = statue.lastPosition;
            packet.Rotation = statue.lastRotation;
            packets.Add(packet);
        }

        return packets;
    }

    private static RingtailStatuePacket CreatePacket(RingtailStatueChange change, ActorId statueId, SlimeModel slime) => new()
    {
        Change = change,
        OwnerId = LocalID,
        StatueId = statueId,
        SlimeId = slime.actorId,
        SlimeType = NetworkActorManager.GetPersistentID(slime.ident),
        SceneGroup = (byte)NetworkSceneManager.GetPersistentID(slime.sceneGroup),
        Position = slime.lastPosition,
        Rotation = slime.lastRotation,
        FirstAppearance = slime.firstAppearanceSaveSet,
        SecondAppearance = slime.secondAppearanceSaveSet,
    };

    private static IEnumerator SendAfterFrames(RingtailStatuePacket packet, int frames)
    {
        for (var i = 0; i < frames; i++)
            yield return null;

        if (InMultiplayer)
            Main.SendToAllOrServer(packet);
    }

    private static bool TryGetKeptSlime(ActorId id, out SlimeModel slime)
    {
        slime = null!;
        if (id.Value == 0 || !GameState || !GameState.TryGetIdentifiableModel(id, out var model))
            return false;

        slime = model.TryCast<SlimeModel>()!;
        return slime != null;
    }

    private static void HideSlimeObject(SlimeModel slime)
    {
        ActorManager.Actors.Remove(slime.actorId.Value);

        var gameObject = slime.GetGameObject();
        if (!gameObject)
            return;

        var networkActor = gameObject.GetComponent<NetworkActor>();
        if (networkActor)
            networkActor.SuppressDestroyPacket = true;

        // On the owner the game destroys the object itself right after this.
        if (!inBecomeStatue)
            Object.Destroy(gameObject);
    }

    /// <summary>
    /// The kept slime, recreated from the packet when this game never had it (it joined while the
    /// slime was already stone, so the host's world only sent the statue).
    /// </summary>
    private static SlimeModel? GetOrCreateKeptSlime(RingtailStatuePacket packet)
    {
        if (TryGetKeptSlime(packet.SlimeId, out var existing))
            return existing;

        if (GameState.TryGetIdentifiableModel(packet.SlimeId, out _))
            return null;

        if (!ActorManager.ActorTypes.TryGetValue(packet.SlimeType, out var type) || !type)
            return null;

        try
        {
            var scene = NetworkSceneManager.GetSceneGroup(packet.SceneGroup);
            var model = GameState.CreateActorModel(packet.SlimeId, type, scene, packet.Position, packet.Rotation)
                .TryCast<IdentifiableModel>();
            var slime = model?.TryCast<SlimeModel>();
            if (model == null || slime == null)
                return null;

            slime.firstAppearanceSaveSet = packet.FirstAppearance;
            slime.secondAppearanceSaveSet = packet.SecondAppearance;
            slime.isStatue = true;

            GameState.identifiables[packet.SlimeId] = model;
            if (GameState.identifiablesByIdent.TryGetValue(type, out var actors))
                actors.Add(model);
            else
            {
                actors = new CppCollections.List<IdentifiableModel>();
                actors.Add(model);
                GameState.identifiablesByIdent.Add(type, actors);
            }

            return slime;
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Could not recreate the slime kept by a ringtail statue: {ex.Message}");
            return null;
        }
    }

    private static void ReplaceWithFreshRingtail(RingtailStatue statue, StatueFormModel model)
    {
        try
        {
            ringtailType ??= ActorManager.ActorTypes.Values.FirstOrDefault(t =>
                t && string.Equals(t.name, "Ringtail", StringComparison.OrdinalIgnoreCase));

            if (!ringtailType || !ringtailType!.prefab)
                return;

            var transform = statue.transform;
            var slime = InstantiationHelpers.InstantiateActor(
                ringtailType.prefab, model.sceneGroup, transform.position, transform.rotation, false,
                SlimeAppearance.AppearanceSaveSet.NONE, SlimeAppearance.AppearanceSaveSet.NONE,
                new Il2CppSystem.Nullable<Il2CppMonomiPark.SlimeRancher.Player.AmmoSlot.AmmoMetadata>(), false, false);

            if (slime)
                Destroyer.DestroyActor(statue.gameObject, "SR2MP.RepairRingtailStatue", false);
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Could not repair a ringtail statue without its slime: {ex.Message}");
        }
    }

    #endregion
}
