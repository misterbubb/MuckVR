using MuckVR.Diagnostics;
using UnityEngine;
using Valve.VR;

namespace MuckVR
{
    [DefaultExecutionOrder(1050)]
    internal sealed class VRBowController : MonoBehaviour
    {
        private enum ArrowState { Empty, InHand, OnString }

        private static VRBowController instance;
        private readonly VRControllerGrip leftGrip = new VRControllerGrip();
        private readonly VRControllerGrip leftAim = new VRControllerGrip(OpenVR.k_pch_Controller_Component_OpenXR_Aim);
        private readonly VRControllerGrip rightGrip = new VRControllerGrip();
        private readonly VRControllerGrip rightPinch = new VRControllerGrip("openxr_pinch");
        private readonly VRControllerGrip rightAim = new VRControllerGrip(OpenVR.k_pch_Controller_Component_OpenXR_Aim);

        private InventoryItem equipped;
        private bool fromPickup;
        private InventoryItem reservedAmmo;
        private InventoryCell ammoCell;
        private ArrowState arrowState;
        private Mesh rejectedMesh;
        private VRBowShape shape;
        private MeshFilter stockBow;
        private Renderer stockRenderer;
        private Transform bowVisual;
        private MeshFilter bowFilter;
        private MeshRenderer bowRenderer;
        private Transform arrowVisual;
        private MeshFilter arrowFilter;
        private MeshRenderer arrowRenderer;
        private AudioSource chargeSound;
        private Vector3 handToNock;
        private Vector3 stringNock;
        private bool wasPressed;
        private bool grabPending;
        private bool usingPinch;
        private bool canReleaseArrow;
        private int arrowLeftDevice;
        private int arrowRightDevice;

        internal static bool OwnsBowInput(InventoryItem item) =>
            instance != null && MuckVRPlugin.VREnabled.Value && item != null &&
            item.type == InventoryItem.ItemType.Bow && item.bowComponent != null &&
            item.mesh != instance.rejectedMesh && VRBowShape.FindProfile(item.mesh) != null;

        internal static bool OwnsLocalBowUse(UseInventory inventory) =>
            inventory != null && inventory == UseInventory.Instance &&
            (OwnsBowInput(Hotbar.Instance?.currentItem) || HasGrabbedBow);

        internal static bool HasGrabbedBow => TryGetGrabbedBow(out _, out _);

        private static bool TryGetGrabbedBow(out InventoryItem item, out MeshFilter mesh) =>
            VRPhysicalPickup.TryGetHeldItem(true, out item, out mesh) && OwnsBowInput(item);

        internal static Transform GrabbedDisplay(MeshFilter source) =>
            source != null && instance != null && instance.fromPickup && instance.stockBow == source &&
            instance.bowRenderer != null && instance.bowRenderer.enabled ? instance.bowVisual : null;

        internal static bool RightHandHasArrow => instance != null && instance.arrowState != ArrowState.Empty;

        internal static MeshFilter TransferDestination(InventoryItem item) =>
            instance != null && !instance.fromPickup && instance.equipped == item &&
            instance.bowRenderer != null && instance.bowRenderer.enabled
                ? instance.bowFilter : null;

        internal static bool TryCaptureNetworkPose(VRBodyController body, out VRWorldEquipmentPose pose)
        {
            pose = default;
            VRBowController bow = instance;
            // A grabbed bow is already broadcast by the world pickup relay.
            if (bow == null || bow.fromPickup || bow.equipped == null || bow.bowRenderer == null || !bow.bowRenderer.enabled)
                return false;

            VRWorldItemPose weapon = VRWorldItemPose.Capture(bow.equipped.id, bow.bowVisual, body.PickupWrist(true));
            if (!weapon.Active)
                return false;
            VRWorldItemPose arrow = default;
            if (bow.reservedAmmo != null && bow.arrowRenderer != null && bow.arrowRenderer.enabled)
                arrow = VRWorldItemPose.Capture(bow.reservedAmmo.id, bow.arrowVisual, body.PickupWrist(false));
            pose = new VRWorldEquipmentPose(weapon, true, bow.stringNock, arrow);
            return pose.IsValid;
        }

        internal static string DrawPrompt()
        {
            VRBowController bow = instance;
            if (bow == null || bow.equipped == null || bow.bowRenderer == null ||
                !bow.bowRenderer.enabled || VRManager.Instance?.RightControllerTracked != true)
                return null;
            if (bow.fromPickup && VRPhysicalPickup.IsHoldingRight)
                return "Free your right hand to draw";

            switch (bow.arrowState)
            {
                case ArrowState.InHand:
                    return "Bring the arrow to the string";
                case ArrowState.OnString:
                    return bow.canReleaseArrow ? $"Release {VRControlPrompts.Use} to shoot" : "Pull the string back";
                default:
                    return VRBowShot.FindAmmo(InventoryUI.Instance) != null
                        ? $"Hold {VRControlPrompts.Use} at your right shoulder"
                        : "No usable arrows";
            }
        }

        private void Awake() => instance = this;

        private void LateUpdate()
        {
            bool held = VRInputManager.Instance?.RightTriggerPressed == true;
            bool pressed = held && !wasPressed;
            bool released = !held && wasPressed;
            wasPressed = held;
            if (!held)
                grabPending = false;

            if (VRBackpack.IsOpen)
            {
                if (bowRenderer != null && bowRenderer.enabled)
                {
                    CancelDraw();
                    bowRenderer.enabled = false;
                    RestoreStockBow();
                }
                return;
            }

            bool grabbed = TryGetGrabbedBow(out InventoryItem item, out MeshFilter grabbedMesh);
            if (!grabbed)
                item = Hotbar.Instance?.currentItem;
            VRManager rig = VRManager.Instance;
            if (!OwnsBowInput(item) || rig == null || !rig.HeadTracked || !rig.LeftControllerTracked ||
                !leftGrip.TryGetWorldPose(rig.LeftDeviceIndex, rig.LeftController, out Pose left))
            {
                ClearBow();
                return;
            }

            if (!PrepareBow(item, grabbed ? grabbedMesh : null))
            {
                VRBodyController.Instance?.ReleaseBowFingers();
                return;
            }
            // The fallback and the physical carry already include item scale.
            float scale = stockBow.transform.lossyScale.x * (VRBodyController.TakeoverActive && !fromPickup ? item.scale : 1f);
            bowVisual.localScale = Vector3.one * scale;
            bool hasAim = leftAim.TryGetWorldPose(rig.LeftDeviceIndex, rig.LeftController, out Pose calibratedAim);
            Vector3 forward = hasAim ? calibratedAim.rotation * Vector3.forward : -(left.rotation * Vector3.up);
            Vector3 limbUp = hasAim ? calibratedAim.rotation * Vector3.up : left.rotation * Vector3.forward;
            Vector3 palmNormal = Vector3.zero;
            VRBodyController body = VRBodyController.Instance;
            if (body != null && body.TryGetBowPalm(out Vector3 surface, out palmNormal))
                left.position = surface;
            Pose bow = VRBowDraw.HeldPose(left, forward, limbUp, shape, scale, palmNormal);

            // The stock menu gate already blocks actual UI interaction.
            // Passive HUD canvas raycasts must not block a physical nock.
            if (!VRMovementController.CanUseWorld(PlayerInput.Instance, PlayerMovement.Instance) ||
                VRPhysicalPickup.IsHoldingRight)
            {
                CancelDraw();
                SetBowPose(bow, shape.Dimensions.StringRest);
                return;
            }

            bool rightTracked = rightGrip.TryGetWorldPose(rig.RightControllerTracked ? rig.RightDeviceIndex : -1,
                rig.RightController, out Pose drawingGrip);
            if (!rightTracked)
            {
                if (arrowState != ArrowState.Empty)
                    VRDiag.Info(DiagCat.Weapon, "[VR Bow] Canceled the arrow after losing the right-hand tracking pose.");
                CancelDraw();
                SetBowPose(bow, shape.Dimensions.StringRest);
                return;
            }

            bool hasPinch = rightPinch.TryGetWorldPose(rig.RightDeviceIndex, rig.RightController, out Pose pinch);
            if (arrowState != ArrowState.Empty &&
                (reservedAmmo == null || ammoCell == null || ammoCell.currentItem != reservedAmmo || reservedAmmo.amount <= 0 ||
                arrowLeftDevice != rig.LeftDeviceIndex || arrowRightDevice != rig.RightDeviceIndex ||
                (usingPinch && !hasPinch)))
                CancelDraw();

            Vector3 stringCenter = VRBowDraw.WorldPoint(bow, shape.Dimensions.StringRest, scale);
            float pinchSpan = hasPinch ? Vector3.Distance(drawingGrip.position, pinch.position) : 0f;
            if (pressed)
                grabPending = true;
            if (arrowState == ArrowState.Empty && grabPending && held &&
                body != null && body.TryGetBowQuiver(out VRBowQuiver quiver) &&
                (quiver.Contains(drawingGrip.position) || (hasPinch && quiver.Contains(pinch.position))))
                PickUpArrow(rig, hasPinch);

            Pose drawHand = usingPinch ? pinch : drawingGrip;
            if (arrowState == ArrowState.InHand)
            {
                if (!held)
                    CancelDraw();
                else if (CanNock(reservedAmmo, drawHand.position, stringCenter, pinchSpan, scale))
                    Nock(drawHand, stringCenter);
                else
                    ShowHeldArrow(rig, drawHand, drawingGrip);
            }

            if (arrowState != ArrowState.OnString)
            {
                SetBowPose(bow, shape.Dimensions.StringRest);
                return;
            }

            // The nock attachment comes from the actual grab pose. Pulling the
            // controller then moves the stock string and the selected arrow.
            InventoryItem ammo = reservedAmmo;
            Vector3 arrowScale = ammo.prefab.transform.localScale;
            Vector3 pullPoint = drawHand.position + drawHand.rotation * handToNock;
            VRBowDraw draw = VRBowDraw.Solve(left, forward, limbUp, pullPoint, shape, scale,
                VRBowShot.ShaftRadiusX * arrowScale.x, VRBowShot.ShaftLength(ammo), palmNormal);
            Vector3 nock = draw.Nock;
            Vector3 aim = draw.Aim;
            SetArrowPose(nock, Quaternion.LookRotation(aim, draw.Bow.rotation * Vector3.forward));
            canReleaseArrow = draw.PullDistance > shape.Dimensions.StringRadius * scale;

            if (released)
            {
                float attackRate = item.attackSpeed * PowerupInventory.Instance.GetAttackSpeedMultiplier(null);
                int count = 0;
                if (canReleaseArrow)
                    count = VRBowShot.Fire(item, ammoCell, ammo, nock, aim,
                        draw.Bow.rotation * Vector3.forward, VRBowShot.Strength(draw.Fraction, attackRate));
                CancelDraw();
                SetBowPose(draw.Bow, shape.Dimensions.StringRest);
                if (count > 0)
                {
                    VRInputManager.Instance?.TriggerHapticPulse(false, 800);
                    float worldScale = rig.transform.lossyScale.x;
                    float nockGap = 1000f * Vector3.Distance(nock, pullPoint) / worldScale;
                    string arm = body != null ? body.BowArmReport(worldScale) : "unavailable";
                    VRDiag.Info(DiagCat.Weapon, $"[VR Bow] {item.name} released {count} arrow(s) at {draw.Fraction:P0} draw. " +
                        $"Right grip error {arm}, nock-to-draw-point gap {nockGap:0.0} mm.");
                }
                return;
            }

            SetBowPose(draw.Bow, Quaternion.Inverse(draw.Bow.rotation) * (nock - draw.Bow.position) / scale);
        }

        private void PickUpArrow(VRManager rig, bool hasPinch)
        {
            grabPending = false;
            InventoryCell cell = VRBowShot.FindAmmo(InventoryUI.Instance);
            if (cell == null)
            {
                VRDiag.Info(DiagCat.Weapon, "[VR Bow] Shoulder grab requested with no supported arrows in the arrow slot or inventory.");
                return;
            }

            // Either landmark can enter the quiver. Use the runtime's pinch as the
            // attachment throughout the draw whenever the controller provides it.
            ReserveArrow(cell, rig, hasPinch);
            VRInputManager.Instance?.TriggerHapticPulse(false, 400);
            VRDiag.Info(DiagCat.Weapon, $"[VR Bow] Picked up {reservedAmmo.name} over the right shoulder.");
        }

        private bool CanNock(InventoryItem ammo, Vector3 tail, Vector3 stringCenter, float pinchSpan, float scale)
        {
            float grabRadius = Mathf.Max(pinchSpan, ammo.mesh.bounds.extents.x * ammo.prefab.transform.localScale.x +
                shape.Dimensions.StringRadius * scale);
            return (tail - stringCenter).sqrMagnitude <= grabRadius * grabRadius;
        }

        private void ShowHeldArrow(VRManager rig, Pose hand, Pose grip)
        {
            Quaternion rotation = rightAim.TryGetWorldPose(rig.RightDeviceIndex, rig.RightController, out Pose aim)
                ? aim.rotation
                : Quaternion.LookRotation(-(grip.rotation * Vector3.up), grip.rotation * Vector3.forward);
            SetArrowPose(hand.position, rotation);
        }

        private void SetArrowPose(Vector3 tail, Quaternion rotation)
        {
            Vector3 scale = reservedAmmo.prefab.transform.localScale;
            arrowVisual.localScale = scale;
            Vector3 localTail = VRBowShot.ArrowTail(reservedAmmo.mesh);
            arrowVisual.SetPositionAndRotation(VRBowShot.ProjectileOrigin(tail, rotation, scale, localTail), rotation);
        }

        private bool PrepareBow(InventoryItem item, MeshFilter grabbedMesh)
        {
            bool grabbed = grabbedMesh != null;
            if (item != equipped || bowVisual == null || grabbed != fromPickup)
            {
                ClearBow();
                shape = VRBowShape.Create(item.mesh, Application.dataPath);
                if (shape == null)
                {
                    rejectedMesh = item.mesh;
                    VRDiag.Warn(DiagCat.Weapon, $"[VR Bow] {item.name} could not be matched to its stock string geometry.");
                    return false;
                }

                var bow = new GameObject("MuckVR Left-Hand Bow");
                bowVisual = bow.transform;
                bowFilter = bow.AddComponent<MeshFilter>();
                bowFilter.sharedMesh = shape.Mesh;
                bowRenderer = bow.AddComponent<MeshRenderer>();
                bowRenderer.sharedMaterial = item.material;

                var arrow = new GameObject("MuckVR Held Arrow");
                arrowVisual = arrow.transform;
                arrowFilter = arrow.AddComponent<MeshFilter>();
                arrowRenderer = arrow.AddComponent<MeshRenderer>();
                arrowRenderer.enabled = false;
                equipped = item;
                fromPickup = grabbed;
            }

            MeshFilter visible = grabbed ? grabbedMesh : VRWeaponController.GetVisibleWeaponMeshFilter(item);
            if (visible != null && visible != stockBow)
            {
                RestoreStockBow();
                stockBow = visible;
                stockRenderer = visible.GetComponent<Renderer>();
            }
            if (stockRenderer != null)
                stockRenderer.enabled = false;

            bool isReady = stockBow != null && stockBow.transform.lossyScale.x > 0f && item.scale > 0f;
            bowRenderer.enabled = isReady;
            if (!isReady)
                CancelDraw();
            return isReady;
        }

        private void SetBowPose(Pose pose, Vector3 stringNock)
        {
            bowVisual.SetPositionAndRotation(pose.position, pose.rotation);
            this.stringNock = stringNock;
            shape.SetNock(stringNock);
            VRBodyController.Instance?.PoseLeftGripFingers(bowVisual.TransformPoint(shape.GripCenter),
                pose.rotation * Vector3.forward, shape.HandleRadius * bowVisual.lossyScale.x);
        }

        private void ReserveArrow(InventoryCell cell, VRManager rig, bool usePinch)
        {
            usingPinch = usePinch;
            arrowState = ArrowState.InHand;
            reservedAmmo = cell.currentItem;
            ammoCell = cell;
            arrowLeftDevice = rig.LeftDeviceIndex;
            arrowRightDevice = rig.RightDeviceIndex;
            arrowFilter.sharedMesh = reservedAmmo.mesh;
            arrowRenderer.sharedMaterial = reservedAmmo.material;
            arrowRenderer.enabled = true;
        }

        private void Nock(Pose hand, Vector3 stringCenter)
        {
            handToNock = Quaternion.Inverse(hand.rotation) * (stringCenter - hand.position);
            arrowState = ArrowState.OnString;
            chargeSound = UseInventory.Instance?.chargeSfx;
            if (chargeSound != null)
            {
                chargeSound.pitch = equipped.attackSpeed;
                chargeSound.Play();
            }
            if (LocalClient.instance != null)
                ClientSend.AnimationUpdate(OnlinePlayer.SharedAnimation.Charge, true);
            VRInputManager.Instance?.TriggerHapticPulse(false, 800);
            string source = ammoCell == InventoryUI.Instance?.arrows ? "arrow slot" : "inventory";
            VRDiag.Info(DiagCat.Weapon, $"[VR Bow] Nocked {reservedAmmo.name} from {source} using the {(usingPinch ? "pinch" : "grip")} pose.");
        }

        private void CancelDraw()
        {
            canReleaseArrow = false;
            grabPending = false;
            if (arrowState == ArrowState.Empty)
                return;
            bool wasOnString = arrowState == ArrowState.OnString;
            arrowState = ArrowState.Empty;
            reservedAmmo = null;
            ammoCell = null;
            if (arrowRenderer != null)
                arrowRenderer.enabled = false;
            if (chargeSound != null)
                chargeSound.Stop();
            chargeSound = null;
            if (wasOnString && LocalClient.instance != null)
                ClientSend.AnimationUpdate(OnlinePlayer.SharedAnimation.Charge, false);
        }

        private void RestoreStockBow()
        {
            if (stockRenderer != null &&
                !(VRBodyController.TakeoverActive && UseInventory.Instance?.meshFilter == stockBow))
                stockRenderer.enabled = true;
            stockRenderer = null;
            stockBow = null;
        }

        private void ClearBow()
        {
            CancelDraw();
            RestoreStockBow();
            if (bowVisual != null)
            {
                VRBodyController.Instance?.ReleaseBowFingers();
                Destroy(bowVisual.gameObject);
            }
            if (arrowVisual != null)
                Destroy(arrowVisual.gameObject);
            shape?.Dispose();
            bowVisual = null;
            bowFilter = null;
            arrowVisual = null;
            shape = null;
            equipped = null;
            fromPickup = false;
        }

        private void OnDisable() => ClearBow();
    }

    internal readonly struct VRBowQuiver
    {
        private readonly Vector3 shoulder;
        private readonly Vector3 up;
        private readonly Vector3 forward;
        private readonly float height;
        private readonly float radius;

        internal VRBowQuiver(Vector3 rightShoulder, Vector3 leftShoulder, Vector3 head, Vector3 up, Vector3 forward)
        {
            shoulder = rightShoulder;
            this.up = up;
            this.forward = forward;
            height = Mathf.Max(0f, Vector3.Dot(head - shoulder, up));
            radius = Vector3.Distance(rightShoulder, leftShoulder) * .5f;
        }

        internal bool Contains(Vector3 hand)
        {
            Vector3 fromShoulder = hand - shoulder;
            if (radius <= 0f || Vector3.Dot(fromShoulder, forward) > 0f)
                return false;
            Vector3 closest = up * Mathf.Clamp(Vector3.Dot(fromShoulder, up), 0f, height);
            return (fromShoulder - closest).sqrMagnitude <= radius * radius;
        }
    }
}
