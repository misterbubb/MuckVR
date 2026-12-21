using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace MuckVR.Patches
{
    [HarmonyPatch(typeof(DrawGrass))]
    internal static class VRGrassPatches
    {
        [HarmonyPatch("Awake")]
        [HarmonyPrefix]
        private static void ApplyGrassDensity(DrawGrass __instance)
        {
            if (VRManager.Instance != null && MuckVRPlugin.GrassDensity.Value != 100)
                __instance.chunkDensity = Mathf.Max(1f, __instance.chunkDensity * MuckVRPlugin.GrassDensity.Value / 100f);
        }

        [HarmonyPatch(nameof(DrawGrass.ClearMesh))]
        [HarmonyPrefix]
        private static bool ReuseGrassBuffers(DrawGrass __instance, List<Vector3> ___positions, List<int> ___indicies,
            List<Vector3> ___normals, List<Vector2> ___length, List<Color> ___colors)
        {
            if (VRManager.Instance == null)
                return true;

            // Muck rebuilds the grass patch when crossing grid cells. Keep
            // the already-sized lists and preserve the stock mesh lifecycle.
            ___positions.Clear();
            ___indicies.Clear();
            ___normals.Clear();
            ___length.Clear();
            ___colors.Clear();
            Object.Destroy(__instance.mesh);
            __instance.i = 0;
            return false;
        }
    }
}
