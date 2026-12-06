using Il2CppMonomiPark.SlimeRancher.Player.CharacterController;
using Il2CppMonomiPark.SlimeRancher.Player.PlayerItems;
using Il2CppTMPro;
using JetBrains.Annotations;
using SR2MP.Client.Models;
using SR2MP.Components.FX;
using SR2MP.Components.Utils;
using SR2MP.Shared.Managers;
using Starlight.Storage;
using static SR2MP.Shared.Utils.Timers;

namespace SR2MP.Components.Player;

[InjectIntoIL]
internal partial class NetworkPlayer : MonoBehaviour
{
    private static readonly int HorizontalMovement = Animator.StringToHash("HorizontalMovement");
    private static readonly int ForwardMovement = Animator.StringToHash("ForwardMovement");
    private static readonly int Yaw = Animator.StringToHash("Yaw");
    private static readonly int AirborneState = Animator.StringToHash("AirborneState");
    private static readonly int Moving = Animator.StringToHash("Moving");
    private static readonly int HorizontalSpeed = Animator.StringToHash("HorizontalSpeed");
    private static readonly int ForwardSpeed = Animator.StringToHash("ForwardSpeed");
    private static readonly int Sprinting = Animator.StringToHash("Sprinting");

    // private MeshRenderer[] renderers;
    private Collider collider;

    // Every collider of every other player's avatar, by native pointer. The local character
    // controller ignores these (Patches/Player/IgnoreRemoteAvatarCollisions.cs).
    internal static readonly HashSet<IntPtr> RemoteAvatarColliders = new();
    private Collider[]? avatarColliders;

    // An avatar only stays solid (for slimes and items) while that player still sends updates and
    // is not in another scene group; a frozen avatar left behind a loading screen pushes nothing.
    private const long SolidWhileUpdatedWithinMs = 2000;

    public int previousScene;
    
    public Vector3 previousPosition;
    public Vector3 nextPosition;

    public Vector2 previousRotation;
    public Vector2 nextRotation;

    private float interpolationStart;
    private float interpolationEnd;

    public TextMeshPro UsernamePanel;

    private float transformTimer = PlayerTimer;

    private Animator animator;
    private bool hasAnimationController;

    private RemotePlayer? model;

    public Transform camera;

    public string ID { get; internal set; }

    public bool IsLocal { get; internal set; }

    private static TMP_FontAsset GetFont(string fontName) =>
        Resources.FindObjectsOfTypeAll<TMP_FontAsset>().FirstOrDefault(x => x.name == fontName)!;

    private TMP_FontAsset usernameFont;
    
    public void SetUsername(string username)
    {
        username = username.Trim();

        UsernamePanel = transform.GetChild(1).GetComponent<TextMeshPro>();
        UsernamePanel.text = username;
        UsernamePanel.alignment = TextAlignmentOptions.Center;
        UsernamePanel.fontSize = 3;
        UsernamePanel.font = GetFont("Runsell Type - HemispheresCaps2 (Latin)");
        usernameFont = UsernamePanel.font;

        if (!UsernamePanel.GetComponent<TransformLookAtCamera>())
        {
            UsernamePanel.gameObject.AddComponent<TransformLookAtCamera>().TargetTransform =
                UsernamePanel.transform;
        }
        
        var nameLabel = GetCompassLabel(0);
        if (nameLabel != null)
        {
            FitCompassNameLabel(nameLabel);
            nameLabel.SetText(username);
        }
    }

    [UsedImplicitly]
    public void Awake()
    {
        PlayerManager.OnPlayerGadgetUpdated += OnGadgetUpdate;
        if (transform.GetComponents<NetworkPlayer>().Length > 1)
        {
            Destroy(this);
            return;
        }

        animator = GetComponentInChildren<Animator>();

        if (animator == null)
            SrLogger.LogWarning("NetworkPlayer has no Animator component!");
        
        AwakeGadgetMode();
    }

    public void Start()
    {
        if (IsLocal)
        {
            camera = GetComponent<SRCharacterController>()._cameraController.transform;
            localVacuumItem = GetComponent<PlayerItemController>()._vacuumItem;
            localVacuumItem.AddComponent<NetworkPlayerSound>();

            // A new local player (just connected, or after a scene reload): tell the others the
            // vac palette again.
            PlayerCosmeticsManager.ResetLocal();
        }
        else
        {
            PlayerMarkerTransforms[ID] = new();

            if (!GetComponent<NetworkVacTrail>())
                gameObject.AddComponent<NetworkVacTrail>();

            if (ActiveMapUI != null)
                CreateMapMarker(ActiveMapUI);
        }

        UsernamePanel = transform.GetChild(1).GetComponent<TextMeshPro>();

        SetupRenderersAndCollision();
    }

    public void OnDestroy()
    {
        // if (IsLocal)
        // {
        //     var modelRenderers = GetComponentsInChildren<MeshRenderer>();
        //     var cameraRenderers = camera.GetComponentsInChildren<MeshRenderer>();
        //     var allRenderers = new MeshRenderer[modelRenderers.Length + cameraRenderers.Length];

        //     modelRenderers.CopyTo(allRenderers, 0);
        //     cameraRenderers.CopyTo(allRenderers, modelRenderers.Length);

        //     renderers = allRenderers;
        // }
        // else
        // {
        //     renderers = GetComponentsInChildren<MeshRenderer>();
        // }
        
        if (IsLocal) return;

        UnregisterAvatarColliders();
        DestroyVacFX();

        CleanupGadgetPreview();

        DestroyMapMarker();

        if (PlayerMarkerTransforms.TryGetValue(ID, out var marker))
        {
            if (marker.mainMarker != null)
                Destroy(marker.mainMarker.gameObject);

            PlayerMarkerTransforms.Remove(ID);
        }
    }

    private void SetupRenderersAndCollision()
    {
        collider = GetComponentInChildren<Collider>();

        if (IsLocal)
            return;

        avatarColliders = GetComponentsInChildren<Collider>(true);
        foreach (var avatarCollider in avatarColliders)
        {
            if (avatarCollider)
                RemoteAvatarColliders.Add(avatarCollider.Pointer);
        }
    }

    private void UnregisterAvatarColliders()
    {
        if (avatarColliders == null)
            return;

        foreach (var avatarCollider in avatarColliders)
        {
            if (avatarCollider is not null)
                RemoteAvatarColliders.Remove(avatarCollider.Pointer);
        }

        avatarColliders = null;
    }

    public void Update()
    {
        if (model == null)
        {
            model = PlayerManager.GetPlayer(ID) ?? PlayerManager.AddPlayer(ID);

            if (!UsernamePanel)
                return;

            UsernamePanel.gameObject.AddComponent<TransformLookAtCamera>().TargetTransform =
                UsernamePanel.transform;

            SetupMarker();
            SetUsername(model.Username);

            return;
        }

        transformTimer -= UnityEngine.Time.unscaledDeltaTime;

        if (IsLocal)
            PlayerInventoryManager.Tick();

        if (!IsLocal)
        {
            var timer = Mathf.InverseLerp(interpolationStart, interpolationEnd, UnityEngine.Time.unscaledTime);

            var networkPosition = Vector3.LerpUnclamped(previousPosition, nextPosition, timer);
            var networkLookY = Mathf.LerpAngle(previousRotation.y, nextRotation.y, timer);
            var networkYaw = Mathf.LerpAngle(previousRotation.x, nextRotation.x, timer);

            if (Vector3.SqrMagnitude(transform.position - networkPosition) > 9f)
            {
                transform.position = networkPosition;
                transform.eulerAngles = new Vector3(0, networkYaw, 0);
                ReceivedLookY = networkLookY;
            }
            else
            {
                var blendSpeed = UnityEngine.Time.unscaledDeltaTime * 15f;

                transform.position = Vector3.Lerp(transform.position, networkPosition, blendSpeed);

                ReceivedLookY = Mathf.LerpAngle(ReceivedLookY, networkLookY, blendSpeed);

                var targetRot = Quaternion.Euler(0, networkYaw, 0);
                transform.rotation = Quaternion.Slerp(transform.rotation, targetRot, blendSpeed);
            }
        }

        ReloadMeshTransform();

        if (!IsLocal)
            UpdateCosmetics();

        UpdateGadgetMode();
        UpdateForceField();

        UpdateMarker();
        
        if (transformTimer >= 0f)
            return;

        transformTimer = PlayerTimer;

        if (IsLocal)
        {
            PlayerCosmeticsManager.PollLocal();

            RemotePlayerManager.SendPlayerUpdate(
                position: transform.position,
                rotation: transform.eulerAngles.y,
                horizontalMovement: animator.GetFloat(HorizontalMovement),
                forwardMovement: animator.GetFloat(ForwardMovement),
                yaw: animator.GetFloat(Yaw),
                airborneState: animator.GetInteger(AirborneState),
                moving: animator.GetBool(Moving),
                horizontalSpeed: animator.GetFloat(HorizontalSpeed),
                forwardSpeed: animator.GetFloat(ForwardSpeed),
                sprinting: animator.GetBool(Sprinting),
                lookY: camera.eulerAngles.x,
                sceneGroup: NetworkSceneManager.GetPersistentID(SystemContext.Instance.SceneLoader._currentSceneGroup),
                vacMode: GetLocalVacMode()
            );
        }
        else
        {
            if (!hasAnimationController)
            {
                var playerAnimatorController = sceneContext.player?.GetComponent<Animator>().runtimeAnimatorController;

                if (animator.runtimeAnimatorController != null)
                {
                    CaptureHeldArmPose();
                    hasAnimationController = true;
                    animator.runtimeAnimatorController =
                        Instantiate(playerAnimatorController);
                    animator.avatar = sceneContext.player?.GetComponent<Animator>().avatar;
                    SetupAnimations();
                }
            }

            previousPosition = nextPosition;
            nextPosition = model.Position;

            previousRotation = new Vector2(transform.eulerAngles.y, model.LastLookY);
            nextRotation = new Vector2(model.Rotation, model.LookY);

            interpolationStart = UnityEngine.Time.unscaledTime;
            interpolationEnd = UnityEngine.Time.unscaledTime + PlayerTimer;

            animator.SetFloat(HorizontalMovement, model.HorizontalMovement);
            animator.SetFloat(ForwardMovement, model.ForwardMovement);
            animator.SetFloat(Yaw, model.Yaw);
            animator.SetInteger(AirborneState, model.AirborneState);
            animator.SetBool(Moving, model.Moving);
            animator.SetFloat(HorizontalSpeed, model.HorizontalSpeed);
            animator.SetFloat(ForwardSpeed, model.ForwardSpeed);
            animator.SetBool(Sprinting, model.Sprinting);
        }
    }

    private void ReloadMeshTransform()
    {
        // foreach (var renderer in renderers)
        // {
        //     // This is for the getter to refresh the render position stuff qwq
        //     var bounds = renderer.bounds;
        //     var localBounds = renderer.localBounds;
        // }

        if (IsLocal)
            return;

        if (collider)
        {
            // Turned off and on again so the collider follows the moved avatar.
            collider.enabled = false;
            collider.enabled = IsLiveAvatar() && !OverlapsLocalPlayer();
        }

        UpdateAvatarVisibility();
    }

    [UsedImplicitly]
    public void LateUpdate()
    {
        AnimateArmY();
        UpdateVacFX();
    }

    private byte GetLocalVacMode()
    {
        try
        {
            return localVacuumItem ? (byte)localVacuumItem!._vacMode : (byte)0;
        }
        catch
        {
            return 0;
        }
    }
    
    // Still sending updates (not frozen behind a loading screen) and not known to be in another
    // scene group. A scene group that cannot be mapped to an id counts as this one, as before.
    private bool IsLiveAvatar() =>
        model != null
        && Environment.TickCount64 - model.LastUpdateTicks < SolidWhileUpdatedWithinMs
        && !IsInOtherKnownSceneGroup();

    // Both ids known and different. An unknown id never hides or disables anything.
    private bool IsInOtherKnownSceneGroup()
    {
        if (model == null || model.LastUpdateTicks == 0)
            return false;

        var localSceneGroup = NetworkSceneManager.GetPersistentID(
            SystemContext.Instance.SceneLoader._currentSceneGroup);
        return localSceneGroup >= 0 && model.SceneGroup >= 0 && model.SceneGroup != localSceneGroup;
    }

    private bool overlappingLocalPlayer;

    // Standing on the same spot as the local player (same teleporter exit, same doorway). The
    // local controller already ignores this avatar, but a solid capsule inside the local player
    // still shoves slimes and items around both of you, so it stays off until you step apart.
    private bool OverlapsLocalPlayer()
    {
        var overlapping = false;
        try
        {
            var localPlayer = sceneContext.player;
            if (localPlayer)
            {
                var offset = transform.position - localPlayer!.transform.position;
                overlapping = new Vector2(offset.x, offset.z).sqrMagnitude < 1f && Mathf.Abs(offset.y) < 2f;
            }
        }
        catch
        {
            // keep the avatar solid as before
        }

        if (overlapping && !overlappingLocalPlayer)
            SrLogger.LogDebug($"Player {ID}'s avatar overlaps the local player; its collider is off until they step apart");

        overlappingLocalPlayer = overlapping;
        return overlapping;
    }

    private bool IsInLocalSceneGroup()
    {
        var localSceneGroup = NetworkSceneManager.GetPersistentID(
            SystemContext.Instance.SceneLoader._currentSceneGroup);
        return localSceneGroup >= 0 && (model?.SceneGroup ?? -1) == localSceneGroup;
    }
}