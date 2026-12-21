using HarmonyLib;
using UnityEngine;

namespace MuckVR.Patches
{
    /// <summary>
    /// Keeps cursor visible and unlocked in VR, and prevents hotbar from re-appearing.
    /// </summary>
    [HarmonyPatch]
    public static class CursorPatches
    {
        [HarmonyPatch(typeof(OtherInput), "ToggleInventory")]
        [HarmonyPostfix]
        public static void PreventCursorLockInVR(OtherInput __instance)
        {
            if (!MuckVRPlugin.VREnabled.Value) return;

            Cursor.visible = true;
            Cursor.lockState = CursorLockMode.None;

            if (__instance.hotbar != null && __instance.hotbar.activeSelf)
            {
                __instance.hotbar.SetActive(false);
            }
        }

        [HarmonyPatch(typeof(OtherInput), "Pause")]
        [HarmonyPostfix]
        public static void KeepCursorVisibleOnPause()
        {
            if (!MuckVRPlugin.VREnabled.Value) return;

            Cursor.visible = true;
            Cursor.lockState = CursorLockMode.None;
        }

        [HarmonyPatch(typeof(OtherInput), "Unpause")]
        [HarmonyPostfix]
        public static void KeepCursorVisibleOnUnpause()
        {
            if (!MuckVRPlugin.VREnabled.Value) return;

            Cursor.visible = true;
            Cursor.lockState = CursorLockMode.None;
        }
    }
}
