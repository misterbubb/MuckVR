using HarmonyLib;

namespace MuckVR.Patches
{
    [HarmonyPatch(typeof(UseInventory), "FinishEating")]
    internal static class VREquippedFoodPatches
    {
        [HarmonyPrefix]
        private static bool Prefix(UseInventory __instance, out bool __state) =>
            VREquippedFood.BeforeFinish(__instance, out __state);

        [HarmonyPostfix]
        private static void Postfix(bool __state, bool __runOriginal)
        {
            if (__state && __runOriginal)
                VRInputManager.Instance?.TriggerHapticPulse(false, 800);
        }
    }
}
