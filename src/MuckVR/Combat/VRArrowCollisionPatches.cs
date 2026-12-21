using HarmonyLib;
using UnityEngine;

namespace MuckVR.Patches
{
    [HarmonyPatch(typeof(Arrow), "StopArrow")]
    internal static class VRArrowCollisionPatches
    {
        [HarmonyPrefix]
        private static void PrepareToStop(Rigidbody ___rb)
        {
            // The native stop immediately makes the projectile kinematic.
            // Continuous detection is only needed while it is in flight.
            if (___rb != null && ___rb.collisionDetectionMode != CollisionDetectionMode.Discrete)
                ___rb.collisionDetectionMode = CollisionDetectionMode.Discrete;
        }
    }
}
