using System.Collections;
using System.Net;
using Il2CppMonomiPark.SlimeRancher.DataModel;
using Il2CppMonomiPark.SlimeRancher.Player.PlayerItems;
using Il2CppMonomiPark.SlimeRancher.Slime;
using Il2CppMonomiPark.SlimeRancher.VFX;
using SR2MP.Components.Actor;
using SR2MP.Packets.Actor;

namespace SR2MP.Shared.Managers;

internal sealed partial class NetworkActorManager
{
    public void RegisterSpawnOverNetwork(GameObject actor)
    {
        if (!actor) return;
        if (actor.GetComponent<NetworkActor>() != null) return;

        // Same rule as OnActorSpawn: a joiner without the host's world would announce an id that
        // belongs to another actor on the host.
        if (!CanSendActorChanges) return;

        var identifiableActor = actor.GetComponent<IdentifiableActor>();
        if (!identifiableActor) return;

        var model = identifiableActor._model;
        if (model == null) return;
        if (NetworkDroneManager.IsDroneModel(model)) return;

        var networkActor = actor.AddComponent<NetworkActor>();
        networkActor.LocallyOwned = true;
        networkActor.CurrentOwnerId = LocalID;

        Actors[model.actorId.Value] = model;

        var packet = new ActorSpawnPacket
        {
            ActorId = identifiableActor.GetActorId(),
            ActorType = GetPersistentID(actor.GetComponent<Identifiable>().identType),
            SceneGroup = (byte)NetworkSceneManager.GetPersistentID(model.sceneGroup),
            Position = actor.transform.position,
            Rotation = actor.transform.rotation,
            SpawnType = (byte)ActorSpawnType.Actor,
            OwnerId = LocalID
        };

        var slimeModel = model.TryCast<SlimeModel>();
        if (slimeModel != null)
        {
            packet.SpawnType = (byte)ActorSpawnType.Slime;
            packet.Emotions = slimeModel.Emotions;
            packet.Sleeping = slimeModel.isSleeping;
            packet.FirstAppearance = slimeModel.firstAppearanceSaveSet;
            packet.SecondAppearance = slimeModel.secondAppearanceSaveSet;
            packet.Radiancy = (byte)RadiancyOf(slimeModel);
        }

        Main.SendToAllOrServer(packet);
    }
    
    internal void SendActorTypeRegistry(IPEndPoint clientEndPoint)
    {
        if (!Main.Server.IsRunning) return;

        var packet = new ActorTypeRegistryPacket
        {
            Registry = new Dictionary<int, string>(ActorTypes.Count)
        };

        foreach (var (persistentId, type) in ActorTypes)
        {
            if (type == null) continue;
            packet.Registry[persistentId] = type.ReferenceId;
        }

        Main.Server.SendToClient(packet, clientEndPoint);
    }
    
    /// <summary>
    /// Which of a slime type's radiant looks the model says it has: the game keeps that as the
    /// radiant base type (the slime itself, or for a largo the one of its two parts that glows),
    /// and that is what goes into the save.
    /// </summary>
    internal static ActorAppearanceType RadiancyOf(SlimeModel? slime)
    {
        if (slime == null) return ActorAppearanceType.Default;

        var radiantBase = slime.RadiantBaseType;
        if (!radiantBase) return ActorAppearanceType.Default;

        var def = slime.ident ? slime.ident.TryCast<SlimeDefinition>() : null;
        if (!def || !def!.IsLargo) return ActorAppearanceType.BaseRadiant;

        var parts = def.BaseSlimes;
        if (parts != null && parts.Length > 1 && parts[1] == radiantBase)
            return ActorAppearanceType.LargoRadiant1;

        return ActorAppearanceType.LargoRadiant0;
    }

    /// <summary>
    /// Puts the radiant flag on the model itself, so the game saves it. Works whether or not the
    /// slime's object exists here; a look only put on the object (or only remembered by this mod)
    /// is gone after the world is loaded again.
    /// </summary>
    internal static bool MarkModelRadiant(SlimeModel? slime, ActorAppearanceType radiancy)
    {
        if (slime == null || radiancy == ActorAppearanceType.Default) return false;

        var def = slime.ident ? slime.ident.TryCast<SlimeDefinition>() : null;
        if (!def) return false;

        SlimeDefinition? radiantBase = def;
        if (def!.IsLargo)
        {
            var parts = def.BaseSlimes;
            var index = radiancy == ActorAppearanceType.LargoRadiant1 ? 1 : 0;
            radiantBase = parts != null && parts.Length > index ? parts[index] : null;
        }

        if (!radiantBase) return false;

        if (slime.RadiantBaseType != radiantBase)
            slime.RadiantBaseType = radiantBase;

        return true;
    }

    internal static bool ApplyRadiancy(SlimeModel slime, ActorAppearanceType radiancy = ActorAppearanceType.Default)
    {
        if (slime == null) return false;

        if (radiancy == ActorAppearanceType.Default)
            radiancy = RadiancyOf(slime);
        else
            MarkModelRadiant(slime, radiancy);

        var gameObj = slime.GetGameObject();
        if (!gameObj) return false;

        var applicator = gameObj.GetComponent<SlimeAppearanceApplicator>();
        if (!applicator) return false;

        var def = gameObj.GetComponent<Identifiable>().identType.TryCast<SlimeDefinition>();
        if (!def) return false;

        var newAppearance = radiancy switch
        {
            ActorAppearanceType.BaseRadiant => def!.RadiantBase,
            ActorAppearanceType.LargoRadiant0 => def!.RadiantLargo0,
            ActorAppearanceType.LargoRadiant1 => def!.RadiantLargo1,
            _ => null
        };
        
        if (!newAppearance) return false;
        
        var slimeRadiant = gameObj.GetComponent<SlimeRadiant>();
        if (slimeRadiant)
        {
            slimeRadiant.SetRadiant();
            // SetRadiant picks a base for itself; for a largo that may be the other part.
            MarkModelRadiant(slime, radiancy);
            slimeRadiant.SetRadiantAppearance();
        }
        else
        {
            MarkModelRadiant(slime, radiancy);
        }
        
        slime.GetAmmoMetadata().Radiant = true;
        applicator.Appearance = newAppearance;
        applicator.ApplyAppearance();
        applicator.HandleChosenAppearanceChanged(def, newAppearance);
        
        return true;
    }
    
    private static IEnumerator EnsureSlimeAppearance(SlimeModel slime)
    {
        yield return new WaitFrames(2);

        if (slime == null) yield break;

        var gameObj = slime.GetGameObject();
        if (!gameObj) yield break;

        var applicator = gameObj.GetComponent<SlimeAppearanceApplicator>();
        if (!applicator || applicator.Appearance) yield break;

        if (slime.IsRadiant && ApplyRadiancy(slime)) yield break;

        var def = gameObj.GetComponent<Identifiable>()?.identType.TryCast<SlimeDefinition>();
        if (!def) yield break;

        var appearance = def!.IsLargo
            ? def.GetLargoAppearance(slime.firstAppearanceSaveSet, slime.secondAppearanceSaveSet)
            : def.GetAppearanceForSet(slime.firstAppearanceSaveSet);

        if (!appearance)
            appearance = SceneContext.Instance?.SlimeAppearanceDirector?.GetChosenSlimeAppearance(def);

        if (!appearance)
            appearance = def.GetDefaultAppearance();

        if (!appearance) yield break;

        applicator.Appearance = appearance;
        applicator.ApplyAppearance();
    }

    internal static IEnumerator ApplySprinkleMaterial(GameObject gameObj, SprinkleMaterialType material)
    {
        yield return new WaitFrames(2);
        
        if (!gameObj) yield break;
        
        var sprinkle = gameObj.GetComponent<RandomMaterial>();
        if (!sprinkle) yield break;

        sprinkle.SetMaterial((int)material);
    }

    // Two players claiming the same actor at the same moment (both vacuuming it, say): each one's
    // claim reaches the other after they made their own, so each believes the other has it and
    // nobody moves it. Claims that cross inside this window are settled by player id instead.
    private const float ClaimConflictWindow = 0.5f;

    /// <summary>
    /// Applies an ownership change. Returns false if it was refused because we claimed the same
    /// actor at the same moment and win the tie (our claim is sent again, so everyone agrees).
    /// </summary>
    internal static bool ApplyOwnership(ActorTransferPacket packet)
    {
        var locallyOwned = packet.OwnerId == LocalID;

        if (!ActorManager.Actors.TryGetValue(packet.ActorId.Value, out var actor)
            || !actor.TryGetNetworkComponent(out var component))
        {
            // Not loaded here. Remember it for when it is.
            RememberOwner(packet.ActorId.Value, packet.OwnerId);
            return true;
        }

        if (!locallyOwned
            && component.LocallyOwned
            && CanSendActorChanges
            && UnityEngine.Time.time - component.LastLocalClaimTime < ClaimConflictWindow
            && string.CompareOrdinal(LocalID, packet.OwnerId) < 0)
        {
            Main.SendToAllOrServer(new ActorTransferPacket { ActorId = packet.ActorId, OwnerId = LocalID });
            SR2MP.Shared.Utils.OwnershipClaimStats.Count("claim conflict", packet.ActorId.Value);
            return false;
        }

        RememberOwner(packet.ActorId.Value, packet.OwnerId);
        component.CurrentOwnerId = packet.OwnerId;

        if (!locallyOwned)
        {
            component.NoteRemoteClaim();

            try
            {
                var player = SceneContext.Instance.Player;
                var gameObject = actor.GetGameObject();

                if (player && gameObject)
                {
                    var vacItem = player.GetComponent<PlayerItemController>()._vacuumItem;

                    if (vacItem && vacItem._held == gameObject)
                    {
                        vacItem.LockJoint.connectedBody = null;
                        vacItem._held = null;
                        vacItem.SetHeldRad(0f);
                        vacItem._vacMode = VacuumItem.VacMode.NONE;
                        gameObject.GetComponent<Vacuumable>().Release();
                    }
                }
            }
            catch (Exception exception)
            {
                SrLogger.LogDebug($"Failed to release actor from vacuum on ownership change: {exception.Message}");
            }
        }
        else if (!component.LocallyOwned)
        {
            component.LastLocalClaimTime = UnityEngine.Time.time;
        }

        component.LocallyOwned = locallyOwned;
        return true;
    }
    
    private static bool FreeActorIdForGadget(ActorId actorId, IdentifiableType incomingType)
    {
        try
        {
            if (GameState.TryGetIdentifiableModel(actorId, out var existing) && existing != null)
            {
                // Same gadget on the same id, not a collision.
                // Respawning would drop links, we don't want that
                if (existing.ident == incomingType || existing.ident?.IsPlayer == true)
                    return false;

                var gameObject = existing.GetGameObject();

                NetworkGadgetManager.RemoveTeleporterGadget(existing);
                NetworkGadgetManager.ForgetGadgetLink(actorId);

                HandlingPacket = true;
                if (gameObject)
                    Destroyer.DestroyAny(gameObject, "SR2MP.RemoveExistingGadgetModel");
                else
                    GameState.DestroyIdentifiableModel(existing);
                HandlingPacket = false;
            }
        }
        catch (Exception ex)
        {
            HandlingPacket = false;
            SrLogger.LogWarning($"Failed to free actor id {actorId.Value} for an incoming gadget: {ex.Message}");
        }

        RemoveExistingGadgetModel(actorId);
        return true;
    }

    internal static void RemoveExistingGadgetModel(ActorId actorId)
    {
        if (actorId.Value == 0) return;

        try
        {
            foreach (var gadget in GameState.AllGadgets().ToArray())
            {
                if (gadget == null || gadget.actorId.Value != actorId.Value)
                    continue;

                var gameObject = gadget.GetGameObject();

                NetworkGadgetManager.RemoveTeleporterGadget(gadget);
                NetworkGadgetManager.ForgetGadgetLink(gadget.actorId);

                HandlingPacket = true;
                if (gameObject)
                    Destroyer.DestroyGadget(gameObject, "SR2MP.RemoveExistingGadgetModel");
                else
                    GameState.DestroyGadgetModel(gadget);
                HandlingPacket = false;
                
                var mapDirector = SceneContext.Instance?.MapDirector;
                if (mapDirector != null)
                    mapDirector.DeregisterMarker(gadget);
            }
        }
        catch (Exception ex)
        {
            HandlingPacket = false;
            SrLogger.LogWarning($"Failed to remove existing gadget model for {actorId.Value}: {ex.Message}");
        }
    }
}