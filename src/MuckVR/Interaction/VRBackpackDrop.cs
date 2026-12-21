using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace MuckVR
{
    internal static class VRBackpackDrop
    {
        internal sealed class Home
        {
            private readonly Hotbar bar;
            private readonly InventoryCell cell;
            internal readonly int Slot;
            internal bool Returning;
            internal InventoryItem RestoredItem { get; private set; }

            internal Home(Hotbar bar, InventoryCell cell)
            {
                this.bar = bar;
                this.cell = cell;
                Slot = VRHotbarSlots.Active(bar);
            }

            internal bool Available => bar != null && bar == Hotbar.Instance && cell != null &&
                VRHotbarSlots.Cell(bar, Slot) == cell && cell.currentItem == null;

            internal bool TryRestore(InventoryItem item)
            {
                if (!Available)
                    return false;
                VRHotbarSlots.ReturnDrop(bar, cell, Slot, item);
                RestoredItem = cell.currentItem;
                return true;
            }
        }

        private static readonly ConditionalWeakTable<InventoryItem, Home> homes = new ConditionalWeakTable<InventoryItem, Home>();
        private static readonly Queue<(int itemId, int amount, Home home)> nativeDrops = new Queue<(int, int, Home)>();
        private static LocalClient client;
        private static ItemManager world;
        private static bool unknownOrder;
        private static Home outgoingHome;

        internal static void SendNativeDrop(InventoryUI inventory, InventoryItem item, Home home)
        {
            outgoingHome = home;
            try { inventory.DropItemIntoWorld(item); }
            finally { outgoingHome = null; }
        }

        internal static void Remember(Item drop, Home home)
        {
            if (drop == null || drop.item == null || home == null)
                return;
            homes.Add(drop.item, home);
        }

        internal static bool TryGetHome(VRPickupTarget target, out Home home)
        {
            home = null;
            return target.Source is Item drop && drop != null && drop.item != null && homes.TryGetValue(drop.item, out home);
        }

        internal static Home AvailableHome(VRPickupTarget target) =>
            Patches.VRGrabbedFoodPatches.CanRouteLocalDropAward && TryGetHome(target, out Home home) && home.Available ? home : null;

        internal static bool TryRequestReturn(VRPickupTarget target)
        {
            Home home = AvailableHome(target);
            if (home == null)
                return false;
            home.Returning = true;
            VRPickupPatches.RequestDropPickup((Item)target.Source);
            return true;
        }

        internal static void EndSubmission(VRPickupTarget target)
        {
            if (TryGetHome(target, out Home home) && home.Returning)
                VRPickupPatches.ReleaseDropRequest(target);
        }

        internal static bool TryAward(InventoryUI inventory, InventoryItem item)
        {
            if (!homes.TryGetValue(item, out Home home) || !home.Returning)
                return false;
            homes.Remove(item);
            if (!home.TryRestore(item))
            {
                int overflow = inventory.AddItemToInventory(item);
                if (overflow > 0)
                    ClientSend.DropItem(item.id, overflow);
            }
            return true;
        }

        private static bool HasNativeWorld()
        {
            if (client != LocalClient.instance || world != ItemManager.Instance)
            {
                client = LocalClient.instance;
                world = ItemManager.Instance;
                nativeDrops.Clear();
                unknownOrder = false;
            }
            return MuckVRPlugin.VREnabled?.Value == true && client != null && world != null && !unknownOrder;
        }

        [HarmonyPatch(typeof(ClientSend), nameof(ClientSend.DropItem))]
        private static class RecordNativeRequest
        {
            private static void Prefix(int __0, int __1)
            {
                if (!HasNativeWorld())
                    return;
                // Native drop requests and their own-player replies use ordered reliable delivery.
                // Include every local drop so duplicate item definitions keep their exact order.
                if (nativeDrops.Count >= 64)
                {
                    nativeDrops.Clear();
                    unknownOrder = true;
                    return;
                }
                nativeDrops.Enqueue((__0, __1, outgoingHome));
            }
        }

        [HarmonyPatch(typeof(ItemManager), nameof(ItemManager.DropItem))]
        private static class ReadNativeReply
        {
            private static void Postfix(ItemManager __instance, int __0, int __1, int __2, int __3)
            {
                if (!HasNativeWorld() || __instance != world || __0 != client.myId)
                    return;
                if (nativeDrops.Count == 0 || nativeDrops.Peek().itemId != __1 || nativeDrops.Peek().amount != __2)
                {
                    nativeDrops.Clear();
                    unknownOrder = true;
                    return;
                }
                Home home = nativeDrops.Dequeue().home;
                if (home != null && world.list.TryGetValue(__3, out GameObject root) && root != null)
                    Remember(root.GetComponent<Item>(), home);
            }
        }
    }
}
