using System.Collections;
using Il2CppInterop.Runtime.Attributes;
using Il2CppMonomiPark.SlimeRancher.DataModel;
using Il2CppMonomiPark.SlimeRancher.Player.CharacterController;
using Il2CppMonomiPark.SlimeRancher.Regions;
using Il2CppMonomiPark.SlimeRancher.Slime;
using JetBrains.Annotations;
using SR2MP.Packets.Actor;
using SR2MP.Shared.Managers;
using SR2MP.Shared.Utils;
using Starlight.Storage;
using Delegate = Il2CppSystem.Delegate;
using Type = Il2CppSystem.Type;

namespace SR2MP.Components.Actor;

[InjectIntoIL]
internal sealed partial class NetworkActor : MonoBehaviour
{
    public  RegionMember? RegionMember;
    private Identifiable identifiable;
    private ResourceCycle? cycle;
    private Rigidbody rigidbody;
    private SlimeEmotions emotions;
    private PlortModel? plortModel;

    public float SyncTimer = Timers.ActorTimer;
    public bool  ShouldUpdateResourceState;
    public bool  IsValid = true;
    public bool  IsDestroyed;
    public byte  AttemptedGetIdentifiable;
    public bool  CachedLocallyOwned;

    public string CurrentOwnerId = string.Empty;

    private float lastOwnerHeardTime;
    private float ownerSilenceThreshold;
    private const float OwnerSilenceMin = 5f;
    private const float OwnerSilenceMax = 11f;

    internal bool OwnerRecentlyHeard => UnityEngine.Time.time - lastOwnerHeardTime < ownerSilenceThreshold;

    /// <summary>
    /// True if another player who is still in the game owns this actor and has sent updates for it recently.
    /// </summary>
    internal bool IsActivelyOwnedByOtherPlayer =>
        !LocallyOwned
        && !string.IsNullOrEmpty(CurrentOwnerId)
        && CurrentOwnerId != LocalID
        && PlayerManager.CheckPlayerExists(CurrentOwnerId)
        && OwnerRecentlyHeard;

    /// <summary>
    /// Time another player last claimed this actor (vacuumed or is holding it).
    /// </summary>
    internal float LastRemoteClaimTime = -1000f;

    // How long we leave an actor alone after another player claimed it. Random per claim: with a
    // fixed time, two players vacuuming the same item kept grabbing it back at the same instant.
    private float remoteClaimLockout = 2f;

    internal bool RecentlyClaimedByOtherPlayer => UnityEngine.Time.time - LastRemoteClaimTime < remoteClaimLockout;

    internal void NoteRemoteClaim()
    {
        LastRemoteClaimTime = UnityEngine.Time.time;

        // Their claim is word from the new owner. Without this, an actor whose owner sends no position
        // updates (it is not running on their side) counted as silent at once, and was taken back
        // on the next pass.
        if (ownerSilenceThreshold <= 0f)
            ResetOwnerValidityTime();
        else
            UpdateOwnerValidity();
        remoteClaimLockout = UnityEngine.Random.Range(1.5f, 3f);
    }

    /// <summary>
    /// Time this game last claimed the actor itself (vac, a slime starting to eat it, waking up nearby).
    /// </summary>
    internal float LastLocalClaimTime = -1000f;

    /// <summary>
    /// Makes sure the owner is known and the "owner still there" timer is running. Start() does
    /// this too, but ownership is decided right after an actor is created, before Start() has run.
    /// </summary>
    internal void EnsureOwnerInfo()
    {
        if (ownerSilenceThreshold <= 0f)
            ResetOwnerValidityTime();

        if (LocallyOwned || !string.IsNullOrEmpty(CurrentOwnerId))
            return;

        var id = ActorId.Value;
        if (id != 0 && NetworkActorManager.KnownOwners.TryGetValue(id, out var owner))
            CurrentOwnerId = owner;
    }

    private void UpdateOwnerValidity() => lastOwnerHeardTime = UnityEngine.Time.time;

    private void ResetOwnerValidityTime()
    {
        lastOwnerHeardTime = UnityEngine.Time.time;
        ownerSilenceThreshold = UnityEngine.Random.Range(OwnerSilenceMin, OwnerSilenceMax);
    }

    private bool? CycleReleasing => cycle?._preparingToRelease;
    private bool? cachedCycleReleasing;

    private Vector3 savedVelocity;

    internal bool isSlime;
    internal bool isResource;
    internal bool isPlort;

    public ActorId ActorId
    {
        get
        {
            if (IsDestroyed)
            {
                IsValid = false;
                return new ActorId(0);
            }

            if (identifiable != null)
                return GetActorIdSafe();

            if (AttemptedGetIdentifiable >= 10)
            {
                SrLogger.LogWarning("Failed to get Identifiable after 10 attempts");
                IsValid = false;
                return new ActorId(0);
            }

            try
            {
                identifiable = GetComponent<Identifiable>();
                AttemptedGetIdentifiable++;
            }
            catch (Exception ex)
            {
                SrLogger.LogWarning($"Failed to get Identifiable component: {ex.Message}");
                AttemptedGetIdentifiable++;
                IsValid = false;
                return new ActorId(0);
            }

            return identifiable ? GetActorIdSafe() : new ActorId(0);
        }
    }

    private ActorId GetActorIdSafe()
    {
        try
        {
            return identifiable.GetActorId();
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Failed to get ActorId: {ex.Message}");
            IsValid = false;
            return new ActorId(0);
        }
    }

    public bool LocallyOwned { get; set; }

    private void InitializeComponents()
    {
        emotions     = GetComponent<SlimeEmotions>();
        rigidbody    = GetComponent<Rigidbody>();
        identifiable = GetComponent<Identifiable>();
        cycle        = GetComponent<ResourceCycle>();
        RegionMember = GetComponent<RegionMember>();

        InitializeLabyrinthComponents();
    }
    
    public void Start()
    {
        try
        {
            if (GetComponent<Gadget>() || GetComponent<SRCharacterController>())
            {
                Destroy(this);
                return;
            }

            InitializeComponents();

            CachedLocallyOwned = LocallyOwned;
            ResetOwnerValidityTime();
            EnsureOwnerInfo();

            GetActorType();

            SetRigidbodyState(LocallyOwned);
            ApplyLabyrinthSimulationGate();

            if (RegionMember != null)
                SetupHibernationEvent();
        }
        catch (Exception ex)
        {
            SrLogger.LogError($"NetworkActor.Start error: {ex}");
            IsValid = false;
        }
    }

    private void GetActorType()
    {
        if (ActorId.Value == 0 || !GameState.identifiables.TryGetValue(ActorId, out var identModel))
            return;

        isSlime    = identModel.TryCast<SlimeModel>()   != null;
        isResource = identModel.TryCast<ProduceModel>() != null;
        isPlort    = identModel.TryCast<PlortModel>()   != null;
    }

    private void SetupHibernationEvent()
    {
        try
        {
            var delegateType = Type.GetType("MonomiPark.SlimeRancher.Regions.RegionMember")
                ?.GetEvent("BeforeHibernationChanged")
                ?.EventHandlerType;

            if (delegateType == null)
                return;

            var hibernationDelegate = Delegate.CreateDelegate(
                delegateType,
                Cast<Il2CppSystem.Object>(),
                nameof(HibernationChanged),
                true);

            RegionMember?.add_BeforeHibernationChanged(hibernationDelegate.Cast<RegionMember.OnHibernationChange>());
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Failed to add hibernation event: {ex.Message}");
        }
    }

    [HideFromIl2Cpp]
    private IEnumerator WaitOneFrameOnHibernationChange(bool hibernating)
    {
        yield return null;

        if (!IsValid || IsDestroyed)
            yield break;

        try
        {
            var actorId = ActorId;

            if (actorId.Value == 0 || !NetworkActorManager.CanSendActorChanges)
                yield break;

            // When an actor wakes up near us (it came into our loaded area), only take it over if nobody
            // else is actively simulating it. Taking it from a player who is carrying it pulled it
            // out of their vac, and left it frozen for everyone else.
            EnsureOwnerInfo();

            if (!hibernating && IsActivelyOwnedByOtherPlayer)
            {
                LocallyOwned = false;
                yield break;
            }

            // A tangle bud hanging on another player's stalk: here it has no stalk to hang from and
            // would fall. Only picking it (vac) takes it over.
            if (!hibernating && NetworkTangleManager.IsHangingBud(actorId.Value))
            {
                LocallyOwned = false;
                yield break;
            }

            LocallyOwned = !hibernating;

            if (hibernating)
            {
                Main.SendToAllOrServer(new ActorUnloadPacket
                {
                    ActorId  = actorId,
                    SenderId = LocalID
                });
            }
            else
            {
                CurrentOwnerId = LocalID;
                LastLocalClaimTime = UnityEngine.Time.time;
                NetworkActorManager.RememberOwner(actorId.Value, LocalID);

                Main.SendToAllOrServer(new ActorTransferPacket
                {
                    ActorId = actorId,
                    OwnerId = LocalID
                });
                OwnershipClaimStats.Count("woke up here", actorId.Value);
            }
        }
        catch (Exception ex)
        {
            SrLogger.LogError($"WaitOneFrameOnHibernationChange error: {ex}");
            IsValid = false;
        }
    }

    public void HibernationChanged(bool value)
    {
        if (!IsValid || IsDestroyed)
            return;

        try
        {
            ContextShortcuts.StartCoroutine(WaitOneFrameOnHibernationChange(value));
        }
        catch (Exception ex)
        {
            SrLogger.LogError($"HibernationChanged error: {ex}");
        }
    }

    public void Update()
    {
        if (IsDestroyed)
            return;

        if (!IsValid)
        {
            IsDestroyed = true;
            Destroy(this);
            return;
        }

        try
        {
            UpdateResourceState();
            HandleOwnershipChange();
            HandleCycleReleasing();

            UpdateInterpolation();

            SyncTimer -= UnityEngine.Time.unscaledDeltaTime;

            if (SyncTimer >= 0)
                return;

            SyncTimer = Timers.ActorTimer;

            if (LocallyOwned && NetworkActorManager.CanSendActorChanges)
            {
                SendStateUpdate();
                SendWorldUpdate();
            }
        }
        catch (Exception ex)
        {
            SrLogger.LogError($"NetworkActor.Update error: {ex}");
            IsValid = false;
        }
    }

    private void HandleOwnershipChange()
    {
        if (CachedLocallyOwned != LocallyOwned)
        {
            SetRigidbodyState(LocallyOwned);
            ApplyLabyrinthSimulationGate();

            if (LocallyOwned && rigidbody && !rigidbody.isKinematic)
                rigidbody.velocity = savedVelocity;

            if (LocallyOwned)
                RestoreStateOnOwnership();
            else
                ResetOwnerValidityTime();
        }

        CachedLocallyOwned = LocallyOwned;
    }

    private void SetRigidbodyState(bool locallyOwned)
    {
        if (rigidbody == null || IsDestroyed)
            return;

        try
        {
            rigidbody.constraints = locallyOwned
                ? RigidbodyConstraints.None
                : RigidbodyConstraints.FreezeAll;
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"SetRigidbodyState error: {ex.Message}");
        }
    }

    /// <summary>Set when the object goes away but the actor lives on (a ringtail statue keeping its slime).</summary>
    internal bool SuppressDestroyPacket;

    [UsedImplicitly]
    public void OnDestroy()
    {
        IsDestroyed = true;
        IsValid     = false;

        ResetLabyrinthToVanilla();

        if (LocallyOwned && !SuppressDestroyPacket && NetworkActorManager.CanSendActorChanges)
        {
            if (SystemContext.Instance != null && SystemContext.Instance.SceneLoader != null && SystemContext.Instance.SceneLoader.IsSceneLoadInProgress)
                return;

            try
            {
                if (ActorId.Value != 0)
                {
                    ActorManager.Actors.Remove(ActorId.Value);

                    if (Main.Server.IsRunning || Main.Client.IsConnected)
                    {
                        var packet = new ActorDestroyPacket { ActorId = ActorId };
                        Main.SendToAllOrServer(packet);
                    }
                }
            }
            catch
            {
                // ignored
            }
        }
    }
}