using System.Collections.Generic;
using MuckVR.Diagnostics;
using MuckVR.Patches;
using UnityEngine;

namespace MuckVR
{
    internal static class VRGrabbedBuild
    {
        private sealed class Request
        {
            internal VRPickupTarget Target;
            internal InventoryItem Item;
            internal LocalClient Client;
            internal PlayerMovement Player;
            internal BuildManager Manager;
            internal Vector3 Position;
            internal int Rotation;
            internal bool Left;
            internal float ExpiresAt;
            internal bool AwaitingBuild;
        }

        private static readonly List<Request> requests = new List<Request>();

        internal static bool TryRequest(VRPickupTarget target, bool left, BuildManager manager, Vector3 position,
            int rotation, float timeout)
        {
            if (LocalClient.instance == null || InventoryUI.Instance == null || !VRGrabbedFoodPatches.CanRouteLocalDropAward ||
                !VRPickupPatches.CanGrab(target) || !(target.Source is Item drop) || !drop.item.buildable)
                return false;

            Poll();
            if (requests.Exists(request => request.AwaitingBuild))
                return false;

            // A retry represents a fresh placement choice for the same world stack.
            requests.RemoveAll(request => ReferenceEquals(request.Item, drop.item));
            requests.Add(new Request
            {
                Target = target, Item = drop.item, Client = LocalClient.instance, Player = PlayerMovement.Instance,
                Manager = manager, Position = position, Rotation = rotation, Left = left,
                ExpiresAt = Time.unscaledTime + timeout, AwaitingBuild = true
            });
            VRPickupPatches.RequestDropPickup(drop);
            return true;
        }

        internal static void Poll(bool cancel = false)
        {
            for (int i = requests.Count - 1; i >= 0; i--)
            {
                Request request = requests[i];
                if (request.Client != LocalClient.instance || !VRPickupPatches.IsInWorld(request.Target))
                {
                    requests.RemoveAt(i);
                    continue;
                }

                if (request.AwaitingBuild && (cancel || !CanFinish(request) || Time.unscaledTime >= request.ExpiresAt))
                {
                    request.AwaitingBuild = false;
                    VRPickupPatches.ReleaseDropRequest(request.Target);
                }
            }
        }

        internal static bool TryAward(InventoryUI inventory, InventoryItem item)
        {
            int index = requests.FindIndex(request => ReferenceEquals(request.Item, item));
            if (index < 0)
                return false;

            Request confirmed = requests[index];
            requests.RemoveAt(index);
            bool place = confirmed.AwaitingBuild && Time.unscaledTime < confirmed.ExpiresAt && CanFinish(confirmed) &&
                item.buildable && item.amount > 0;
            if (place)
            {
                // The pickup award proves this player won the drop. Send the same
                // build request as the hotbar path using the confirmed ghost pose.
                ClientSend.RequestBuild(item.id, confirmed.Position, confirmed.Rotation);
                VRInputManager.Instance?.TriggerHapticPulse(confirmed.Left, 1100);
                VRDiag.Info(DiagCat.Input, $"[VR Build] Requested placement of grabbed {item.name} from the {(confirmed.Left ? "left" : "right")} hand.");
            }

            int remaining = item.amount - (place ? 1 : 0);
            if (remaining > 0)
            {
                InventoryItem remainder = ScriptableObject.CreateInstance<InventoryItem>();
                remainder.Copy(item, remaining);
                int overflow = inventory.AddItemToInventory(remainder);
                if (overflow > 0)
                    ClientSend.DropItem(item.id, overflow);
                Object.Destroy(remainder);
            }
            return true;
        }

        private static bool CanFinish(Request request) => request.Client != null && request.Client == LocalClient.instance &&
            request.Player != null && request.Player == PlayerMovement.Instance && !request.Player.dead &&
            request.Manager != null && request.Manager == BuildManager.Instance && GameManager.state == GameManager.GameState.Playing;
    }
}
