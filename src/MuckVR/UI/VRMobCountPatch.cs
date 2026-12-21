using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace MuckVR.Patches
{
    [HarmonyPatch(typeof(MobManager), nameof(MobManager.GetActiveEnemies))]
    internal static class VRMobCountPatch
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var logError = AccessTools.Method(typeof(Debug), nameof(Debug.LogError), new[] { typeof(object) });
            var concat = AccessTools.Method(typeof(string), nameof(string.Concat), new[] { typeof(string), typeof(string) });
            for (int i = 0; i + 5 < code.Count; i++)
            {
                if (code[i].opcode != OpCodes.Ldstr || !Equals(code[i].operand, "Counting enemy: ") ||
                    !code[i + 4].Calls(concat) || !code[i + 5].Calls(logError))
                    continue;

                // This debug line runs once per enemy during native spawn checks.
                // Keep the count and its branches exactly as authored.
                for (int j = i; j <= i + 5; j++)
                {
                    code[j].opcode = OpCodes.Nop;
                    code[j].operand = null;
                }
                break;
            }
            return code;
        }
    }
}
