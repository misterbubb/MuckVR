using UnityEngine;

namespace MuckVR
{
    internal enum VRFoodInput { None, Mouth, Trigger }

    internal struct VRFoodGesture
    {
        private const float EatingReachMetres = .25f;
        private bool mouthReady, triggerReady;

        internal VRFoodInput Sample(bool inReach, bool trigger, bool hasFoodPose = true)
        {
            VRFoodInput pressed = trigger && triggerReady ? VRFoodInput.Trigger :
                inReach && mouthReady ? VRFoodInput.Mouth : VRFoodInput.None;
            mouthReady = hasFoodPose && !inReach;
            triggerReady = !trigger;
            return pressed;
        }

        internal static bool IsHeld(VRFoodInput input, bool inReach, bool trigger) =>
            input == VRFoodInput.Mouth ? inReach : input == VRFoodInput.Trigger && trigger;

        internal static bool IsAtMouth(Transform head, MeshFilter visual)
        {
            if (head == null || visual == null || visual.sharedMesh == null)
                return false;
            Transform mesh = visual.transform;
            Vector3 nearest = visual.sharedMesh.bounds.ClosestPoint(mesh.InverseTransformPoint(head.position));
            Vector3 point = head.InverseTransformPoint(mesh.TransformPoint(nearest));
            return point.y <= 0f && point.z > 0f && point.sqrMagnitude <= EatingReachMetres * EatingReachMetres;
        }

        internal static bool CanEat(PlayerMovement player, PlayerStatus status) =>
            player != null && player == PlayerMovement.Instance && player.isActiveAndEnabled && !player.dead &&
            status != null && status == PlayerStatus.Instance && !status.IsPlayerDead() && AchievementManager.Instance != null;
    }
}
