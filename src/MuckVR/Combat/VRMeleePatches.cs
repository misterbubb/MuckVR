using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace MuckVR.Patches
{
    [HarmonyPatch(typeof(ResourceGenerator), "Start")]
    internal static class VRMeleeOreReachPatch
    {
        private static void Prefix(ResourceGenerator __instance) => VRMeleeCombat.MeasureOreReach(__instance);
    }

    [HarmonyPatch(typeof(HitBox), "UseHitbox")]
    internal static class VRMeleeHitboxPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(HitBox __instance) => !VRMeleeCombat.OwnsLocalHitbox(__instance);
    }

    [HarmonyPatch(typeof(UseInventory), nameof(UseInventory.Use))]
    internal static class VRLocalWeaponUsePatch
    {
        [HarmonyPrefix]
        private static bool Prefix(UseInventory __instance) =>
            !VRMeleeCombat.OwnsLocalMeleeUse(__instance) && !VRBowController.OwnsLocalBowUse(__instance);
    }

    [HarmonyPatch]
    internal static class VRMeleeImpactConfirmationPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.DeclaredMethod(typeof(Hitable), nameof(Hitable.Damage));
            yield return AccessTools.DeclaredMethod(typeof(HitableActor), nameof(HitableActor.Damage));
        }

        private static void Prefix(Hitable __instance, int __1, Vector3 __3, out Hitable __state) =>
            __state = VRMeleeFeedback.EnterDamage(__instance, __1, __3);

        private static void Finalizer(Hitable __state) => VRMeleeFeedback.LeaveDamage(__state);
    }

    [HarmonyPatch]
    internal static class VRMeleeImpactPrefabPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.DeclaredMethod(typeof(Hitable), "SpawnParticles");
            yield return AccessTools.DeclaredMethod(typeof(HitableResource), "SpawnParticles");
        }

        private static void Prefix(Hitable __instance, out GameObject __state) =>
            __state = VRMeleeFeedback.UseMutedPrefab(__instance);

        private static void Finalizer(Hitable __instance, GameObject __state)
        {
            if (__state != null)
                __instance.hitFx = __state;
        }
    }
}
