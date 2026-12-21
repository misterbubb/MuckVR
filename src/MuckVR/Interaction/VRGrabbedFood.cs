using System.Reflection;
using UnityEngine;

namespace MuckVR
{
    internal sealed class VRGrabbedFood
    {
        private const string NativeFinishEating = "FinishEating";
        private static readonly FieldInfo EatTime = typeof(UseInventory).GetField("eatTime", BindingFlags.Instance | BindingFlags.NonPublic);

        private VRFoodGesture gesture;
        private VRFoodInput biteInput;
        private float finishAt;
        private UseInventory eating;
        private MealRequest pending;

        private sealed class MealRequest
        {
            internal VRPickupTarget Target;
            internal InventoryItem Item;
            internal LocalClient Client;
            internal PlayerMovement Player;
            internal PlayerStatus Status;
            internal bool Left;
            internal float ExpiresAt;
        }

        internal bool IsBiting => eating != null;

        internal bool Step(VRPickupTarget target, MeshFilter visual, bool left, float timeout, bool canStart = true)
        {
            InventoryItem item = target.Item;
            VRManager rig = VRManager.Instance;
            VRInputManager input = VRInputManager.Instance;
            if (item.tag != InventoryItem.ItemTag.Food || !rig.HeadTracked || pending != null)
            {
                ResetBite();
                return false;
            }

            bool inReach = VRFoodGesture.IsAtMouth(rig.HMD, visual);
            bool trigger = left ? input.LeftTriggerPressed : input.RightTriggerPressed;
            VRFoodInput pressed = gesture.Sample(inReach, trigger);
            if (IsBiting)
            {
                if (!VRFoodGesture.IsHeld(biteInput, inReach, trigger) || eating != UseInventory.Instance)
                    StopBite();
                else if (Time.time >= finishAt)
                {
                    StopBite();
                    return RequestMeal(target, left, timeout);
                }
            }
            else if (canStart && pressed != VRFoodInput.None)
                StartBite(item, pressed);

            return false;
        }

        private void StartBite(InventoryItem item, VRFoodInput from)
        {
            UseInventory inventory = UseInventory.Instance;
            if (inventory == null || inventory.IsInvoking(NativeFinishEating) || PowerupInventory.Instance == null ||
                !(EatTime?.GetValue(inventory) is float clipDuration))
                return;
            float speed = item.attackSpeed * PowerupInventory.Instance.GetAttackSpeedMultiplier(null);
            float duration = clipDuration / speed;
            if (!(duration > 0f) || float.IsInfinity(duration))
                return;

            eating = inventory;
            biteInput = from;
            finishAt = Time.time + duration * .95f;
            if (inventory.eatSfx != null)
                inventory.eatSfx.PlayDelayed(.3f / speed);
            if (CooldownBar.Instance != null)
                CooldownBar.Instance.ResetCooldownTime(duration, false);
        }

        internal void ResetBite()
        {
            StopBite();
            gesture = default;
        }

        private void StopBite()
        {
            if (eating != null)
            {
                if (eating.eatSfx != null)
                    eating.eatSfx.Stop();
                if (CooldownBar.Instance != null)
                    CooldownBar.Instance.HideBar();
            }
            eating = null;
        }

        private bool RequestMeal(VRPickupTarget target, bool left, float timeout)
        {
            InventoryUI inventory = InventoryUI.Instance;
            PlayerStatus status = PlayerStatus.Instance;
            PlayerMovement player = PlayerMovement.Instance;
            if (!VRPickupPatches.CanGrab(target) || inventory == null || LocalClient.instance == null ||
                !VRFoodGesture.CanEat(player, status))
                return false;

            InventoryItem item = target.Item;
            int amount = target.Source is PickupInteract plant ? plant.amount : item.amount;
            if (amount > 1 && !VRPickupPatches.CanReceive(inventory, item, amount - 1))
            {
                VRNativeHud.ShowNotice("Inventory full for the rest of the stack");
                return false;
            }

            // The server's normal pickup decides who gets the food. The mouth
            // gesture alone never grants stats or removes anything from the world.
            pending = new MealRequest
            {
                Target = target, Item = item, Client = LocalClient.instance, Player = player,
                Status = status, Left = left, ExpiresAt = Time.unscaledTime + timeout
            };
            VRPickupPatches.RequestFoodPickup(target);
            return true;
        }

        internal void PollRequest()
        {
            if (pending != null && (pending.Client != LocalClient.instance ||
                !VRPickupPatches.IsInWorld(pending.Target) || Time.unscaledTime >= pending.ExpiresAt))
                ClearRequest();
        }

        internal void ClearRequest()
        {
            if (pending != null)
            {
                VRPickupPatches.ReleaseDropRequest(pending.Target);
                pending = null;
            }
        }

        internal bool TryAwardDrop(InventoryItem item) => pending?.Target.Source is Item &&
            ReferenceEquals(item, pending.Item) && Award(pending, item.amount);

        internal bool TryAwardForage(PickupInteract plant) => pending != null &&
            ReferenceEquals(plant, pending.Target.Source) && Award(pending, plant.amount);

        private bool Award(MealRequest request, int amount)
        {
            pending = null;
            InventoryUI inventory = InventoryUI.Instance;
            if (request.Client == null || request.Client != LocalClient.instance || !VRFoodGesture.CanEat(request.Player, request.Status) ||
                amount < 1 || inventory == null)
                return false;

            request.Status.Eat(request.Item);
            VRInputManager.Instance?.TriggerHapticPulse(request.Left, 800);
            if (amount > 1)
            {
                InventoryItem remainder = ScriptableObject.CreateInstance<InventoryItem>();
                remainder.Copy(request.Item, amount - 1);
                int overflow = inventory.AddItemToInventory(remainder);
                if (overflow > 0)
                    ClientSend.DropItem(remainder.id, overflow);
                Object.Destroy(remainder);
            }
            return true;
        }

    }
}
