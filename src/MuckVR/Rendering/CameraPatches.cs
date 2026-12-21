using HarmonyLib;
using UnityEngine;

namespace MuckVR.Patches
{
    [HarmonyPatch(typeof(MoveCamera))]
    public class MoveCameraPatches
    {
        [HarmonyPatch("LateUpdate")]
        [HarmonyPrefix]
        public static bool LateUpdate_Prefix(MoveCamera __instance)
        {
            if (!MuckVRPlugin.VREnabled.Value || VRManager.Instance == null)
                return true;

            if (__instance.state == MoveCamera.CameraState.Player)
                return !VRCameraController.UpdateVRCamera(__instance);

            return true;
        }

        [HarmonyPatch("LateUpdate")]
        [HarmonyPostfix]
        private static void LateUpdate_Postfix(MoveCamera __instance)
        {
            if (__instance.state != MoveCamera.CameraState.Spectate)
                VRSpectatePatch.Reset();
            if (__instance.state == MoveCamera.CameraState.Player)
                VRSpectatePatch.LeaveObserverMode();
            else if (MuckVRPlugin.VREnabled.Value)
            {
                if (PlayerInput.Instance == null || !PlayerInput.Instance.isActiveAndEnabled || !PlayerInput.Instance.active)
                    VRSpectatePatch.UpdatePanels();
                VRCameraController.UpdateObserverCamera(__instance);
            }
        }

        /// <summary>
        /// Prevent FOV slider from affecting VR cameras.
        /// In VR, FOV is determined by the headset, not by user settings.
        /// Changing FOV in VR breaks projection matrices and causes visual artifacts.
        /// </summary>
        [HarmonyPatch("UpdateFov")]
        [HarmonyPrefix]
        public static bool UpdateFov_Prefix()
        {
            // Block FOV updates in VR mode
            if (MuckVRPlugin.VREnabled != null && MuckVRPlugin.VREnabled.Value)
                return false;

            return true;
        }
    }

    [HarmonyPatch(typeof(MenuCamera))]
    public class MenuCameraPatches
    {
        [HarmonyPatch("Update")]
        [HarmonyPostfix]
        public static void Update_Postfix(MenuCamera __instance)
        {
            if (!MuckVRPlugin.VREnabled.Value || VRManager.Instance == null)
                return;

            VRUIManager.Instance?.UpdateMenuView(__instance);
        }
    }

    [HarmonyPatch(typeof(MenuUI), "Start")]
    internal static class VRMenuBindingPatch
    {
        private static void Postfix(MenuUI __instance)
        {
            if (MuckVRPlugin.VREnabled.Value)
                VRUIManager.Instance?.Bind(__instance);
        }
    }

}
