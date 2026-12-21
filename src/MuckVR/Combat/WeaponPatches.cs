using HarmonyLib;
using UnityEngine;

namespace MuckVR.Patches
{
    [HarmonyPatch(typeof(UseInventory))]
    public class UseInventoryPatches
    {
        [HarmonyPatch("SetWeapon")]
        [HarmonyPostfix]
        public static void SetWeapon_Postfix(UseInventory __instance, InventoryItem item)
        {
            if (!MuckVRPlugin.VREnabled.Value || VRManager.Instance == null)
                return;

            // The VR body holds the item in its own hand now; the viewmodel gets hidden.
            // Falls back to the old controller attach only if the body isn't driving.
            VRWeaponController.HandleWeaponVisual(__instance, item);
        }

        // Disable weapon bobbing/sway animations in VR
        [HarmonyPatch("Update")]
        [HarmonyPrefix]
        public static bool Update_Prefix(UseInventory __instance)
        {
            if (!MuckVRPlugin.VREnabled.Value || VRManager.Instance == null)
                return true; // Run original

            // Skip the Update method in VR - we don't want weapon bobbing
            // Only the eating particle velocity update is in here, which we can handle separately if needed
            return false;
        }
    }
}
