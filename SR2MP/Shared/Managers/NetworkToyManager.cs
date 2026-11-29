using Il2CppMonomiPark.SlimeRancher;
using Il2CppMonomiPark.SlimeRancher.DataModel;
using SR2MP.Components.Actor;
using SR2MP.Packets.Gadget;
using SR2MP.Patches.Slime;

namespace SR2MP.Shared.Managers;

/// <summary>
/// The slimeball goal and the seesaw, two toys that each game used to run on its own.
///
/// Slimeball goal: a ball counts on the game that simulates the ball, and the score is shared. A
/// player starting or stopping the minigame is shared. The game that started the minigame picks
/// where the hoop moves next and tells everyone; the other games' hoops wait for that.
///
/// Seesaw: one game runs its physics, the game whose player is on it, otherwise the host. That
/// game shares the tilt and launches the slimes (taking them over first, so the launch is what
/// everyone sees). The other games hold the plank still and turn it to the shared tilt.
/// </summary>
internal static class NetworkToyManager
{
    private static bool InMultiplayer => Main.Server.IsRunning || Main.Client.IsConnected;

    private static long? GadgetIdOf(Component component)
    {
        try
        {
            var gadget = component ? component.GetComponentInParent<Gadget>(true) : null;
            return gadget ? gadget!.GetActorId().Value : null;
        }
        catch
        {
            return null;
        }
    }

    private static T? FindInGadget<T>(long gadgetId) where T : Component
    {
        if (!GameState.identifiables.TryGetValue(new ActorId(gadgetId), out var identModel))
            return null;

        var model = identModel?.TryCast<GadgetModel>();
        var gameObject = model?.GetGameObject();
        return gameObject ? gameObject!.GetComponentInChildren<T>(true) : null;
    }

    #region Slimeball goal

    internal static void SendGoal(SlimeballGoalController goal, SlimeballGoalPacket packet)
    {
        if (!InMultiplayer)
            return;

        var gadget = goal._gadget;
        if (!gadget)
            return;

        packet.GadgetId = gadget.GetActorId().Value;
        Main.SendToAllOrServer(packet);
    }

    // Goals whose minigame this game started, by Unity instance id: this game moves their hoop.
    private static readonly Dictionary<int, bool> GoalDrivers = new();

    internal static void SetGoalDriver(SlimeballGoalController goal, bool local)
        => GoalDrivers[goal.GetInstanceID()] = local;

    /// <summary>The game that started the minigame picks where the hoop goes; the others follow it.</summary>
    internal static bool DrivesGoal(SlimeballGoalController goal)
        => !InMultiplayer || !GoalDrivers.TryGetValue(goal.GetInstanceID(), out var local) || local;

    internal static void SendGoalTarget(SlimeballGoalController goal)
    {
        if (!InMultiplayer || !DrivesGoal(goal))
            return;

        var target = goal._targetPosition;
        if (target)
            SendGoal(goal, new SlimeballGoalPacket { Event = SlimeballGoalEvent.Target, TargetPosition = target.position });
    }

    /// <summary>Applies another game's goal event. Sets HandlingPacket itself.</summary>
    internal static void ApplyGoal(SlimeballGoalPacket packet)
    {
        var goal = FindInGadget<SlimeballGoalController>(packet.GadgetId);
        if (!goal)
            return;

        var wasHandling = HandlingPacket;
        HandlingPacket = true;

        try
        {
            switch (packet.Event)
            {
                case SlimeballGoalEvent.Start:
                    if (!goal!._isActive)
                    {
                        SetGoalDriver(goal, false);
                        goal.OnInteract();
                    }
                    break;

                case SlimeballGoalEvent.End:
                    if (goal!._isActive)
                        goal.OnInteract();
                    break;

                case SlimeballGoalEvent.Score:
                    // Line the score up first, so both scoreboards show the scorer's total.
                    if (goal!._isActive)
                        goal._currentScore = Math.Max(0, packet.Total - packet.Points);
                    else
                        SetGoalDriver(goal, false);
                    goal.OnScore(packet.Contact, packet.Points);
                    break;

                case SlimeballGoalEvent.Target:
                    ApplyGoalTarget(goal!, packet.TargetPosition);
                    break;
            }
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Could not apply a slimeball goal event: {ex.Message}");
        }
        finally
        {
            HandlingPacket = wasHandling;
        }
    }

    private static void ApplyGoalTarget(SlimeballGoalController goal, Vector3 position)
    {
        // The hoop's spots are part of the toy, so the closest one is the one picked.
        Transform? best = goal._startPosition;
        var bestDistance = best ? (best!.position - position).sqrMagnitude : float.MaxValue;

        var spots = goal._goalPositions;
        if (spots != null)
        {
            foreach (var spot in spots)
            {
                if (!spot)
                    continue;

                var distance = (spot.position - position).sqrMagnitude;
                if (distance < bestDistance)
                {
                    best = spot;
                    bestDistance = distance;
                }
            }
        }

        if (!best || goal._targetPosition == best)
            return;

        // Move on from wherever the hoop was heading.
        if (goal._targetPosition)
            goal._previousPosition = goal._targetPosition;

        goal._targetPosition = best;
        goal._movementDelta = 0f;
        goal._currentRestTime = 0f;
    }

    #endregion

    #region Seesaw

    // How long another game's "my player is on it" lasts without hearing from it again.
    private const float RiderTimeout = 0.75f;
    private const float SendInterval = 1f / 15f;
    private const float HeartbeatInterval = 1f;
    private const float MinAngleChange = 0.5f;
    private const float FollowRate = 0.35f;

    private sealed class SeesawState
    {
        public long? GadgetId;
        public bool Following;
        public bool WasKinematic;
        public Quaternion? Target;
        public float OtherRiderUntil = float.NegativeInfinity;
        public Quaternion LastSent = Quaternion.identity;
        public bool LastSentRidden;
        public float LastSendTime = float.NegativeInfinity;
    }

    // By Unity instance id, which is never reused within a session.
    private static readonly Dictionary<int, SeesawState> Seesaws = new();
    private static readonly Dictionary<long, int> SeesawsByGadget = new();

    private static SeesawState StateOf(SeesawController seesaw)
    {
        var key = seesaw.GetInstanceID();
        if (!Seesaws.TryGetValue(key, out var state))
        {
            state = new SeesawState { GadgetId = GadgetIdOf(seesaw) };
            Seesaws[key] = state;
            if (state.GadgetId.HasValue)
                SeesawsByGadget[state.GadgetId.Value] = key;
        }

        return state;
    }

    private static bool Runs(SeesawController seesaw, SeesawState state)
    {
        var localRider = seesaw._playerMotor;
        var otherRider = UnityEngine.Time.time <= state.OtherRiderUntil;

        if (Main.Server.IsRunning)
            return localRider || !otherRider;

        return localRider && !otherRider;
    }

    /// <summary>FixedUpdate prefix: true when this game runs the seesaw.</summary>
    internal static bool SeesawFixedUpdate(SeesawController seesaw)
    {
        var body = seesaw._rigidbody;

        if (!InMultiplayer)
        {
            if (Seesaws.TryGetValue(seesaw.GetInstanceID(), out var old) && old.Following && body)
            {
                body.isKinematic = old.WasKinematic;
                old.Following = false;
            }

            return true;
        }

        var state = StateOf(seesaw);
        if (!state.GadgetId.HasValue || !body)
            return true;

        if (Runs(seesaw, state))
        {
            if (state.Following)
            {
                body.isKinematic = state.WasKinematic;
                state.Following = false;
            }

            return true;
        }

        if (!state.Following)
        {
            state.WasKinematic = body.isKinematic;
            body.isKinematic = true;
            state.Following = true;
        }

        if (state.Target.HasValue)
        {
            var parent = body.transform.parent;
            var target = parent ? parent.rotation * state.Target.Value : state.Target.Value;
            body.MoveRotation(Quaternion.Slerp(body.rotation, target, FollowRate));
        }

        return false;
    }

    /// <summary>FixedUpdate postfix on the game running it: shares the tilt.</summary>
    internal static void SendSeesaw(SeesawController seesaw)
    {
        if (!InMultiplayer || !Seesaws.TryGetValue(seesaw.GetInstanceID(), out var state) || state.Following)
            return;

        var body = seesaw._rigidbody;
        if (!state.GadgetId.HasValue || !body)
            return;

        var now = UnityEngine.Time.time;
        if (now - state.LastSendTime < SendInterval)
            return;

        var rotation = body.transform.localRotation;
        var ridden = (bool)seesaw._playerMotor;

        var changed = Quaternion.Angle(rotation, state.LastSent) >= MinAngleChange || ridden != state.LastSentRidden;
        if (!changed && now - state.LastSendTime < HeartbeatInterval)
            return;

        state.LastSent = rotation;
        state.LastSentRidden = ridden;
        state.LastSendTime = now;

        Main.SendToAllOrServer(new SeesawPacket
        {
            GadgetId = state.GadgetId.Value,
            LocalRotation = rotation,
            Ridden = ridden
        });
    }

    internal static void ApplySeesaw(SeesawPacket packet)
    {
        SeesawState? state = null;
        if (SeesawsByGadget.TryGetValue(packet.GadgetId, out var key))
            Seesaws.TryGetValue(key, out state);

        if (state == null)
        {
            var seesaw = FindInGadget<SeesawController>(packet.GadgetId);
            if (!seesaw)
                return;

            state = StateOf(seesaw!);
        }

        state.Target = packet.LocalRotation;
        if (packet.Ridden)
            state.OtherRiderUntil = UnityEngine.Time.time + RiderTimeout;
    }

    /// <summary>The game running the seesaw takes over a slime before launching it.</summary>
    internal static void ClaimLaunchedSlime(GameObject? slime)
    {
        if (!InMultiplayer || HandlingPacket || !slime)
            return;

        var networkActor = slime!.GetComponent<NetworkActor>();
        if (networkActor)
            OwnerGate.Claim(networkActor);
    }

    #endregion
}
