using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace MuckVR
{
    // Sample after the body and carried item have been posed for this frame.
    [DefaultExecutionOrder(1075)]
    internal sealed class VREquippedFood : MonoBehaviour
    {
        private const string FinishEating = "FinishEating";
        private static readonly FieldInfo NativeItem = AccessTools.Field(typeof(UseInventory), "currentItem");
        private static VRFoodGesture gesture;
        private static UseInventory owner;
        private static InventoryItem selected;
        private static VRFoodInput biteInput;
        internal static bool IsBiting { get; private set; }

        private void LateUpdate() => Step();
        private void OnDisable() => Cancel();

        internal static void Step()
        {
            if (!TryRead(out UseInventory inventory, out InventoryItem food, out MeshFilter visual, out bool inReach, out bool trigger))
            {
                Cancel();
                return;
            }

            if (owner != inventory || selected != food)
            {
                Cancel();
                owner = inventory;
                selected = food;
            }

            VRFoodInput pressed = gesture.Sample(inReach, trigger, visual != null && visual.sharedMesh != null);
            if (biteInput != VRFoodInput.None && !VRFoodGesture.IsHeld(biteInput, inReach, trigger))
            {
                StopBite();
                return;
            }
            if (biteInput == VRFoodInput.None)
                biteInput = pressed;
            if (biteInput == VRFoodInput.None || IsBiting)
                return;

            // Use() can decline while Equip is still playing. Keep the request
            // while the gesture is held and let the native animation gate decide.
            if (inventory.IsInvoking(FinishEating))
                return;
            inventory.Use();
            IsBiting = inventory.IsInvoking(FinishEating);
        }

        internal static bool BeforeFinish(UseInventory inventory, out bool equippedBite)
        {
            equippedBite = false;
            if (!IsBiting || inventory != owner)
                return true;

            if (!TryRead(out UseInventory current, out InventoryItem food, out _, out bool inReach, out bool trigger) ||
                current != owner || food != selected || !VRFoodGesture.IsHeld(biteInput, inReach, trigger))
            {
                // The callback can already be dequeued when this prefix runs.
                StopBite(finishing: true);
                Cancel();
                return false;
            }

            equippedBite = true;
            IsBiting = false;
            if (biteInput == VRFoodInput.Trigger)
                biteInput = VRFoodInput.None;
            return true;
        }

        internal static void Cancel()
        {
            StopBite();
            owner = null;
            selected = null;
            gesture = default;
        }

        private static void StopBite(bool finishing = false)
        {
            bool wasBiting = IsBiting;
            IsBiting = false;
            biteInput = VRFoodInput.None;
            if (!wasBiting || owner == null || (!finishing && !owner.IsInvoking(FinishEating)))
                return;

            owner.CancelInvoke(FinishEating);
            owner.CancelInvoke("StartParticles");
            owner.eatSfx?.Stop();
            if (owner.animator != null && CooldownBar.Instance != null)
                VRMovementController.StopNativeUse(owner);
            if (LocalClient.instance != null)
                ClientSend.AnimationUpdate(OnlinePlayer.SharedAnimation.Eat, false);
        }

        private static bool TryRead(out UseInventory inventory, out InventoryItem food, out MeshFilter visual,
            out bool inReach, out bool trigger)
        {
            inventory = UseInventory.Instance;
            food = Hotbar.Instance?.currentItem;
            visual = null;
            inReach = trigger = false;
            VRManager rig = VRManager.Instance;
            VRInputManager input = VRInputManager.Instance;
            PlayerMovement player = PlayerMovement.Instance;
            bool left = VRHotbarGrip.HeldInLeftHand;
            if (MuckVRPlugin.VREnabled?.Value != true || inventory == null || !inventory.isActiveAndEnabled ||
                food == null || food.tag != InventoryItem.ItemTag.Food || food.amount <= 0 ||
                !ReferenceEquals(NativeItem?.GetValue(inventory), food) || rig == null || !rig.HeadTracked ||
                !(left ? rig.LeftControllerTracked : rig.RightControllerTracked) ||
                input == null || PowerupInventory.Instance == null || CooldownBar.Instance == null ||
                VRPointerInputModule.PointerOverUI || (left ? VRPhysicalPickup.IsHoldingLeft : VRPhysicalPickup.IsHoldingRight) ||
                VRPhysicalPickup.GrabbedFoodBiting ||
                VRBowController.HasGrabbedBow ||
                !VRMovementController.CanUseWorld(PlayerInput.Instance, player) || !VRFoodGesture.CanEat(player, PlayerStatus.Instance))
                return false;

            visual = VRWeaponController.GetVisibleWeaponMeshFilter(food);
            inReach = VRFoodGesture.IsAtMouth(rig.HMD, visual);
            trigger = left ? input.LeftTriggerPressed : input.RightTriggerPressed;
            return true;
        }
    }
}
