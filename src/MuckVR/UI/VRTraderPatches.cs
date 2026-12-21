using HarmonyLib;
using UnityEngine;

namespace MuckVR.Patches
{
    [HarmonyPatch]
    internal static class VRTraderPatches
    {
        internal static bool TryClose()
        {
            TraderUI trader = TraderUI.Instance;
            if (trader == null || trader.root == null || !trader.root.activeInHierarchy)
                return false;

            trader.Hide();
            return true;
        }

        [HarmonyPatch(typeof(TraderUI), nameof(TraderUI.Show))]
        [HarmonyPrefix]
        private static bool BeforeShow(TraderUI __instance)
        {
            if (MuckVRPlugin.VREnabled?.Value != true)
                return true;

            GameObject backdrop = InventoryBackdrop();
            if (__instance.root == null || backdrop == null || OtherInput.Instance == null)
                return false;
            if (!backdrop.activeInHierarchy)
                return true;

            // Stock Show toggles the inventory. Reuse it when it's already open.
            __instance.root.SetActive(true);
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            return false;
        }

        [HarmonyPatch(typeof(TraderUI), nameof(TraderUI.Hide))]
        [HarmonyPrefix]
        private static bool BeforeHide(TraderUI __instance)
        {
            if (MuckVRPlugin.VREnabled?.Value != true)
                return true;

            GameObject root = __instance.root;
            if (root == null || !root.activeInHierarchy)
                return false;

            GameObject backdrop = InventoryBackdrop();
            if (backdrop != null && backdrop.activeInHierarchy && OtherInput.Instance != null)
                return true; // Native close handles held items, crafting, and camera lock.

            root.SetActive(false);
            return false;
        }

        private static GameObject InventoryBackdrop()
        {
            InventoryUI inventory = InventoryUI.Instance;
            return inventory != null ? inventory.backDrop : null;
        }
    }
}
