using HarmonyLib;
using UnityEngine;

namespace MuckVR.Patches
{
    /// <summary>
    /// Fixes crafting requirement icons (the ingredient icons shown on craftable items)
    /// from appearing giant on world-space canvases.
    /// </summary>
    [HarmonyPatch]
    public class CraftingUIPatches
    {
        /// <summary>
        /// After CraftingUI.UpdateCraftables() spawns requirement icons, fix their scale
        /// </summary>
        [HarmonyPatch(typeof(CraftingUI), nameof(CraftingUI.UpdateCraftables))]
        [HarmonyPostfix]
        public static void CraftingUI_UpdateCraftables(CraftingUI __instance)
        {
            if (!MuckVRPlugin.VREnabled.Value) return;

            // Find all requirement icons that were just spawned and fix their scale
            if (__instance.cellsParent == null) return;

            foreach (Transform cellTransform in __instance.cellsParent)
            {
                // Each cell has requirement icons as children
                // Look for the requirement container (second-to-last child based on the spawn code)
                if (cellTransform.childCount < 2) continue;

                Transform requirementContainer = cellTransform.GetChild(cellTransform.childCount - 2);
                if (requirementContainer == null) continue;

                // Fix scale for all requirement icons in this container
                foreach (Transform requirement in requirementContainer)
                {
                    RectTransform rect = requirement.GetComponent<RectTransform>();
                    if (rect != null)
                    {
                        // Force local scale to 1,1,1 to prevent world-space scale inheritance
                        rect.localScale = Vector3.one;
                    }
                }
            }
        }
    }
}
