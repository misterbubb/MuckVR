using UnityEngine;
using MuckVR.Diagnostics;

namespace MuckVR
{
    internal static class VRHotbarGrip
    {
        private static readonly VRControllerGrip gripPose = new VRControllerGrip();
        private static Hotbar heldBar;
        private static InventoryCell heldCell;
        private static InventoryItem heldItem;
        private static int device = -1;
        private static bool observedRelease, canStow, shoulderArmed, gripLeft;
        internal static bool IsHolding => StillSelected();
        internal static bool HeldInLeftHand => gripLeft && IsHolding;
        internal static bool OwnsGrip(bool left) => IsHolding && gripLeft == left;
        internal static bool StowReady => shoulderArmed && IsHolding;

        internal static void Reset()
        {
            ClearHeld();
            device = -1;
            observedRelease = false;
        }

        internal static void Arm(Hotbar bar, int controller, bool fromBackpack = false, bool leftGrip = false)
        {
            if (bar == null || controller < 0)
                return;
            InventoryCell cell = VRHotbarSlots.Cell(bar, VRHotbarSlots.Active(bar));
            if (cell == null || cell.currentItem == null || cell.currentItem != bar.currentItem || cell.currentItem.amount <= 0)
                return;
            heldBar = bar;
            heldCell = cell;
            heldItem = cell.currentItem;
            device = controller;
            gripLeft = leftGrip;
            canStow = fromBackpack;
            shoulderArmed = false;
            observedRelease = false;
        }

        internal static void Read(VRInputManager input, bool pressAvailable) =>
            ReadGrip(input, pressAvailable, returnToClip: false);

        internal static bool ReadBackpack(VRInputManager input, bool returnToClip) =>
            ReadGrip(input, pressAvailable: false, returnToClip);

        private static bool ReadGrip(VRInputManager input, bool pressAvailable, bool returnToClip)
        {
            VRManager rig = VRManager.Instance;
            bool leftGrip = HeldInLeftHand;
            int controller = (leftGrip ? rig?.LeftDeviceIndex : rig?.RightDeviceIndex) ?? -1;
            if (rig == null || !(leftGrip ? rig.LeftControllerTracked : rig.RightControllerTracked) ||
                !input.TryGetGrip(leftGrip, controller, out bool pressed))
            {
                Reset();
                return false;
            }
            if (device != controller)
            {
                Reset();
                device = controller;
                if (leftGrip)
                    return false;
            }

            if (pressed && observedRelease && pressAvailable)
                Arm(Hotbar.Instance, controller);
            observedRelease = !pressed;

            if (!StillSelected())
            {
                ClearHeld();
                return false;
            }

            bool left = HeldWithLeftHand(heldItem);
            bool clip = canStow && returnToClip;
            if (clip)
                shoulderArmed = false;
            else if (canStow && !ReadShoulder(rig, input, left, pressed))
            {
                ClearHeld();
                return false;
            }
            if (pressed)
                return false;

            InventoryCell cell = heldCell;
            InventoryItem item = heldItem;
            bool stow = clip || shoulderArmed;
            bool fromBackpack = canStow;
            ClearHeld();
            if (stow)
            {
                if (VRHotbarSlots.TryStow(Hotbar.Instance, cell, item))
                {
                    input.TriggerHapticPulse(left, 1100);
                    VRDiag.Info(DiagCat.Input, $"[VR Hotbar] Returned {item.name} to slot {VRHotbarSlots.Active(Hotbar.Instance) + 1}.");
                    return clip;
                }
                else
                    VRNativeHud.ShowNotice("Couldn't stow the hotbar item");
                return false;
            }
            Drop(Hotbar.Instance, cell, atHand: true, left, fromBackpack);
            return false;
        }

        internal static string Prompt()
        {
            if (!IsHolding)
                return null;
            string grip = gripLeft ? "Left Grip" : VRControlPrompts.Interact;
            if (StowReady)
                return $"Release {grip} to return to hotbar";
            string drop = $"Release {grip} to drop";
            return canStow ? $"{(HeldWithLeftHand(heldItem) ? "Left" : "Right")} shoulder to stow\n{drop}" : drop;
        }

        private static bool ReadShoulder(VRManager rig, VRInputManager input, bool left, bool pressed)
        {
            VRBodyController body = VRBodyController.Instance;
            bool tracked = left ? rig.LeftControllerTracked : rig.RightControllerTracked;
            if (!tracked || body == null || !body.TryGetPickupPalm(left, out VRPickupPalm palm))
                return false;
            Transform controller = left ? rig.LeftController : rig.RightController;
            int controllerDevice = left ? rig.LeftDeviceIndex : rig.RightDeviceIndex;
            Vector3 grip = gripPose.TryGetWorldPose(controllerDevice, controller, out Pose pose) ? pose.position : palm.Surface;
            bool atShoulder = body.CanStowPickup(left, grip, palm.Reach, shoulderArmed);
            if (pressed && atShoulder && !shoulderArmed)
                input.TriggerHapticPulse(left, 420);
            shoulderArmed = atShoulder;
            return true;
        }

        private static bool StillSelected() => heldBar != null && heldBar == Hotbar.Instance &&
            heldCell != null && heldItem != null && heldItem.amount > 0 && heldCell.currentItem == heldItem &&
            heldBar.currentItem == heldItem &&
            VRHotbarSlots.Cell(heldBar, VRHotbarSlots.Active(heldBar)) == heldCell;

        private static void ClearHeld()
        {
            heldBar = null;
            heldCell = null;
            heldItem = null;
            canStow = shoulderArmed = gripLeft = false;
        }

        internal static void DropActive()
        {
            Hotbar bar = Hotbar.Instance;
            if (bar != null && bar.currentItem != null)
                Drop(bar, VRHotbarSlots.Cell(bar, VRHotbarSlots.Active(bar)), atHand: false,
                    fromBackpack: IsHolding && canStow);
            ClearHeld();
        }

        private static void Drop(Hotbar bar, InventoryCell cell, bool atHand, bool left = false, bool fromBackpack = false)
        {
            InventoryUI inventory = InventoryUI.Instance;
            InventoryItem item = cell != null ? cell.currentItem : null;
            if (inventory == null || item == null || item.amount <= 0)
                return;

            var home = fromBackpack ? new VRBackpackDrop.Home(bar, cell) : null;
            if (!atHand || !TryDropFromHand(item, left, home))
                VRBackpackDrop.SendNativeDrop(inventory, item, home);
            cell.RemoveItem();
            bar.UpdateHotbar();
            VRDiag.Info(DiagCat.Input, $"[VR Hotbar] Dropped {item.amount} × {item.name}.");
        }

        private static bool HeldWithLeftHand(InventoryItem item) =>
            gripLeft || (!VRBackpack.IsOpen && VRBowController.OwnsBowInput(item));

        private static bool TryDropFromHand(InventoryItem item, bool left, VRBackpackDrop.Home home)
        {
            LocalClient local = LocalClient.instance;
            ItemManager items = ItemManager.Instance;
            VRBodyController body = VRBodyController.Instance;
            VRManager rig = VRManager.Instance;
            if (!LocalClient.serverOwner || local == null || items == null || Server.clients == null ||
                !Server.clients.TryGetValue(local.myId, out Client client) || client?.player == null || rig == null ||
                body == null || !body.TryGetPickupPalm(left, out VRPickupPalm palm))
                return false;

            // As host, register the native drop once and broadcast its actual
            // object ID so unmodded clients can see and pick it up as usual.
            int objectId = items.GetNextId();
            items.DropItemAtPosition(item.id, item.amount, palm.Surface, objectId);
            GameObject root = items.list[objectId];
            Item drop = root.GetComponent<Item>();
            VRBackpackDrop.Remember(drop, home);
            Vector3 position = palm.Surface;
            if (VRPickupTarget.TryDescribe(drop, out VRPickupTarget target))
            {
                MeshFilter held = VRWeaponController.GetVisibleWeaponMeshFilter(item);
                Mesh mesh = target.Filter.sharedMesh;
                Vector3 anchor = VRWeaponGripGeometry.ForMesh(mesh, Application.dataPath)?.PickupCenter ?? mesh.bounds.center;
                bool useHeldPose = held != null && held.sharedMesh == mesh;
                Quaternion rotation = useHeldPose ? held.transform.rotation : root.transform.rotation;
                Vector3 point = useHeldPose ? held.transform.TransformPoint(anchor) : palm.Surface;
                Pose pose = new Pose(point - rotation * Vector3.Scale(anchor, root.transform.lossyScale), rotation);
                Transform controller = left ? rig.LeftController : rig.RightController;
                rig.GetControllerMotion(left, out Vector3 velocity, out Vector3 spin);
                Rigidbody rigidbody = root.GetComponent<Rigidbody>();
                if (VRPickupRelease.Launch(rigidbody, pose, controller != null ? controller.position : palm.Surface,
                    velocity, spin, out VRPickupMotion motion))
                {
                    position = motion.Pose.position;
                    VRPickupPatches.AllowRegrab(drop);
                    VRPickupWorldSync.TrackSpawnedDrop(target, rigidbody, motion);
                }
            }
            ServerSend.DropItemAtPosition(item.id, item.amount, objectId, position);
            return true;
        }
    }
}
