using HarmonyLib;
using UnityEngine;
using MuckVR.Diagnostics;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;

namespace MuckVR.Patches
{
    /// <summary>
    /// Uses native equipment updates with the VR hotbar controls.
    /// </summary>
    [HarmonyPatch]
    public static class HotbarPatches
    {
        [HarmonyPatch(typeof(Hotbar), nameof(Hotbar.UpdateHotbar))]
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> ReadSelection(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var itemField = AccessTools.Field(typeof(InventoryCell), nameof(InventoryCell.currentItem));
            int[] reads = Enumerable.Range(0, code.Count)
                .Where(i => code[i].opcode == OpCodes.Ldfld && Equals(code[i].operand, itemField))
                .ToArray();
            if (reads.Length != 2 || reads.Any(i => i == 0 || code[i - 1].opcode != OpCodes.Ldelem_Ref))
            {
                VRDiag.Warn(DiagCat.UI, "[VR Hotbar] Cannot identify the native selected-cell reads for stowing.");
                return code;
            }

            var selection = AccessTools.Method(typeof(VRHotbarSlots), nameof(VRHotbarSlots.ReadEquippedItem));
            for (int i = reads.Length - 1; i >= 0; i--)
            {
                int index = reads[i];
                var read = code[index];
                read.opcode = OpCodes.Ldarg_0;
                read.operand = null;
                code.Insert(index + 1, new CodeInstruction(OpCodes.Call, selection));
            }
            return code;
        }

        [HarmonyPatch(typeof(Hotbar), "Update")]
        [HarmonyPrefix]
        public static bool DisableHotbarUpdate(Hotbar __instance)
        {
            if (!MuckVRPlugin.VREnabled.Value) return true;

            if (__instance.gameObject != null && __instance.gameObject.activeSelf)
            {
                __instance.gameObject.SetActive(false);
            }

            return false;
        }

        [HarmonyPatch(typeof(Hotbar), "Start")]
        [HarmonyPostfix]
        public static void HideHotbarUI(Hotbar __instance)
        {
            if (!MuckVRPlugin.VREnabled.Value) return;

            if (__instance.gameObject != null)
            {
                __instance.gameObject.SetActive(false);
                VRDiag.Info(DiagCat.UI, "[VR Hotbar] Disabled");
            }
        }
    }
}
