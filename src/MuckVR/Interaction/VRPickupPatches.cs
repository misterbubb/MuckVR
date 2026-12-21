using System;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace MuckVR
{
    [HarmonyPatch(typeof(Item), "OnTriggerStay")]
    internal static class VRPickupPatches
    {
        private static readonly AccessTools.FieldRef<Item, bool> ready =
            AccessTools.FieldRefAccess<Item, bool>("readyToPickUp");
        private static readonly AccessTools.FieldRef<Item, bool> picked =
            AccessTools.FieldRefAccess<Item, bool>("pickedUp");

        private static bool Prefix(Item __instance) =>
            !IsInventoryDrop(__instance) || !VRPhysicalPickup.ManualPickupAvailable;

        // Pass the actual local player collider through the game's normal pickup routine.
        [HarmonyReversePatch]
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void StockTrigger(Item instance, Collider other) => throw new NotImplementedException();

        internal static bool IsInventoryDrop(Item drop) => drop != null && drop.item != null && drop.powerup == null;
        internal static void AllowRegrab(Item drop) => ready(drop) = true;

        internal static bool IsInWorld(VRPickupTarget target)
        {
            if (target.Source is Item drop && drop != null)
            {
                var drops = ItemManager.Instance?.list;
                return drops != null &&
                    drops.TryGetValue(drop.objectID, out GameObject registered) && registered == drop.gameObject;
            }
            if (target.Source is PickupInteract plant && plant != null)
            {
                var resources = ResourceManager.Instance?.list;
                return resources != null && resources.TryGetValue(plant.id, out GameObject registered) &&
                    registered != null && (registered == plant.gameObject || plant.transform.IsChildOf(registered.transform));
            }
            return false;
        }

        internal static bool CanGrab(VRPickupTarget target)
        {
            if (!target.Exists || !target.Source.isActiveAndEnabled || !IsInWorld(target))
                return false;
            if (target.Source is Item drop)
                return IsInventoryDrop(drop) && drop.item.amount > 0 && ready(drop) && !picked(drop);
            return target.Source is PickupInteract plant && plant.item != null && plant.amount > 0;
        }

        internal static bool TryStow(VRPickupTarget target, PlayerMovement player)
            => TryStow(target, player, out _);

        internal static bool TryStow(VRPickupTarget target, PlayerMovement player, out string feedback)
        {
            feedback = null;
            InventoryUI inventory = InventoryUI.Instance;
            if (!CanGrab(target) || inventory == null || LocalClient.instance == null)
                return false;

            PickupInteract plant = target.Source as PickupInteract;
            Item drop = target.Source as Item;
            InventoryItem item = plant != null ? plant.item : drop.item;
            if (!inventory.pickupCooldown && VRBackpackDrop.TryRequestReturn(target))
                return true;
            if (!CanReceive(inventory, item, plant != null ? plant.amount : item.amount))
            {
                feedback = "Inventory full";
                return false;
            }
            if (inventory.pickupCooldown)
            {
                feedback = "Pickup still processing";
                return false;
            }

            if (plant != null)
            {
                plant.Interact();
                inventory.CheckInventoryAlmostFull();
                return true;
            }

            Collider receiver = player != null ? player.GetPlayerCollider() : null;
            if (receiver == null)
                return false;

            StockTrigger(drop, receiver);
            return picked(drop);
        }

        internal static void RequestFoodPickup(VRPickupTarget target)
        {
            if (target.Source is PickupInteract plant)
                plant.Interact();
            else if (target.Source is Item drop)
                RequestDropPickup(drop);
        }

        internal static void RequestDropPickup(Item drop)
        {
            picked(drop) = true;
            ClientSend.PickupItem(drop.objectID);
        }

        internal static void ReleaseDropRequest(VRPickupTarget target)
        {
            if (target.Source is Item drop && IsInWorld(target))
                picked(drop) = false;
        }

        internal static bool CanReceive(InventoryUI inventory, InventoryItem item, int amount)
        {
            if (inventory.cells == null || inventory.cells.Count == 0)
                return false;
            int remaining = amount;
            foreach (InventoryCell cell in inventory.cells)
            {
                if (cell == null)
                    continue;
                InventoryItem stack = cell.currentItem;
                // Muck puts any remainder into its first empty cell.
                if (stack == null)
                    return true;
                if (stack.stackable && stack.Compare(item))
                {
                    remaining -= Mathf.Max(0, stack.max - stack.amount);
                    if (remaining <= 0)
                        return true;
                }
            }
            return false;
        }
    }
}
