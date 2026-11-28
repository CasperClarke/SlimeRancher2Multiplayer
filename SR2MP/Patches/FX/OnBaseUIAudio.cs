using HarmonyLib;
using Il2CppMonomiPark.SlimeRancher.UI;
using SR2MP.Packets.FX;
using SR2MP.Shared.Managers;

namespace SR2MP.Patches.FX;

[HarmonyPatch(typeof(BaseUI), nameof(BaseUI.Play))]
internal static class OnPlayUIAudio
{
    // BaseUI.Play's code is shared with the gadget sound banks' PlayCue, so this also runs for
    // those; only real UI sounds are handled.
    [HarmonyPrefix]
    public static bool OnPlay(BaseUI __instance, SECTR_AudioCue cue)
    {
        if (!SceneContext.Instance)
            return true;
        if (!SR2MP.Shared.Utils.NativeType.Is<BaseUI>(__instance))
            return true;
        if (!FXManager.TryGetFXType(cue, out WorldFXType fxType))
            return true;

        SendPacket(fxType, SceneContext.Instance.player.transform.position);

        RemoteFXManager.PlayTransientAudio(FXManager.WorldAudioCueMap[fxType], SceneContext.Instance.player.transform.position, 1f);

        return false;
    }

    private static void SendPacket(WorldFXType fxType, Vector3 position)
    {
        var packet = new WorldFXPacket
        {
            FX = fxType,
            Position = position
        };

        Main.SendToAllOrServer(packet);
    }
}