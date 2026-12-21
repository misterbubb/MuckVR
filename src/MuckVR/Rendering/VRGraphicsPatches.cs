using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace MuckVR.Patches
{
    [HarmonyPatch]
    internal static class VRFramePacingPatches
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(CurrentSettings), nameof(CurrentSettings.UpdateVSync));
            yield return AccessTools.Method(typeof(CurrentSettings), nameof(CurrentSettings.UpdateMaxFps));
        }

        private static bool Prefix() => VRManager.Instance?.ManagesFramePacing != true;
    }

    [HarmonyPatch]
    internal static class VRWindowSettingsPatches
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(CurrentSettings), nameof(CurrentSettings.UpdateResolution));
            yield return AccessTools.Method(typeof(CurrentSettings), nameof(CurrentSettings.UpdateFullscreen));
            yield return AccessTools.Method(typeof(CurrentSettings), nameof(CurrentSettings.UpdateFullscreenMode));
        }

        private static void Postfix() => VRManager.Instance?.InvalidateEyeHandles();
    }

    [HarmonyPatch(typeof(PPController))]
    internal static class VRMotionBlurPatches
    {
        [HarmonyPatch(nameof(PPController.SetMotionBlur))]
        [HarmonyPrefix]
        private static void DisableDuringVR(ref bool b)
        {
            if (VRManager.Instance != null)
                b = false;
        }

        [HarmonyPatch("Awake")]
        [HarmonyPostfix]
        private static void OnProfileCreated(PPController __instance)
        {
            if (VRManager.Instance != null && PPController.Instance == __instance)
                __instance.SetMotionBlur(false);
        }
    }
}
