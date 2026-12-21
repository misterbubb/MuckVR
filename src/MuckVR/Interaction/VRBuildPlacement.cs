using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using MuckVR.Diagnostics;
using UnityEngine;
using Valve.VR;

namespace MuckVR
{
    [DefaultExecutionOrder(1050)]
    internal sealed class VRBuildPlacement : MonoBehaviour
    {
        private static readonly Action<BuildManager> updatePreview =
            AccessTools.MethodDelegate<Action<BuildManager>>(AccessTools.Method(typeof(BuildManager), "NewestBuild"));
        private static readonly AccessTools.FieldRef<BuildManager, InventoryItem> currentItem =
            AccessTools.FieldRefAccess<BuildManager, InventoryItem>("currentItem");
        private static readonly AccessTools.FieldRef<BuildManager, bool> canBuild =
            AccessTools.FieldRefAccess<BuildManager, bool>("canBuild");
        private static readonly AccessTools.FieldRef<BuildManager, Vector3> lastPosition =
            AccessTools.FieldRefAccess<BuildManager, Vector3>("lastPosition");
        private static int placementFrame = -1;
        private static InventoryItem placementItem;
        private static bool placementLeft, placementGrabbed;
        private static InventoryItem previewItem;
        private static Ray? handRay;
        private static bool ownsRequest;
        private static bool hasRayHook;
        private static bool hasItemHook;
        private readonly VRControllerGrip rightAim = new VRControllerGrip(OpenVR.k_pch_Controller_Component_OpenXR_Aim);
        private readonly VRControllerGrip leftAim = new VRControllerGrip(OpenVR.k_pch_Controller_Component_OpenXR_Aim);

        private static bool Active => MuckVRPlugin.VREnabled?.Value == true && VRManager.Instance != null;

        internal static bool HasBuildable => SelectBuildable(out _, out _) != null;

        internal static void QueuePlacement(bool leftTrigger, bool rightTrigger, bool leftWasOccupied)
        {
            InventoryItem item = SelectBuildable(out bool left, out bool grabbed);
            if (item == null || (grabbed ? !(left ? leftTrigger : rightTrigger) : !leftTrigger || leftWasOccupied))
                return;
            placementItem = item;
            placementLeft = left;
            placementGrabbed = grabbed;
            placementFrame = Time.frameCount;
        }

        private static InventoryItem SelectBuildable(out bool left, out bool grabbed)
        {
            InventoryItem item = hasItemHook ? VRPhysicalPickup.HeldBuildable(false) : null;
            left = false;
            if (item == null && hasItemHook)
            {
                item = VRPhysicalPickup.HeldBuildable(true);
                left = item != null;
            }
            grabbed = item != null;
            if (!grabbed)
            {
                item = Hotbar.Instance?.currentItem;
                left = VRHotbarGrip.HeldInLeftHand;
            }
            return item != null && item.buildable && item.amount > 0 ? item : null;
        }

        private void LateUpdate()
        {
            VRGrabbedBuild.Poll(cancel: !Active);
            BuildManager manager = BuildManager.Instance;
            if (!Active || manager == null)
                return;

            InventoryItem selected = SelectBuildable(out bool left, out bool grabbed);
            bool confirm = placementFrame == Time.frameCount && placementItem == selected &&
                placementLeft == left && placementGrabbed == grabbed;
            placementItem = null;
            placementFrame = -1;
            canBuild(manager) = false;

            VRManager rig = VRManager.Instance;
            Transform controller = left ? rig.LeftController : rig.RightController;
            int device = left ? rig.LeftDeviceIndex : rig.RightDeviceIndex;
            if (!hasRayHook || selected == null || VRBowController.HasGrabbedBow ||
                !VRMovementController.CanUseWorld(PlayerInput.Instance, PlayerMovement.Instance) ||
                !(left ? rig.LeftControllerTracked : rig.RightControllerTracked) || controller == null)
            {
                HidePreview(manager);
                return;
            }

            handRay = (left ? leftAim : rightAim).TryGetWorldPose(device, controller, out Pose aim)
                ? new Ray(aim.position, aim.rotation * Vector3.forward)
                : new Ray(controller.position, controller.forward);
            // The stock selection-change branch can skip a frame after an invalid preview.
            currentItem(manager) = selected;
            previewItem = selected;
            try
            {
                updatePreview(manager);
                if (confirm && canBuild(manager))
                {
                    if (grabbed)
                    {
                        if (VRPhysicalPickup.TryPlaceHeldBuildable(left, selected, manager, lastPosition(manager)))
                            HidePreview(manager);
                    }
                    else
                    {
                        ownsRequest = true;
                        manager.RequestBuildItem();
                    }
                }
            }
            finally
            {
                handRay = null;
                previewItem = null;
                ownsRequest = false;
            }
        }

        private void OnDisable() => VRGrabbedBuild.Poll(cancel: true);

        private static void HidePreview(BuildManager manager)
        {
            canBuild(manager) = false;
            if (manager.ghostItem != null)
                manager.ghostItem.SetActive(false);
        }

        internal static Ray ResolveRay(Vector3 origin, Vector3 direction) => handRay ?? new Ray(origin, direction);
        private static InventoryItem ResolveItem(Hotbar hotbar) => previewItem ?? hotbar.currentItem;

        internal static string PreviewPrompt(BuildManager manager)
        {
            InventoryItem item = SelectBuildable(out bool left, out bool grabbed);
            VRManager rig = VRManager.Instance;
            if (!hasRayHook || manager == null || item == null ||
                rig == null || !(left ? rig.LeftControllerTracked : rig.RightControllerTracked))
                return null;
            return canBuild(manager) && manager.ghostItem != null && manager.ghostItem.activeInHierarchy
                ? $"{(grabbed && !left ? VRControlPrompts.Use : VRControlPrompts.Place)} to place\n{VRControlPrompts.Rotate} to rotate"
                : $"Aim your {(left ? "left" : "right")} hand at a build surface";
        }

        internal static string GrabbedPreviewPrompt(BuildManager manager) =>
            SelectBuildable(out _, out bool grabbed) != null && grabbed ? PreviewPrompt(manager) : null;

        [HarmonyPatch(typeof(BuildManager), "Update")]
        private static class StockPreviewUpdate
        {
            private static bool Prefix() => !Active;
        }

        [HarmonyPatch(typeof(BuildManager), nameof(BuildManager.RequestBuildItem))]
        private static class StockRequest
        {
            private static bool Prefix() => !Active || ownsRequest;
        }

        [HarmonyPatch(typeof(BuildManager), "NewestBuild")]
        private static class PreviewRay
        {
            internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                var body = instructions.ToList();
                var rayConstructor = AccessTools.Constructor(typeof(Ray), new[] { typeof(Vector3), typeof(Vector3) });
                var matches = body.Where(instruction => instruction.opcode == OpCodes.Newobj &&
                    Equals(instruction.operand, rayConstructor)).ToArray();
                hasRayHook = matches.Length == 1;
                if (hasRayHook)
                {
                    matches[0].opcode = OpCodes.Call;
                    matches[0].operand = AccessTools.Method(typeof(VRBuildPlacement), nameof(ResolveRay));
                }
                else
                {
                    VRDiag.Warn(DiagCat.Weapon, "[VR Build] Expected one stock preview ray. VR placement is unavailable.");
                }
                var stockItem = AccessTools.Field(typeof(Hotbar), nameof(Hotbar.currentItem));
                var itemReads = body.Where(instruction => instruction.opcode == OpCodes.Ldfld &&
                    Equals(instruction.operand, stockItem)).ToArray();
                hasItemHook = itemReads.Length == 2;
                if (hasItemHook)
                {
                    var resolve = AccessTools.Method(typeof(VRBuildPlacement), nameof(ResolveItem));
                    foreach (CodeInstruction read in itemReads)
                    {
                        read.opcode = OpCodes.Call;
                        read.operand = resolve;
                    }
                }
                else
                    VRDiag.Warn(DiagCat.Weapon, "[VR Build] Expected two stock hotbar reads. Grabbed placement is unavailable.");
                return body;
            }
        }
    }
}
