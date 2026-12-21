using System;
using System.Reflection;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace MuckVR.Patches
{
    /// <summary>Targets the game's doors, chests and stations from the right controller.</summary>
    [HarmonyPatch]
    public class VRInteractionPatches
    {
        private static readonly FieldInfo currentColliderField = AccessTools.Field(typeof(DetectInteractables), "currentCollider");
        private static readonly FieldInfo interactUiField = AccessTools.Field(typeof(DetectInteractables), "interactUi");
        private static readonly FieldInfo interactTextField = AccessTools.Field(typeof(DetectInteractables), "interactText");
        private static readonly PropertyInfo currentInteractableProperty = AccessTools.Property(typeof(DetectInteractables), "currentInteractable");
        private static RaycastHit[] hits = new RaycastHit[16];

        internal static bool CanInteractDirectly(Interactable target) =>
            target != null && (!(target is PickupInteract) || !VRPhysicalPickup.ManualPickupAvailable);

        [HarmonyPatch(typeof(DetectInteractables), "Update")]
        [HarmonyPrefix]
        public static bool DetectInteractables_Update(DetectInteractables __instance)
        {
            var rig = VRManager.Instance;
            if (MuckVRPlugin.VREnabled?.Value != true || rig == null || rig.RightController == null)
                return true;

            Transform pointer = VRPointerInputModule.Instance?.RayOrigin ?? rig.RightController;
            Collider collider = null;
            Interactable target = null;
            if (rig.RightControllerTracked && VRMovementController.CanUseWorld(PlayerInput.Instance, PlayerMovement.Instance))
                collider = FindInteractable(WorldRay(pointer), __instance.whatIsInteractable, out target);

            SetSelection(__instance, collider, target);
            return false;
        }

        private static void SetSelection(DetectInteractables detector, Collider collider, Interactable target)
        {
            currentColliderField.SetValue(detector, collider);
            currentInteractableProperty.SetValue(detector, target);
        }

        internal static void ClearSelection(DetectInteractables detector) => SetSelection(detector, null, null);

        internal static Ray WorldRay(Transform aim) => new Ray(aim.position, aim.forward);

        internal static void ReadNativeLabel(DetectInteractables detector, out Transform root, out TextMeshProUGUI text)
        {
            root = interactUiField.GetValue(detector) as Transform;
            text = interactTextField.GetValue(detector) as TextMeshProUGUI;
        }

        internal static bool TryReadDirectTarget(DetectInteractables detector, out Bounds bounds, out string hint)
        {
            bounds = default;
            hint = null;
            Collider collider = currentColliderField.GetValue(detector) as Collider;
            Interactable target = detector.currentInteractable;
            if (collider == null || !collider.gameObject.activeInHierarchy || !CanInteractDirectly(target))
                return false;
            bounds = collider.bounds;
            hint = target.GetName();
            return !string.IsNullOrEmpty(hint);
        }

        internal static VRWorldAimGuide AimGuide(Ray ray)
        {
            DetectInteractables detector = DetectInteractables.Instance;
            if (detector == null || !CanInteractDirectly(detector.currentInteractable))
                return default;
            Collider collider = currentColliderField.GetValue(detector) as Collider;
            if (collider == null || !collider.gameObject.activeInHierarchy || !collider.enabled)
                return default;
            bool hit = collider.Raycast(ray, out RaycastHit direct, VRPickupTargeting.DistanceReach);
            float distance = hit ? direct.distance : Vector3.Dot(collider.bounds.center - ray.origin, ray.direction);
            return new VRWorldAimGuide(ray, Mathf.Clamp(distance, 0f, VRPickupTargeting.DistanceReach), hit);
        }

        private static Collider FindInteractable(Ray ray, LayerMask mask, out Interactable target)
        {
            // Match the stock interaction reach while skipping the forage the hand owns.
            int count;
            while ((count = Physics.SphereCastNonAlloc(ray, VRPickupTargeting.GuideRadius, hits, VRPickupTargeting.DistanceReach, mask,
                QueryTriggerInteraction.Collide)) == hits.Length)
                Array.Resize(ref hits, hits.Length * 2);

            target = null;
            Collider nearest = null;
            float distance = float.PositiveInfinity;
            for (int i = 0; i < count; ++i)
            {
                RaycastHit hit = hits[i];
                if (!hit.collider.isTrigger || hit.distance >= distance)
                    continue;
                Interactable candidate = hit.collider.GetComponent<Interactable>();
                if (!CanInteractDirectly(candidate))
                    continue;
                target = candidate;
                nearest = hit.collider;
                distance = hit.distance;
            }
            return nearest;
        }
    }
}
