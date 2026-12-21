using MuckVR.Diagnostics;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace MuckVR
{
    internal static class VRMenuGrass
    {
        internal static MeshRenderer Suppress(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded || scene.name != "Menu")
                return null;

            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (root.name != "===World===")
                    continue;

                Transform grass = root.transform.Find("GrassRenderer");
                if (grass == null || !grass.TryGetComponent(out MeshRenderer renderer) || renderer.forceRenderingOff)
                    continue;

                Material material = renderer.sharedMaterial;
                if (material == null || material.shader.name != "Custom/Grass Geometry Shader 3")
                    continue;

                // This decorative point mesh has a hard distance cutoff in the stock
                // shader. Skip its draw in VR instead of tapering the mesh boundary.
                renderer.forceRenderingOff = true;
                VRDiag.Info(DiagCat.UI, "Disabled the title scene's decorative grass in VR.");
                return renderer;
            }

            return null;
        }
    }
}
