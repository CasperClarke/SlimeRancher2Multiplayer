using Il2CppMonomiPark.SlimeRancher.Player.PlayerItems;
using JetBrains.Annotations;
using SR2MP.Components.Player;
using Starlight.Storage;

namespace SR2MP.Components.FX;

/// <summary>
/// Shows the vacpack suction effect on a remote player while they are vacuuming.
/// Driven by the remote player's vac audio (VacStart/VacRun cues), which is already synced,
/// so a lost "vac end" packet can never leave the effect stuck on while the sound is off.
/// </summary>
[InjectIntoIL]
internal sealed class NetworkVacTrail : MonoBehaviour
{
    // Rough eye height of the remote model (before the prefab's scale).
    private const float EyeHeight = 1.6f;

    private static GameObject? sourceFX;
    private static Vector3 offsetFromCamera = new(0.3f, -0.3f, 0.6f);
    private static Quaternion rotationFromCamera = Quaternion.identity;
    private static bool sourceFailed;

    private NetworkPlayer networkPlayer;
    private SECTR_PointSource audioSource;
    private GameObject? trail;
    private bool active;

    [UsedImplicitly]
    public void Start()
    {
        networkPlayer = GetComponent<NetworkPlayer>();
        audioSource = GetComponent<SECTR_PointSource>();
    }

    /// <summary>
    /// Finds the local vacpack's suction effect and how it sits relative to the camera,
    /// so the copy on remote players lines up with where they are looking.
    /// </summary>
    private static bool TryGetSourceFX()
    {
        if (sourceFX)
            return true;

        if (sourceFailed)
            return false;

        try
        {
            var player = SceneContext.Instance?.Player;
            if (!player)
                return false;

            var vacuum = player!.GetComponent<PlayerItemController>()?._vacuumItem;
            if (!vacuum || !vacuum!.VacFX)
                return false;

            sourceFX = vacuum.VacFX;

            var localPlayer = player.GetComponent<NetworkPlayer>();
            var camera = localPlayer ? localPlayer.camera : null;
            if (camera)
            {
                offsetFromCamera = camera!.InverseTransformPoint(sourceFX.transform.position);
                rotationFromCamera = Quaternion.Inverse(camera.rotation) * sourceFX.transform.rotation;
            }

            return true;
        }
        catch (Exception ex)
        {
            sourceFailed = true;
            SrLogger.LogWarning($"Vac trail FX unavailable: {ex.Message}");
            return false;
        }
    }

    private bool CreateTrail()
    {
        if (trail)
            return true;

        if (!TryGetSourceFX())
            return false;

        try
        {
            trail = Instantiate(sourceFX, transform);
            trail!.name = "RemoteVacFX";

            // Keep only the visuals: scripts on the original belong to the local vacpack.
            foreach (var behaviour in trail.GetComponentsInChildren<MonoBehaviour>(true))
                Destroy(behaviour);

            foreach (var audio in trail.GetComponentsInChildren<AudioSource>(true))
                Destroy(audio);

            // The first person vacpack can live on its own layer; render it like the remote model.
            var modelRenderer = GetComponentInChildren<Renderer>();
            var layer = modelRenderer ? modelRenderer.gameObject.layer : 0;
            foreach (var child in trail.GetComponentsInChildren<Transform>(true))
                child.gameObject.layer = layer;

            trail.SetActive(false);
            return true;
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Failed to create remote vac trail: {ex.Message}");
            sourceFailed = true;
            return false;
        }
    }

    private bool IsVacuuming()
    {
        if (!audioSource || !audioSource.IsPlaying)
            return false;

        var cue = audioSource.Cue;
        if (!cue)
            return false;

        var cues = FXManager.PlayerAudioCueMap;
        if (cues == null)
            return false;

        return (cues.TryGetValue(PlayerFXType.VacRunning, out var run) && cue == run)
            || (cues.TryGetValue(PlayerFXType.VacRunningStart, out var start) && cue == start);
    }

    [UsedImplicitly]
    public void LateUpdate()
    {
        try
        {
            var shouldBeActive = IsVacuuming();

            if (shouldBeActive && !trail && !CreateTrail())
                return;

            if (!trail)
                return;

            if (shouldBeActive != active)
            {
                active = shouldBeActive;
                trail!.SetActive(active);
            }

            if (!active || !networkPlayer)
                return;

            var aim = Quaternion.Euler(networkPlayer.ReceivedLookY, transform.eulerAngles.y, 0f);
            var eye = transform.position + (Vector3.up * EyeHeight * transform.lossyScale.y);

            trail!.transform.SetPositionAndRotation(
                eye + (aim * Vector3.Scale(offsetFromCamera, transform.lossyScale)),
                aim * rotationFromCamera);
        }
        catch
        {
            // Purely cosmetic; never let it break the remote player.
            enabled = false;
        }
    }
}
