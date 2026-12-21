using UnityEngine;
using Valve.VR;

namespace MuckVR
{
    internal struct VRBackpackButton
    {
        internal enum Action { None, Inventory, Open }
        internal const float HoldSeconds = .34f;
        private bool ready, down, held;
        private float since;

        internal Action Read(bool pressed, float now)
        {
            if (!pressed)
            {
                bool tap = down && !held && now - since < HoldSeconds;
                ready = true;
                down = held = false;
                return tap ? Action.Inventory : Action.None;
            }
            if (!ready || held)
                return Action.None;
            if (!down)
            {
                down = true;
                since = now;
            }
            if (now - since < HoldSeconds)
                return Action.None;
            held = true;
            return Action.Open;
        }
    }

    [DefaultExecutionOrder(1115)]
    internal sealed class VRBackpack : MonoBehaviour
    {
        private static VRBackpack instance;
        private readonly VRBackpackTransfer transfer = new VRBackpackTransfer();
        private readonly VRControllerGrip shoulderPose = new VRControllerGrip();
        private VRBackpackButton button;
        private ShoulderGrip leftShoulder, rightShoulder;
        private VRBackpackView view;
        private PlayerMovement owner;
        private InventoryUI inventory;
        private MeshRenderer holstered;
        private bool holsterWasHidden;
        private bool open, hasPose, takeReleased, holderLeft, openedByGrip;
        private bool returnReady;
        private int leftDevice = -1, holderDevice = -1, takeDevice = -1, target = -1, takenSlot = -1;
        private int regrabSlot = -1;
        private InventoryItem takenItem;
        private VRBackpackDrop.Home pendingHome;
        private VRBackpackTransfer.Visual pendingVisual;
        private Quaternion rotation;
        private Vector3 lastCenter;
        private float refreshAt;

        internal static bool IsOpen => instance != null && instance.open;
        internal static bool BlocksWorldInput => instance != null && (instance.open || instance.transfer.Active);
        internal static bool HeldBy(bool left) => IsOpen && instance.holderLeft == left;
        internal static bool ShowsTakenItem(InventoryItem item) => IsOpen && instance.IsHolding(item);
        internal static bool AllowsPickupCarry(PlayerMovement player) => IsOpen && instance.owner == player &&
            instance.inventory == InventoryUI.Instance && MuckVRPlugin.HandheldBackpack?.Value == true &&
            VRMovementController.CanUseWorld(PlayerInput.Instance, player, allowBackpack: true);

        private bool IsHolding(InventoryItem item) => item != null && item == takenItem && VRHotbarGrip.IsHolding;

        private void Awake() => instance = this;

        internal static bool InventoryPressed(VRInputManager input, bool eligible, bool nativePress, bool world)
        {
            if (instance == null || MuckVRPlugin.HandheldBackpack?.Value != true)
                return nativePress;
            return instance.ReadInventory(input, eligible, nativePress, world);
        }

        private bool ReadInventory(VRInputManager input, bool eligible, bool nativePress, bool world)
        {
            VRManager rig = VRManager.Instance;
            PlayerMovement current = PlayerMovement.Instance;
            if (owner != current)
            {
                Close();
                owner = current;
                leftShoulder = rightShoulder = default;
                button = default;
            }
            if (leftDevice != rig?.LeftDeviceIndex)
            {
                button = default;
                leftDevice = rig?.LeftDeviceIndex ?? -1;
            }
            if (!eligible || rig == null)
            {
                Close();
                button = default;
                return false;
            }
            if (!world)
            {
                Close();
                button = default;
                return nativePress;
            }
            if (!rig.LeftControllerTracked ||
                !input.TryGetButtonState(EVRButtonId.k_EButton_A, true, leftDevice, out bool pressed))
            {
                if (open && !openedByGrip)
                    Close();
                button = default;
                return false;
            }
            VRBackpackButton.Action action = button.Read(pressed, Time.unscaledTime);
            if (!open && action == VRBackpackButton.Action.Open)
                Open(input, left: true, byGrip: false, leftDevice);
            return action == VRBackpackButton.Action.Inventory;
        }

        internal static void ReadShoulderGrip(VRInputManager input, bool world)
        {
            if (instance == null)
                return;
            VRManager rig = VRManager.Instance;
            if (!world || rig == null || MuckVRPlugin.HandheldBackpack?.Value != true)
            {
                instance.leftShoulder = instance.rightShoulder = default;
                return;
            }

            bool left = instance.leftShoulder.Pressed(input, rig, true);
            bool right = instance.rightShoulder.Pressed(input, rig, false);
            if (BlocksWorldInput || VRHotbarGrip.IsHolding || VRBowController.RightHandHasArrow)
                return;
            if (left && VRPhysicalPickup.CanOpenBackpack(true) && instance.AtShoulder(rig, true))
                instance.Open(input, left: true, byGrip: true, rig.LeftDeviceIndex);
            else if (right && VRPhysicalPickup.CanOpenBackpack(false) && instance.AtShoulder(rig, false))
                instance.Open(input, left: false, byGrip: true, rig.RightDeviceIndex);
        }

        private bool AtShoulder(VRManager rig, bool left)
        {
            VRBodyController body = VRBodyController.Instance;
            if (body == null || !body.TryGetPickupPalm(left, out VRPickupPalm palm))
                return false;
            int device = left ? rig.LeftDeviceIndex : rig.RightDeviceIndex;
            Transform controller = left ? rig.LeftController : rig.RightController;
            Vector3 point = shoulderPose.TryGetWorldPose(device, controller, out Pose pose) ? pose.position : palm.Surface;
            return body.CanReachBackpack(left, point, palm.Reach, palm.HandSpan);
        }

        private void Open(VRInputManager input, bool left, bool byGrip, int device)
        {
            InventoryUI current = InventoryUI.Instance;
            if (!VRPhysicalPickup.CanOpenBackpack(left) || current?.currentMouseItem != null)
            {
                VRNativeHud.ShowNotice("Put away held items to open the backpack");
                return;
            }
            if (VRBowController.RightHandHasArrow || VRBodyController.Instance?.TryGetPickupPalm(left, out _) != true)
            {
                VRNativeHud.ShowNotice(VRBowController.RightHandHasArrow ? "Put away the arrow first" : "Track your hand to open the backpack");
                return;
            }
            if (current == null)
                return;
            InventoryCell[] cells = VRHotbarSlots.Cells(Hotbar.Instance);
            if (cells == null || cells.Length == 0)
                return;
            if (!PrepareView(cells.Length))
            {
                VRNativeHud.ShowNotice("Backpack materials are still loading");
                return;
            }
            inventory = current;
            VRHotbarGrip.Reset();
            holderLeft = left;
            holderDevice = device;
            openedByGrip = byGrip;
            open = true;
            refreshAt = 0f;
            input.TriggerHapticPulse(left, 520);
        }

        private bool PrepareView(int count)
        {
            if (view != null && view.Root != null && view.SlotCount == count)
                return true;
            view?.Dispose();
            view = null;
            ItemManager items = ItemManager.Instance;
            Material flax = items?.GetItemByName("Flax Fibers")?.material;
            Material rope = items?.GetItemByName("Rope")?.material;
            Material iron = items?.GetItemByName("Iron bar")?.material;
            if (flax == null || rope == null || iron == null)
                return false;
            view = new VRBackpackView(flax, rope, iron, count);
            return true;
        }

        internal static void PoseHandle(VRBodyController body, float scale)
        {
            if (!IsOpen || !body.TryGetPickupPalm(instance.holderLeft, out VRPickupPalm palm))
                return;
            float radius = VRBackpackModel.HandleRadius * scale;
            Vector3 axis = instance.hasPose ? instance.rotation * Vector3.right : palm.Rotation * Vector3.right;
            body.PoseGripFingers(instance.holderLeft, palm.Surface + palm.Normal * radius, axis, radius);
        }

        private void LateUpdate()
        {
            if (view != null && view.Root == null)
            {
                Close();
                view.Dispose();
                view = null;
            }
            if (!BlocksWorldInput)
                return;
            VRManager rig = VRManager.Instance;
            VRInputManager input = VRInputManager.Instance;
            VRBodyController body = VRBodyController.Instance;
            if (MuckVRPlugin.HandheldBackpack?.Value != true || owner != PlayerMovement.Instance || inventory != InventoryUI.Instance ||
                inventory == null || rig == null || input == null ||
                !VRMovementController.CanUseWorld(PlayerInput.Instance, owner, allowBackpack: true))
            {
                Close();
                button = default;
                return;
            }
            if (open)
                UpdateBag(body, rig, input);
            else
                VRHotbarGrip.Read(input, pressAvailable: false);
            UpdateHeldVisual();
        }

        private void UpdateBag(VRBodyController body, VRManager rig, VRInputManager input)
        {
            bool tracked = holderLeft ? rig.LeftControllerTracked : rig.RightControllerTracked;
            int device = holderLeft ? rig.LeftDeviceIndex : rig.RightDeviceIndex;
            bool valid = openedByGrip ? input.TryGetGrip(holderLeft, device, out bool held) :
                input.TryGetButtonState(EVRButtonId.k_EButton_A, true, device, out held);
            if (!tracked || device != holderDevice || !valid ||
                body?.TryGetPickupPalm(holderLeft, out VRPickupPalm palm) != true)
            {
                Close();
                button = default;
                return;
            }
            Hotbar hotbar = Hotbar.Instance;
            if (VRHotbarSlots.Cells(hotbar)?.Length != view.SlotCount)
            {
                Close();
                return;
            }
            float scale = rig.transform.lossyScale.x;
            Vector3 center = palm.Surface + palm.Normal * (VRBackpackModel.HandleRadius * scale);
            if (held || hasPose)
                UpdatePose(center, rig.HMD, scale, Time.unscaledDeltaTime);

            if (pendingHome != null)
            {
                if (!held)
                {
                    Close(stow: true);
                    return;
                }
                if (WaitForClipReturn(hotbar))
                    return;
            }
            if (transfer.Returning)
            {
                if (!held)
                {
                    Close(stow: true);
                    return;
                }
                if (HomeClipMatches(hotbar))
                    transfer.UpdateReturn(view.Root, Time.unscaledTime);
                else
                    transfer.Clear();
                if (transfer.Returning)
                    return;
                ClearTaken();
                refreshAt = 0f;
            }

            if (VRPhysicalPickup.IsHolding(!holderLeft))
            {
                ReadRegrabGrip();
                if (!held)
                    Close(stow: true);
                else if (pendingHome == null)
                    RefreshItems(hotbar);
                return;
            }
            if (regrabSlot >= 0)
                ClearRegrabClip();

            ReadBagGrip(body, rig, input, hotbar);
            if (!held)
            {
                Close(stow: true);
                return;
            }
            if (transfer.Returning)
                return;
            if (takenSlot >= 0 && !IsHolding(hotbar.currentItem))
            {
                ClearTaken();
                refreshAt = 0f;
            }
            RefreshItems(hotbar);
            if (takenSlot < 0)
                SelectItem(body, rig, input, hotbar);
        }

        private void RefreshItems(Hotbar hotbar)
        {
            if (Time.unscaledTime >= refreshAt)
            {
                view.Refresh(hotbar, takenSlot);
                refreshAt = Time.unscaledTime + .12f;
            }
        }

        private void ReadRegrabGrip()
        {
            takeReleased = false;
            target = -1;
            view.Highlight(-1);
            regrabSlot = VRPhysicalPickup.ReadBackpackCarry(!holderLeft, view, ref returnReady, out pendingHome, out pendingVisual);
            view.ShowReturnClip(regrabSlot, returnReady);
        }

        private bool WaitForClipReturn(Hotbar hotbar)
        {
            InventoryItem item = pendingHome.RestoredItem;
            int slot = pendingHome.Slot;
            if (item == null && VRPhysicalPickup.IsReturningToClip(!holderLeft, pendingHome))
                return true;
            var visual = pendingVisual;
            ClearRegrabClip();
            refreshAt = 0f;
            if (item == null || visual.Mesh == null || VRHotbarSlots.Cell(hotbar, slot)?.currentItem != item)
                return false;

            takenItem = item;
            takenSlot = slot;
            view.Refresh(hotbar, takenSlot);
            view.HighlightReturn(slot);
            Pose dock = view.GetReturnPose(slot, visual.Mesh.bounds, out float fit);
            transfer.StartReturn(visual, view.Root, dock, fit, Time.unscaledTime);
            return true;
        }

        private void ClearRegrabClip()
        {
            pendingHome = null;
            pendingVisual = default;
            regrabSlot = -1;
            returnReady = false;
            view?.HighlightReturn(-1);
        }

        private bool HomeClipMatches(Hotbar hotbar) => takenItem != null && takenItem.amount > 0 &&
            VRHotbarSlots.Cell(hotbar, takenSlot)?.currentItem == takenItem;

        private void ReadBagGrip(VRBodyController body, VRManager rig, VRInputManager input, Hotbar hotbar)
        {
            bool left = !holderLeft;
            bool tracked = left ? rig.LeftControllerTracked : rig.RightControllerTracked;
            int device = left ? rig.LeftDeviceIndex : rig.RightDeviceIndex;
            bool gripping = false;
            VRPickupPalm hand = default;
            returnReady = tracked && VRHotbarGrip.OwnsGrip(left) && HomeClipMatches(hotbar) &&
                input.TryGetGrip(left, device, out gripping) && body.TryGetPickupPalm(left, out hand) &&
                view.CanReachReturnClip(takenSlot, hand, returnReady);
            if (view.HighlightReturn(returnReady ? takenSlot : -1) && returnReady && gripping)
                input.TriggerHapticPulse(left, 420);

            MeshFilter held = null;
            VRBackpackTransfer.Visual released = default;
            if (returnReady && !gripping)
            {
                // ReadBackpack deselects the item on release. Snapshot the
                // current visual first, including an equip still in progress.
                held = VRWeaponController.GetVisibleWeaponMeshFilter(takenItem);
                if (transfer.Active)
                    transfer.Update(held, hand, Time.unscaledTime);
                transfer.CaptureHeld(held, out released);
            }
            if (!VRHotbarGrip.ReadBackpack(input, returnReady))
                return;

            returnReady = false;
            if (released.Mesh != null)
            {
                Pose dock = view.GetReturnPose(takenSlot, released.Mesh.bounds, out float fit);
                transfer.StartReturn(released, view.Root, dock, fit, Time.unscaledTime);
                SetHidden(held != null ? held.GetComponent<MeshRenderer>() : null);
            }
            else
            {
                ClearTaken();
                refreshAt = 0f;
            }
        }

        private void UpdatePose(Vector3 center, Transform head, float scale, float seconds)
        {
            Vector3 headForward = Vector3.ProjectOnPlane(head.forward, Vector3.up);
            if (headForward.sqrMagnitude < 1e-6f)
                headForward = Vector3.Cross(head.right, Vector3.up);
            headForward.Normalize();

            // Use the slot side as the front. Behind the shoulder, start
            // with it facing back toward the player's view. As the handle
            // comes forward, turn the front directly toward their eyes.
            Vector3 toEyes = Vector3.ProjectOnPlane(head.position - center, Vector3.up);
            float ahead = -Vector3.Dot(toEyes, headForward);
            float blendDistance = view.HalfWidth * scale;
            float intoView = Mathf.Clamp01(ahead / blendDistance);
            Vector3 facing = -headForward * Mathf.Max(blendDistance, ahead) +
                Vector3.ProjectOnPlane(toEyes, headForward) * intoView;

            // The handle follows the palm directly. A small, damped lean gives
            // the sack weight while keeping the attachment points readable.
            Vector3 motion = hasPose && seconds > 0f ? (center - lastCenter) / (seconds * scale) : Vector3.zero;
            Vector3 lean = Vector3.ClampMagnitude(Vector3.ProjectOnPlane(motion, Vector3.up) * .12f, .22f);
            Vector3 up = (Vector3.up + lean).normalized;
            Quaternion desired = Quaternion.LookRotation(Vector3.ProjectOnPlane(facing, up), up);
            rotation = hasPose ? Quaternion.Slerp(rotation, desired, 1f - Mathf.Exp(-seconds / .065f)) : desired;
            hasPose = true;
            lastCenter = center;
            view.SetPose(center, rotation, scale);
        }

        private void SelectItem(VRBodyController body, VRManager rig, VRInputManager input, Hotbar hotbar)
        {
            bool left = !holderLeft;
            int device = left ? rig.LeftDeviceIndex : rig.RightDeviceIndex;
            bool tracked = left ? rig.LeftControllerTracked : rig.RightControllerTracked;
            if (takeDevice != device)
            {
                takeDevice = device;
                takeReleased = false;
            }
            if (!tracked || !input.TryGetGrip(left, device, out bool grip) || !body.TryGetPickupPalm(left, out VRPickupPalm hand))
            {
                takeReleased = false;
                target = -1;
                view.Highlight(-1);
                return;
            }
            target = view.Touch(hand);
            if (view.Highlight(target) && target >= 0)
                input.TriggerHapticPulse(left, 245);
            bool pressed = grip && takeReleased;
            takeReleased = !grip;
            if (!pressed || target < 0)
                return;
            InventoryItem item = VRHotbarSlots.Cell(hotbar, target)?.currentItem;
            if (item != null && item.amount > 0 && item == view.ItemAt(target) && VRHotbarSlots.TryEquip(hotbar, target))
            {
                VRHotbarGrip.Arm(hotbar, device, fromBackpack: true, leftGrip: left);
                takenItem = item;
                takenSlot = target;
                transfer.Start(view.MeshAt(target), hand, Time.unscaledTime);
                view.Highlight(-1);
                view.Refresh(hotbar, takenSlot);
                target = -1;
                input.TriggerHapticPulse(left, 730);
            }
            else
            {
                refreshAt = 0f;
                input.TriggerHapticPulse(left, 160);
            }
        }

        private void UpdateHeldVisual()
        {
            if (transfer.Returning)
                return;
            InventoryItem item = Hotbar.Instance?.currentItem;
            bool holding = IsHolding(item);
            if (!holding)
                transfer.Clear();
            MeshFilter held = !open && VRBowController.OwnsBowInput(item)
                ? VRBowController.TransferDestination(item) : VRWeaponController.GetVisibleWeaponMeshFilter(item);
            if (transfer.Active)
            {
                if (VRBodyController.Instance?.TryGetPickupPalm(VRHotbarGrip.HeldInLeftHand, out VRPickupPalm hand) == true)
                    transfer.Update(held, hand, Time.unscaledTime);
                else
                    transfer.Clear();
                if (transfer.Active)
                {
                    if (held != null)
                        SetHidden(held.GetComponent<MeshRenderer>());
                    return;
                }
            }
            SetHidden(open && !holding && held != null ? held.GetComponent<MeshRenderer>() : null);
            if (!open)
                ClearTaken();
        }

        private void SetHidden(MeshRenderer renderer)
        {
            if (renderer != holstered)
            {
                RestoreWeapon();
                holstered = renderer;
                holsterWasHidden = holstered != null && holstered.forceRenderingOff;
            }
            if (holstered != null)
                holstered.forceRenderingOff = true;
        }

        private void RestoreWeapon()
        {
            if (holstered != null)
                holstered.forceRenderingOff = holsterWasHidden;
            holstered = null;
        }

        internal static string Prompt()
        {
            if (!IsOpen)
                return BlocksWorldInput ? VRHotbarGrip.Prompt() : null;
            if (instance.transfer.Returning)
                return null;
            string grip = instance.holderLeft ? VRControlPrompts.Interact : "Left Grip";
            if (instance.pendingHome != null)
                return "Returning to clip…";
            if (VRPhysicalPickup.IsHolding(!instance.holderLeft))
            {
                if (instance.returnReady)
                    return $"Release {grip} to return to clip";
                if (instance.regrabSlot >= 0)
                    return $"Reach for clip {instance.regrabSlot + 1}\nRelease {grip} to drop";
                return $"Release {grip} to drop";
            }
            if (instance.IsHolding(Hotbar.Instance?.currentItem))
            {
                if (instance.returnReady)
                    return $"Release {grip} to return to clip";
                if (VRHotbarGrip.StowReady)
                    return VRHotbarGrip.Prompt();
                return $"Clip or shoulder to stow\nRelease {grip} to drop";
            }
            InventoryItem item = instance.view.ItemAt(instance.target);
            return item != null ? $"{grip} · Take {item.name}" :
                instance.view.HasItems ? $"Reach for an item · {grip} to take" : "Put items on your hotbar";
        }

        private void Close(bool stow = false)
        {
            if (!open && !transfer.Active)
                return;
            open = hasPose = takeReleased = returnReady = false;
            target = -1;
            view?.Hide();
            ClearRegrabClip();
            if (stow && transfer.Active && !transfer.Returning)
                return;
            if (!stow)
                VRHotbarGrip.Reset();
            ClearTaken();
            RestoreWeapon();
        }

        private void ClearTaken()
        {
            takenSlot = -1;
            takenItem = null;
            returnReady = false;
            view?.HighlightReturn(-1);
            transfer.Clear();
            if (!open)
                inventory = null;
        }

        private void OnDisable()
        {
            Close();
            button = default;
            leftShoulder = rightShoulder = default;
        }

        private void OnDestroy()
        {
            OnDisable();
            view?.Dispose();
            transfer.Dispose();
            if (instance == this)
                instance = null;
        }

        private struct ShoulderGrip
        {
            private bool released;
            private int device;

            internal bool Pressed(VRInputManager input, VRManager rig, bool left)
            {
                int current = left ? rig.LeftDeviceIndex : rig.RightDeviceIndex;
                bool tracked = left ? rig.LeftControllerTracked : rig.RightControllerTracked;
                if (current != device || !tracked)
                    released = false;
                device = current;
                if (!tracked || !input.TryGetGrip(left, current, out bool held))
                {
                    released = false;
                    return false;
                }
                bool pressed = released && held;
                released = !held;
                return pressed;
            }
        }
    }
}
