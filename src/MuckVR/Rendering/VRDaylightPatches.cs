using HarmonyLib;
using MuckVR.Diagnostics;
using UnityEngine;

namespace MuckVR.Patches
{
    [HarmonyPatch(typeof(DayCycle), "Awake")]
    internal static class VRDaylightPatches
    {
        private static readonly int Emission = Shader.PropertyToID("_EmissionColor");

        private static void Postfix(DayCycle __instance)
        {
            if (MuckVRPlugin.VREnabled?.Value != true || VRManager.Instance == null || __instance.sun == null)
                return;

            // Bloom is sampled from each rendered eye. The stock HDR sun disc
            // can flood one view when the disc is visible at only one eye's edge.
            // Keep the disc's hue and leave the directional sun and sky intact.
            var block = new MaterialPropertyBlock();
            foreach (MeshRenderer renderer in __instance.sun.GetComponentsInChildren<MeshRenderer>(true))
            {
                Material material = renderer.sharedMaterial;
                if (material == null || material.name != "Sun" || !material.HasProperty(Emission))
                    continue;
                Color stock = material.GetColor(Emission);
                if (stock.maxColorComponent <= 1f)
                    continue;
                renderer.GetPropertyBlock(block);
                block.SetColor(Emission, LimitDiscEmission(stock));
                renderer.SetPropertyBlock(block);
                VRDiag.Info(DiagCat.Rig, $"[VR Sun] Limited the HDR sun disc peak from {stock.maxColorComponent:0.##} to 1.");
            }
        }

        internal static Color LimitDiscEmission(Color stock)
        {
            float peak = stock.maxColorComponent;
            if (peak > 1f)
            {
                stock.r /= peak;
                stock.g /= peak;
                stock.b /= peak;
            }
            return stock;
        }
    }
}
