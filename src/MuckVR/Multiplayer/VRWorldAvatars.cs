using System;
using System.Collections.Generic;
using MuckVR.Diagnostics;
using Steamworks;
using Steamworks.Data;
using UnityEngine;

namespace MuckVR
{
    // Restore the stock pose before animation and apply after both the stock and VR late poses.
    [DefaultExecutionOrder(1170)]
    internal sealed class VRWorldAvatars : MonoBehaviour
    {
        private static VRWorldAvatars instance;
        private readonly Dictionary<int, Avatar> avatars = new Dictionary<int, Avatar>();
        private readonly List<int> expired = new List<int>();
        private readonly VRWorldPose localPose = new VRWorldPose();
        private VRWorldPoseRelay relay;
        private GameManager world;
        private ulong lobbyId, hostId, selfId;
        private float retryAt;

        private void OnEnable() => instance = this;

        internal static Transform RemoteWrist(int player, bool left) => instance != null &&
            instance.avatars.TryGetValue(player, out Avatar avatar) ? avatar.Rig?.Wrist(left) : null;

        private void Update()
        {
            foreach (Avatar avatar in avatars.Values)
                avatar.Rig?.Restore();
        }

        private void LateUpdate()
        {
            if (!TryGetSession(out Lobby lobby, out ulong host, out ulong self, out int player))
            {
                Close();
                return;
            }

            if (world != GameManager.instance || lobbyId != lobby.Id.Value || hostId != host || selfId != self)
            {
                Close();
                world = GameManager.instance;
                lobbyId = lobby.Id.Value;
                hostId = host;
                selfId = self;
            }

            float time = Time.unscaledTime;
            if (time < retryAt)
                return;
            try
            {
                if (relay == null)
                {
                    relay = new VRWorldPoseRelay(lobby, self, host, PlayerForSteamPeer, CanReceive);
                    relay.Start();
                }
                RemoveInactiveAvatars();
                var body = VRBodyController.Instance;
                bool tracking = relay.WantsLocalPose(time) && body != null && body.CaptureNetworkPose(localPose);
                if (tracking)
                    localPose.Equipment = CaptureEquipment(body);
                relay.Tick(player, tracking ? localPose : null, time);
                DrawAvatars(player, time);
            }
            catch (Exception exception)
            {
                VRDiag.Warn(DiagCat.Body, $"[VR World Avatars] Pose relay paused: {exception.Message}");
                Close();
                world = GameManager.instance;
                lobbyId = lobby.Id.Value;
                hostId = host;
                selfId = self;
                retryAt = time + 2f;
            }
        }

        private static VRWorldEquipmentPose CaptureEquipment(VRBodyController body)
        {
            if (VRBowController.TryCaptureNetworkPose(body, out VRWorldEquipmentPose bow))
                return bow;
            InventoryItem item = Hotbar.Instance?.currentItem;
            if (item == null || item.type == InventoryItem.ItemType.Bow)
                return default;
            MeshFilter mesh = body.GetVisibleWeaponMeshFilter(item);
            VRWorldItemPose equipped = VRWorldItemPose.Capture(item.id, mesh != null ? mesh.transform : null, body.PickupWrist(false));
            return new VRWorldEquipmentPose(equipped, false);
        }

        private static bool TryGetSession(out Lobby lobby, out ulong host, out ulong self, out int player)
        {
            lobby = default;
            host = self = 0;
            player = -1;
            SteamManager steam = SteamManager.Instance;
            LocalClient client = LocalClient.instance;
            if (GameManager.state != GameManager.GameState.Playing || GameManager.instance == null ||
                GameManager.players == null || NetworkController.Instance?.networkType != NetworkController.NetworkType.Steam ||
                !SteamClient.IsValid || steam == null || client == null)
                return false;

            lobby = steam.currentLobby;
            host = client.serverHost.Value;
            self = steam.PlayerSteamId.Value;
            player = client.myId;
            return lobby.Id.Value != 0 && lobby.MemberCount > 1 && host != 0 && self != 0 &&
                lobby.Owner.Id.Value == host && LocalClient.serverOwner == (self == host) && GameManager.players.ContainsKey(player);
        }

        internal static int PlayerForSteamPeer(ulong peer)
        {
            // This map comes from SteamLobby.AddPlayerToLobby on the native host.
            if (SteamLobby.steamIdToClientId == null || !SteamLobby.steamIdToClientId.TryGetValue(peer, out int id) ||
                Server.clients == null || !Server.clients.TryGetValue(id, out Client client) ||
                client?.player == null || client.player.id != id || client.player.steamId.Value != peer)
                return -1;
            return id;
        }

        private static bool CanReceive(int id) => GameManager.players.TryGetValue(id, out PlayerManager actor) && Alive(actor);

        private static bool Alive(PlayerManager actor) => actor != null && !actor.dead && !actor.disconnected &&
            actor.isActiveAndEnabled && actor.onlinePlayer != null;

        private void RemoveInactiveAvatars()
        {
            expired.Clear();
            foreach (var entry in avatars)
                if (!GameManager.players.TryGetValue(entry.Key, out PlayerManager actor) ||
                    !Alive(actor) || actor != entry.Value.Actor)
                    expired.Add(entry.Key);
            foreach (int id in expired)
            {
                avatars[id].Release();
                avatars.Remove(id);
                relay.Forget(id);
            }
        }

        private void DrawAvatars(int localPlayer, float time)
        {
            foreach (var entry in GameManager.players)
            {
                PlayerManager actor = entry.Value;
                if (entry.Key == localPlayer || !Alive(actor))
                    continue;

                VRWorldPose pose = relay.Sample(entry.Key, time, Time.unscaledDeltaTime);
                if (pose == null)
                {
                    if (avatars.TryGetValue(entry.Key, out Avatar idle))
                        idle.Equipment?.Apply(default, idle.Rig);
                    continue;
                }
                if (!avatars.TryGetValue(entry.Key, out Avatar avatar))
                    avatars.Add(entry.Key, avatar = new Avatar(actor));
                if (avatar.Rig == null && !avatar.Unavailable)
                    Bind(avatar, entry.Key);
                if (avatar.Rig != null)
                {
                    avatar.Rig.Apply(pose);
                    avatar.Equipment?.Apply(pose.Equipment, avatar.Rig);
                }
            }
        }

        private static void Bind(Avatar avatar, int id)
        {
            try
            {
                avatar.Rig = VRWorldAvatarRig.Bind(avatar.Actor.transform, Application.dataPath, avatar.Actor.onlinePlayer.armor);
                avatar.Unavailable = avatar.Rig == null;
                if (!avatar.Unavailable)
                {
                    avatar.Equipment = new VRRemoteEquipment(avatar.Actor.onlinePlayer, Application.dataPath);
                    VRDiag.Info(DiagCat.Body, $"[VR World Avatars] Showing tracked body for player {id}.");
                }
            }
            catch (Exception exception)
            {
                avatar.Unavailable = true;
                VRDiag.Warn(DiagCat.Body, $"[VR World Avatars] Player {id} kept the stock model: {exception.Message}");
            }
        }

        private void Close()
        {
            var closing = relay;
            relay = null;
            try { closing?.Dispose(); }
            catch (Exception exception) { VRDiag.Warn(DiagCat.Body, $"[VR World Avatars] Relay cleanup failed: {exception.Message}"); }
            foreach (Avatar avatar in avatars.Values)
                avatar.Release();
            avatars.Clear();
            world = null;
            lobbyId = hostId = selfId = 0;
            retryAt = 0f;
        }

        private void OnDisable()
        {
            Close();
            if (instance == this)
                instance = null;
        }

        private sealed class Avatar
        {
            internal readonly PlayerManager Actor;
            internal VRWorldAvatarRig Rig;
            internal VRRemoteEquipment Equipment;
            internal bool Unavailable;

            internal Avatar(PlayerManager actor) => Actor = actor;

            internal void Release()
            {
                Equipment?.Dispose();
                Equipment = null;
                Rig?.Dispose();
                Rig = null;
            }
        }
    }
}
