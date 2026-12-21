using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using MuckVR.Diagnostics;
using UnityEngine;

namespace MuckVR.Patches
{
    [HarmonyPatch]
    internal static class VRGrabbedFoodPatches
    {
        private static bool serverAwardInstalled, clientAwardInstalled;
        internal static bool CanRouteLocalDropAward => LocalClient.serverOwner ? serverAwardInstalled : clientAwardInstalled;

        [HarmonyPatch(typeof(PickupInteract), nameof(PickupInteract.LocalExecute))]
        [HarmonyPrefix]
        private static bool AwardForage(PickupInteract __instance) =>
            !VRPhysicalPickup.TryAwardForage(__instance);

        [HarmonyPatch(typeof(ServerHandle), nameof(ServerHandle.ItemPickedUp))]
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> ServerAward(IEnumerable<CodeInstruction> instructions) =>
            RouteDropAward(instructions, out serverAwardInstalled);

        [HarmonyPatch(typeof(ClientHandle), nameof(ClientHandle.PickupItem))]
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> ClientAward(IEnumerable<CodeInstruction> instructions) =>
            RouteDropAward(instructions, out clientAwardInstalled);

        private static IEnumerable<CodeInstruction> RouteDropAward(IEnumerable<CodeInstruction> instructions, out bool installed)
        {
            var code = instructions.ToList();
            var stockAward = AccessTools.Method(typeof(InventoryUI), nameof(InventoryUI.AddItemToInventory));
            CodeInstruction[] awards = code.Where(instruction => instruction.Calls(stockAward)).ToArray();
            installed = awards.Length == 1;
            if (!installed)
            {
                VRDiag.Warn(DiagCat.Input, "[VR Pickup] Could not find the stock award for direct use of grabbed drops.");
                return code;
            }

            // Replace only the local award. Muck still removes the drop and notifies the other players.
            awards[0].opcode = OpCodes.Call;
            awards[0].operand = AccessTools.Method(typeof(VRGrabbedFoodPatches), nameof(AwardDrop));
            return code;
        }

        private static int AwardDrop(InventoryUI inventory, InventoryItem item) =>
            VRGrabbedBuild.TryAward(inventory, item) || VRPhysicalPickup.TryAwardDrop(item) ||
            VRBackpackDrop.TryAward(inventory, item) ? 0 : inventory.AddItemToInventory(item);

        [HarmonyPatch(typeof(ServerHandle), nameof(ServerHandle.ItemPickedUp))]
        [HarmonyPrefix]
        private static bool CheckServerPickup(Packet packet) => MuckVRPlugin.VREnabled?.Value != true ||
            (packet != null && packet.UnreadLength() >= sizeof(int) && HasDrop(packet.ReadInt(false)));

        [HarmonyPatch(typeof(ClientHandle), nameof(ClientHandle.PickupItem))]
        [HarmonyPrefix]
        private static bool CheckClientPickup(Packet packet)
        {
            if (MuckVRPlugin.VREnabled?.Value != true)
                return true;
            if (packet == null || packet.UnreadLength() < 2 * sizeof(int))
                return false;
            packet.ReadInt();
            int objectId = packet.ReadInt(false);
            packet.Reset(false);
            return HasDrop(objectId);
        }

        private static bool HasDrop(int id)
        {
            var drops = ItemManager.Instance?.list;
            return drops != null && drops.TryGetValue(id, out GameObject root) && root != null;
        }
    }
}
