using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using MuckVR.Diagnostics;
using UnityEngine;

namespace MuckVR.Patches
{
    [HarmonyPatch(typeof(ServerSend), "SendUDPDataToAll", typeof(int), typeof(Packet))]
    internal static class VRWorldExitPatches
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var getClientId = AccessTools.PropertyGetter(typeof(Dictionary<ulong, int>), "Item");
            int lookup = code.FindIndex(instruction => instruction.Calls(getClientId));
            if (lookup < 0 || lookup + 2 >= code.Count || code[lookup + 1].opcode != OpCodes.Ldarg_0 ||
                (code[lookup + 2].opcode != OpCodes.Beq && code[lookup + 2].opcode != OpCodes.Beq_S))
            {
                VRDiag.Warn(DiagCat.Scene, "[VR World Exit] Could not find the stock Steam UDP recipient check.");
                return code;
            }

            // Keep the stock enumeration and send. A missing lobby entry takes the existing skip branch.
            code[lookup].opcode = OpCodes.Ldarg_0;
            code[lookup].operand = null;
            code[lookup + 1].opcode = OpCodes.Call;
            code[lookup + 1].operand = AccessTools.Method(typeof(VRWorldExitPatches), nameof(IsSteamRecipient));
            code[lookup + 2].opcode = OpCodes.Brfalse;
            return code;
        }

        private static bool IsSteamRecipient(Dictionary<ulong, int> clients, ulong steamId, int exceptClient)
        {
            return clients != null && clients.TryGetValue(steamId, out int clientId) && clientId != exceptClient;
        }
    }

    [HarmonyPatch]
    internal static class VRSceneTransitionPatches
    {
        [HarmonyPatch(typeof(LoadingScreen), nameof(LoadingScreen.UpdateStatuses))]
        [HarmonyPrefix]
        private static bool CanUpdateLoadingStatus(LoadingScreen __instance, int id)
        {
            if (__instance.players == null || (uint)id >= (uint)__instance.players.Length)
                return false;

            Transform parent = __instance.loadingParent;
            if (parent != null && (id >= parent.childCount || parent.GetChild(id).GetComponent<PlayerLoading>() != null))
                return true;

            // Keep the readiness flag when the status UI is being replaced.
            __instance.players[id] = true;
            return false;
        }

        [HarmonyPatch(typeof(DamageVignette), "Update")]
        [HarmonyPrefix]
        private static bool CanUpdateDamageVignette(DamageVignette __instance) =>
            MoveCamera.Instance != null && __instance.vignette != null;

        [HarmonyPatch(typeof(MobServerEnemy), "TryAttack")]
        [HarmonyPrefix]
        private static bool CanAttackTarget(Mob ___mob)
        {
            if (___mob == null)
                return false;
            if (___mob.targetPlayerId == -1 ||
                (GameManager.players.TryGetValue(___mob.targetPlayerId, out PlayerManager player) && player != null))
                return true;

            ___mob.target = null;
            return false;
        }
    }
}
