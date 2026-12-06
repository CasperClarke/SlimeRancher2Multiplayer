namespace SR2MP.Components.Player;

internal partial class NetworkPlayer
{
    public float ReceivedLookY;

    private Transform rightShoulder;
    private Transform rightArmUpper;
    private Transform rightArmLower;
    private Transform rightHand;

    // The right arm as the game's own third-person Beatrix (the main menu's) holds the vac: each bone
    // from the shoulder down to the fingers with its local rotation. The in-game animations the avatar
    // runs on are the first-person player's, which do not hold the vac.
    private readonly List<(Transform Bone, Quaternion Rotation)> heldArmPose = new();

    /// <summary>
    /// Records how the main-menu animations pose the right arm, before the avatar's animator is switched
    /// to the player's in-game animations. Called while the original animator controller is still on.
    /// </summary>
    private void CaptureHeldArmPose()
    {
        heldArmPose.Clear();

        try
        {
            var controller = animator.runtimeAnimatorController;
            var clips = controller != null
                ? string.Join(", ", controller.animationClips.Select(c => c ? c.name : "null").Distinct())
                : "none";

            // Pose the skeleton from the main-menu controller now, whether or not it has run yet.
            animator.Update(0f);

            var shoulder = animator.GetBoneTransform(HumanBodyBones.RightShoulder);
            var upper = animator.GetBoneTransform(HumanBodyBones.RightUpperArm);
            if (!upper)
            {
                SrLogger.LogWarning($"Avatar {ID}: no right arm bone to take the held vac pose from.");
                return;
            }

            if (shoulder)
                heldArmPose.Add((shoulder!, shoulder!.localRotation));

            // The upper arm and everything below it: lower arm, hand, fingers.
            foreach (var bone in upper!.GetComponentsInChildren<Transform>(true))
                heldArmPose.Add((bone, bone.localRotation));

            var lower = animator.GetBoneTransform(HumanBodyBones.RightLowerArm);
            var hand = animator.GetBoneTransform(HumanBodyBones.RightHand);
            SrLogger.LogMessage($"Avatar {ID}: held vac pose taken from the main-menu animations ({controller?.name}: {clips}); "
                                + $"{heldArmPose.Count} bones, shoulder {Euler(shoulder)}, upper {Euler(upper)}, "
                                + $"lower {Euler(lower)}, hand {Euler(hand)}");
        }
        catch (Exception ex)
        {
            heldArmPose.Clear();
            SrLogger.LogWarning($"Avatar {ID}: could not take the held vac pose: {ex.Message}");
        }

        static string Euler(Transform? bone)
            => bone ? bone!.localEulerAngles.ToString("F0") : "none";
    }

    private void SetupAnimations()
    {
        rightArmUpper = animator.GetBoneTransform(HumanBodyBones.RightUpperArm);
        rightArmLower = animator.GetBoneTransform(HumanBodyBones.RightLowerArm);
        rightHand = animator.GetBoneTransform(HumanBodyBones.RightHand);
        rightShoulder = animator.GetBoneTransform(HumanBodyBones.RightShoulder);
    }

    // After the animator: the arm goes back to the held pose, then turns up or down with where the player
    // looks, around the avatar's own left-right axis so the vac stays pointing ahead.
    private void AnimateArmY()
    {
        if (IsLocal || !hasAnimationController || heldArmPose.Count == 0) return;

        foreach (var (bone, rotation) in heldArmPose)
        {
            if (bone)
                bone.localRotation = rotation;
        }

        if (rightArmUpper)
        {
            var pitch = Mathf.DeltaAngle(0f, ReceivedLookY);
            rightArmUpper.rotation = Quaternion.AngleAxis(pitch, transform.right) * rightArmUpper.rotation;
        }
    }
}
