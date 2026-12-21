using HarmonyLib;
using UnityEngine;

namespace MuckVR.Patches
{
    [HarmonyPatch]
    internal static class VRResourceHitPatches
    {
        // The dispatcher already consumed the message ID. Each position contains three floats.
        private const int RequestSize = 4 * sizeof(int) + 3 * sizeof(float);
        private const int UpdateSize = 5 * sizeof(int) + 3 * sizeof(float);

        [HarmonyPatch(typeof(ServerHandle), nameof(ServerHandle.PlayerHitObject))]
        [HarmonyPrefix]
        private static bool BeforeResourceHitRequest(int fromClient, Packet packet)
        {
            if (MuckVRPlugin.VREnabled?.Value != true)
                return true;

            return packet != null && packet.UnreadLength() >= RequestSize &&
                Server.clients != null && Server.clients.TryGetValue(fromClient, out Client client) &&
                client != null && client.player != null && HasDamageContext(fromClient) &&
                IsDamageableResource(PeekResourceId(packet));
        }

        [HarmonyPatch(typeof(ClientHandle), nameof(ClientHandle.PlayerHitObject))]
        [HarmonyPrefix]
        private static bool BeforeResourceHitUpdate(Packet packet)
        {
            if (MuckVRPlugin.VREnabled?.Value != true)
                return true;

            return packet != null && packet.UnreadLength() >= UpdateSize && HasDamageContext(packet.ReadInt(false)) &&
                IsDamageableResource(PeekResourceId(packet));
        }

        private static int PeekResourceId(Packet packet)
        {
            packet.ReadInt(); // Damage in a request, attacker ID in an update.
            int resourceId = packet.ReadInt(false);
            packet.Reset(false); // Rewind one int so the native handler sees the original payload.
            return resourceId;
        }

        private static bool HasDamageContext(int attackerId)
        {
            PlayerMovement localPlayer = PlayerMovement.Instance;
            return GameManager.instance != null && LocalClient.instance != null &&
                localPlayer != null && localPlayer.playerCam != null && GameManager.players != null &&
                GameManager.players.TryGetValue(attackerId, out PlayerManager attacker) && attacker != null;
        }

        private static bool IsDamageableResource(int resourceId)
        {
            ResourceManager resources = ResourceManager.Instance;
            if (resources == null || resources.list == null ||
                !resources.list.TryGetValue(resourceId, out GameObject root) || root == null)
                return false;

            // This registry also contains forage. The native death path expects a HitableResource.
            Hitable hitable = root.GetComponent<Hitable>();
            return hitable != null && hitable is HitableResource;
        }
    }
}
