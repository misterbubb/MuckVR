using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using MuckVR.Diagnostics;
using Steamworks;
using Steamworks.Data;
using UnityEngine;

namespace MuckVR
{
    [DefaultExecutionOrder(1180)]
    internal sealed class VRPickupWorldSync : MonoBehaviour
    {
        private const int VirtualPort = 744;
        private const string Capability = "MuckVR.PickupPhysics";
        private const float SendInterval = 1f / 12f;
        private const float CarryInterval = 1f / 24f;
        private const float StaleCarry = .5f;
        private const float MissingPickupGrace = 2f;
        // Start within stock interaction reach plus room for the player root's
        // offset from the hand and the native movement packet to arrive.
        private const float PlayerReach = VRPickupTargeting.DistanceReach * 1.5f;
        private const float MaximumReleaseSpeed = 40f;
        private const float MaximumReleaseSpin = 80f;
        private const SendType Reliable = SendType.Reliable | SendType.NoNagle;
        private const SendType Snapshot = SendType.Unreliable | SendType.NoDelay | SendType.NoNagle;

        private static VRPickupWorldSync instance;
        private readonly byte[] outgoing = new byte[VRPickupPacket.Size], incoming = new byte[VRPickupPacket.Size];
        private readonly Dictionary<VRPickupKey, Claim> claims = new Dictionary<VRPickupKey, Claim>();
        private readonly Dictionary<ulong, uint> clientSequences = new Dictionary<ulong, uint>();
        private readonly Queue<VRPickupPacket> guestCommands = new Queue<VRPickupPacket>();
        private readonly Dictionary<VRPickupKey, HostBody> bodies = new Dictionary<VRPickupKey, HostBody>();
        private readonly Dictionary<VRPickupKey, RemoteBody> received = new Dictionary<VRPickupKey, RemoteBody>();
        private readonly Dictionary<VRPickupKey, RemoteCarry> carries = new Dictionary<VRPickupKey, RemoteCarry>();
        private readonly Dictionary<VRPickupKey, uint> stateSequences = new Dictionary<VRPickupKey, uint>();
        private readonly List<VRPickupKey> removed = new List<VRPickupKey>();
        private readonly List<VRPickupKey> endedClaims = new List<VRPickupKey>();
        private readonly HashSet<ulong> baselines = new HashSet<ulong>();
        private readonly List<ulong> completedBaselines = new List<ulong>();
        private VRSteamRelay relay;
        private ItemManager world;
        private LocalClient client;
        private ulong lobbyId, self, host;
        private uint sequence;
        private float nextSend;
        private float nextCarry;
        private float retryAt;
        private LocalCarry leftCarry, rightCarry;

        private bool IsHost => self == host;

        private void OnEnable() => instance = this;

        internal static bool BeginCarry(VRPickupTarget target, bool left) => instance == null || instance.BeginLocal(target, left);
        internal static void CancelCarry(VRPickupKey key) => instance?.CancelLocal(key);
        internal static bool IsReserved(VRPickupKey key) => instance != null && instance.Reserved(key);
        internal static void Release(VRPickupTarget target, VRPickupMotion motion) => instance?.ReleaseLocal(target, motion);
        internal static void TrackSpawnedDrop(VRPickupTarget target, Rigidbody body, VRPickupMotion motion)
        {
            if (instance?.relay != null && instance.IsHost && instance.world == ItemManager.Instance)
                instance.Track(VRPickupKey.From(target), target, body, motion);
        }
        internal static bool CanMirrorRelease => LocalClient.serverOwner || NetworkController.Instance?.networkType != NetworkController.NetworkType.Steam ||
            SteamManager.Instance == null || SteamManager.Instance.currentLobby.Id.Value == 0 ||
            SteamManager.Instance.currentLobby.MemberCount <= 1 || instance?.relay?.IsReady(instance.host) == true;

        private void LateUpdate()
        {
            SteamManager steam = SteamManager.Instance;
            ItemManager items = ItemManager.Instance;
            LocalClient local = LocalClient.instance;
            if (!SteamClient.IsValid || GameManager.state != GameManager.GameState.Playing ||
                items == null || local == null || steam == null || steam.currentLobby.Id.Value == 0 || steam.currentLobby.MemberCount <= 1 ||
                steam.PlayerSteamId.Value == 0 || local.serverHost.Value == 0 ||
                NetworkController.Instance?.networkType != NetworkController.NetworkType.Steam ||
                LocalClient.serverOwner != (steam.PlayerSteamId.Value == local.serverHost.Value))
            {
                Close();
                return;
            }

            Lobby lobby = steam.currentLobby;
            if (world != items || client != local || lobbyId != lobby.Id.Value || self != steam.PlayerSteamId.Value || host != local.serverHost.Value)
            {
                Close();
                world = items;
                client = local;
                lobbyId = lobby.Id.Value;
                self = steam.PlayerSteamId.Value;
                host = local.serverHost.Value;
            }

            float now = Time.unscaledTime;
            if (now < retryAt)
                return;
            try
            {
                if (relay == null)
                    Connect(lobby);
                relay.Poll(now);
                if (IsHost)
                {
                    if (now >= nextSend)
                    {
                        nextSend = now + SendInterval;
                        PruneClaims();
                        SharePhysics();
                    }
                }
                else
                {
                    FlushGuestCommands();
                    SendLocalClaim(leftCarry);
                    SendLocalClaim(rightCarry);
                    UpdateReceived(now);
                }
                ShareLocalCarry(now);
                DrawCarries(now);
            }
            catch (Exception exception)
            {
                VRDiag.Warn(DiagCat.Physics, $"[VR Pickup Sync] Relay paused: {exception.Message}");
                CloseRelay();
                retryAt = now + 2f;
            }
        }

        private void Connect(Lobby lobby)
        {
            relay = new VRSteamRelay(lobby, self, VirtualPort, Capability,
                VRPickupPacket.Version.ToString(CultureInfo.InvariantCulture), AllowedPeer);
            relay.Received = Receive;
            relay.ConnectionChanged = ConnectionChanged;
            relay.Start();
        }

        private bool AllowedPeer(ulong peer) => IsHost ? FindPlayer(peer) != null : peer == host;

        private PlayerManager FindPlayer(ulong peer)
        {
            int id;
            if (peer == self)
                id = client.myId;
            else if (SteamLobby.steamIdToClientId == null || !SteamLobby.steamIdToClientId.TryGetValue(peer, out id) ||
                Server.clients == null || !Server.clients.TryGetValue(id, out Client connection) || connection?.player == null ||
                connection.player.id != id || connection.player.steamId.Value != peer)
                return null;
            return GameManager.players != null && GameManager.players.TryGetValue(id, out PlayerManager player) &&
                player != null && !player.disconnected ? player : null;
        }

        private bool BeginLocal(VRPickupTarget target, bool left)
        {
            VRPickupKey key = VRPickupKey.From(target);
            if (Reserved(key) || LocalForHand(left) != null)
                return false;
            var carry = new LocalCarry(key, ++sequence, left);
            SetLocalCarry(left, carry);
            if (relay != null && IsHost)
                claims[key] = new Claim(self, carry.Token, carry.Hand);
            SendLocalClaim(carry);
            return true;
        }

        private LocalCarry LocalForHand(bool left) => left ? leftCarry : rightCarry;

        private LocalCarry FindLocal(VRPickupKey key)
        {
            if (leftCarry != null && leftCarry.Key.Equals(key))
                return leftCarry;
            return rightCarry != null && rightCarry.Key.Equals(key) ? rightCarry : null;
        }

        private void SetLocalCarry(bool left, LocalCarry carry)
        {
            if (left)
                leftCarry = carry;
            else
                rightCarry = carry;
        }

        private bool Reserved(VRPickupKey key) => FindLocal(key) != null ||
            (IsHost ? ClaimedByAnother(self, key) : carries.ContainsKey(key));

        private void SendLocalClaim(LocalCarry carry)
        {
            if (relay != null && !IsHost && guestCommands.Count == 0 && carry != null && !carry.Sent)
                carry.Sent = Send(host, CarryCommand(VRPickupMessage.Grab, carry));
        }

        private VRPickupPacket CarryCommand(VRPickupMessage message, LocalCarry carry, VRPickupMotion motion = default) =>
            new VRPickupPacket(message, carry.Key, ++sequence, motion, claim: carry.Token, carrier: carry.Hand);

        private void CancelLocal(VRPickupKey key)
        {
            LocalCarry carry = FindLocal(key);
            if (carry == null)
                return;
            if (relay != null)
            {
                if (IsHost)
                    EndClaim(key, self);
                else if (carry.Sent)
                    QueueGuestCommand(VRPickupMessage.Cancel, carry);
            }
            SetLocalCarry(carry.Left, null);
        }

        private void ReleaseLocal(VRPickupTarget target, VRPickupMotion motion)
        {
            VRPickupKey key = VRPickupKey.From(target);
            LocalCarry carry = FindLocal(key);
            if (carry == null)
                return;
            if (relay == null)
            {
                CancelLocal(key);
                return;
            }
            if (IsHost)
            {
                EndClaim(key, self);
                Track(key, target, target.Source.GetComponent<Rigidbody>(), motion);
            }
            else
            {
                SendLocalClaim(carry);
                bool connected = relay.IsReady(host);
                if (!carry.Sent && connected)
                    QueueGuestCommand(VRPickupMessage.Grab, carry);
                if (carry.Sent || connected)
                    QueueGuestCommand(VRPickupMessage.Release, carry, motion);
            }
            SetLocalCarry(carry.Left, null);
        }

        private void Receive(ulong peer, IntPtr data, int size)
        {
            if (size != incoming.Length)
                return;
            Marshal.Copy(data, incoming, 0, incoming.Length);
            if (!VRPickupPacket.TryRead(incoming, lobbyId, out VRPickupPacket packet))
                return;

            if (IsHost)
                ReceiveRequest(peer, packet);
            else if (peer == host)
                ReceiveHostState(packet);
        }

        private void ReceiveRequest(ulong peer, VRPickupPacket packet)
        {
            PlayerManager player = FindPlayer(peer);
            if (player == null)
                return;
            if (packet.Message == VRPickupMessage.Hold)
            {
                ReceiveCarry(peer, player, packet);
                return;
            }
            if (packet.Message > VRPickupMessage.Release ||
                (clientSequences.TryGetValue(peer, out uint last) && !VRPickupPacket.IsNewer(packet.Sequence, last)))
                return;
            clientSequences[peer] = packet.Sequence;

            VRPickupKey key = packet.Key;
            bool claimed = claims.TryGetValue(key, out Claim previous) && previous.Peer == peer && previous.Token == packet.Claim;
            if (packet.Message == VRPickupMessage.Cancel)
            {
                if (claimed)
                    EndClaim(key, peer);
                return;
            }
            if (player.dead)
                return;

            if (packet.Message == VRPickupMessage.Grab)
            {
                // Version 2 clients used -1 here. The command field was unused by the host.
                int hand = packet.Carrier;
                if (hand >= -1 && hand <= 1 && (claimed || !claims.ContainsKey(key) || ClaimedByInactivePlayer(key)) &&
                    key.TryResolve(out VRPickupTarget source) &&
                    WithinReach(source.ClosestPoint(player.transform.position), player))
                {
                    if (!claimed)
                    {
                        EndClaims(peer, hand);
                        if (claims.ContainsKey(key))
                            EndClaim(key, claims[key].Peer);
                        claims[key] = new Claim(peer, packet.Claim, hand);
                    }
                }
                else
                    Send(peer, new VRPickupPacket(VRPickupMessage.GrabDenied, key, ++sequence, claim: packet.Claim));
                return;
            }

            if (claimed)
                EndClaim(key, peer);
            if (!key.TryResolve(out VRPickupTarget target))
                return;
            VRPickupMotion motion = packet.Motion;
            if (!claimed || !WithinReach(motion.Pose.position, player) ||
                motion.Velocity.sqrMagnitude > MaximumReleaseSpeed * MaximumReleaseSpeed ||
                motion.Spin.sqrMagnitude > MaximumReleaseSpin * MaximumReleaseSpin)
            {
                VRDiag.Info(DiagCat.Physics, $"[VR Pickup Sync] Release declined for {key.Id}. Restoring the host pose.");
                SendCurrent(peer, key, target);
                return;
            }

            Rigidbody body = VRPickupRelease.ApplyAuthoritative(target, ref motion);
            if (body != null)
                Track(key, target, body, motion);
        }

        private void ShareLocalCarry(float now)
        {
            if (now < nextCarry)
                return;
            nextCarry = now + CarryInterval;
            ShareLocalCarry(leftCarry);
            ShareLocalCarry(rightCarry);
        }

        private void ShareLocalCarry(LocalCarry carry)
        {
            if (carry == null || !VRPhysicalPickup.TryCaptureCarry(carry.Key, out VRPickupCarryPose pose))
                return;
            if (IsHost)
            {
                if (!claims.ContainsKey(carry.Key))
                    claims[carry.Key] = new Claim(self, carry.Token, carry.Hand);
                if (claims[carry.Key].Peer == self)
                    SendCarried(carry.Key, client.myId, pose, 0);
            }
            else if (carry.Sent)
            {
                new VRPickupPacket(VRPickupMessage.Hold, carry.Key, ++sequence, claim: carry.Token, carry: pose).Write(outgoing, lobbyId);
                relay.Send(host, outgoing, Snapshot);
            }
        }

        private void ReceiveCarry(ulong peer, PlayerManager player, VRPickupPacket packet)
        {
            if (player.dead || !claims.TryGetValue(packet.Key, out Claim claim) ||
                claim.Peer != peer || claim.Token != packet.Claim ||
                (claim.Hand >= 0 && (claim.Hand == 1) != packet.Carry.Left) || !WithinReach(packet.Carry.Model.position, player) ||
                (claim.HasPose && !VRPickupPacket.IsNewer(packet.Sequence, claim.PoseSequence)))
                return;

            claim.PoseSequence = packet.Sequence;
            claim.HasPose = true;
            UpdateCarry(packet.Key, player.id, packet.Carry, Time.unscaledTime);
            SendCarried(packet.Key, player.id, packet.Carry, peer);
        }

        private void SendCarried(VRPickupKey key, int carrier, VRPickupCarryPose pose, ulong except)
        {
            new VRPickupPacket(VRPickupMessage.Carried, key, ++sequence, carrier: carrier, carry: pose).Write(outgoing, lobbyId);
            relay.Broadcast(outgoing, Snapshot, except);
        }

        private void ReceiveHostState(VRPickupPacket packet)
        {
            LocalCarry local = FindLocal(packet.Key);
            if (packet.Message == VRPickupMessage.GrabDenied)
            {
                if (local != null && packet.Claim == local.Token)
                {
                    local.Sent = false;
                    VRPhysicalPickup.RejectCarry(packet.Key);
                }
                return;
            }
            if (packet.Message is not (VRPickupMessage.Carried or VRPickupMessage.CarryEnded or VRPickupMessage.Moving or VRPickupMessage.Landed) ||
                (stateSequences.TryGetValue(packet.Key, out uint previous) && !VRPickupPacket.IsNewer(packet.Sequence, previous)))
                return;

            stateSequences[packet.Key] = packet.Sequence;
            if (packet.Message == VRPickupMessage.Carried)
            {
                if (packet.Carrier == client.myId)
                    return;
                if (local != null)
                    VRPhysicalPickup.RejectCarry(packet.Key);
                received.Remove(packet.Key);
                UpdateCarry(packet.Key, packet.Carrier, packet.Carry, Time.unscaledTime);
                return;
            }
            EndCarryVisual(packet.Key);
            if (packet.Message != VRPickupMessage.CarryEnded && local == null)
                ReceiveState(packet, Time.unscaledTime);
        }

        private void UpdateCarry(VRPickupKey key, int carrier, VRPickupCarryPose carry, float now)
        {
            if (carries.TryGetValue(key, out RemoteCarry current) && current.Carrier != carrier)
                EndCarryVisual(key);
            if (!carries.TryGetValue(key, out current))
                carries.Add(key, current = new RemoteCarry(carrier));
            current.Pose = carry;
            current.ExpiresAt = now + StaleCarry;
        }

        private void DrawCarries(float now)
        {
            removed.Clear();
            foreach (var entry in carries)
            {
                RemoteCarry carry = entry.Value;
                if (now > carry.ExpiresAt || GameManager.players == null ||
                    !GameManager.players.TryGetValue(carry.Carrier, out PlayerManager carrier) ||
                    carrier == null || carrier.dead || carrier.disconnected ||
                    (carry.Visual != null && !VRPickupPatches.IsInWorld(carry.Visual.Target)))
                {
                    removed.Add(entry.Key);
                    continue;
                }
                if (carry.Visual == null && entry.Key.TryResolve(out VRPickupTarget target))
                    carry.Visual = new VRRemotePickup(target);
                carry.Visual?.Draw(carry.Pose, VRWorldAvatars.RemoteWrist(carry.Carrier, carry.Pose.Left), Time.unscaledDeltaTime);
            }
            foreach (VRPickupKey key in removed)
                EndCarryVisual(key);
        }

        private void EndCarryVisual(VRPickupKey key)
        {
            if (!carries.TryGetValue(key, out RemoteCarry carry))
                return;
            carries.Remove(key);
            carry.Visual?.Dispose();
        }

        private void ClearCarries()
        {
            foreach (RemoteCarry carry in carries.Values)
                carry.Visual?.Dispose();
            carries.Clear();
        }

        private void EndClaim(VRPickupKey key, ulong peer)
        {
            if (!claims.TryGetValue(key, out Claim claim) || claim.Peer != peer)
                return;
            claims.Remove(key);
            EndCarryVisual(key);
            if (relay != null)
                Broadcast(VRPickupMessage.CarryEnded, key, default, Reliable);
        }

        private void EndClaims(ulong peer, int hand = -1)
        {
            endedClaims.Clear();
            foreach (var entry in claims)
                if (entry.Value.Peer == peer && (hand < 0 || entry.Value.Hand < 0 || entry.Value.Hand == hand))
                    endedClaims.Add(entry.Key);
            foreach (VRPickupKey key in endedClaims)
                EndClaim(key, peer);
        }

        private void PruneClaims()
        {
            endedClaims.Clear();
            foreach (var entry in claims)
            {
                PlayerManager owner = FindPlayer(entry.Value.Peer);
                if (owner == null || owner.dead || !entry.Key.TryResolve(out _))
                    endedClaims.Add(entry.Key);
            }
            foreach (VRPickupKey key in endedClaims)
                EndClaim(key, claims[key].Peer);
        }

        private bool ClaimedByInactivePlayer(VRPickupKey key) =>
            FindPlayer(claims[key].Peer) is not PlayerManager player || player.dead;

        private bool ClaimedByAnother(ulong peer, VRPickupKey key) =>
            claims.TryGetValue(key, out Claim claim) && claim.Peer != peer && !ClaimedByInactivePlayer(key);

        private static bool WithinReach(Vector3 point, PlayerManager player) =>
            (point - player.transform.position).sqrMagnitude <= PlayerReach * PlayerReach;

        private void Track(VRPickupKey key, VRPickupTarget target, Rigidbody body, VRPickupMotion motion)
        {
            if (body == null || !motion.IsFinite)
                return;
            bodies[key] = new HostBody(target, body);
            Broadcast(VRPickupMessage.Moving, key, motion, Reliable);
            VRDiag.Info(DiagCat.Physics, $"[VR Pickup Sync] Host simulating {target.Source.name} ({key.Id}).");
        }

        private void SharePhysics()
        {
            removed.Clear();
            foreach (var entry in bodies)
            {
                HostBody item = entry.Value;
                if (item.Body == null || !VRPickupPatches.IsInWorld(item.Target))
                {
                    removed.Add(entry.Key);
                    continue;
                }
                if (ClaimedByAnother(0, entry.Key))
                    continue;
                bool landed = item.Body.IsSleeping();
                if (!landed || !item.SentLanding)
                {
                    VRPickupMessage message = landed ? VRPickupMessage.Landed : VRPickupMessage.Moving;
                    var motion = VRPickupMotion.ReadBody(item.Body, landed);
                    item.SentLanding = motion.IsFinite && Broadcast(message, entry.Key, motion, landed ? Reliable : Snapshot) && landed;
                    if (item.SentLanding)
                        VRDiag.Info(DiagCat.Physics, $"[VR Pickup Sync] Host shared landing for {entry.Key.Id}.");
                }
            }
            foreach (VRPickupKey key in removed)
                bodies.Remove(key);

            completedBaselines.Clear();
            foreach (ulong peer in baselines)
            {
                bool sent = true;
                foreach (var entry in bodies)
                    if (!ClaimedByAnother(0, entry.Key))
                        sent &= SendCurrent(peer, entry.Key, entry.Value.Target);
                if (sent)
                    completedBaselines.Add(peer);
            }
            foreach (ulong peer in completedBaselines)
                baselines.Remove(peer);
        }

        private bool SendCurrent(ulong peer, VRPickupKey key, VRPickupTarget target)
        {
            Rigidbody body = target.Source.GetComponent<Rigidbody>();
            bool landed = body == null || body.IsSleeping();
            var motion = body != null ? VRPickupMotion.ReadBody(body, landed) :
                new VRPickupMotion(new Pose(target.Filter.transform.position, target.Filter.transform.rotation), Vector3.zero, Vector3.zero);
            return !motion.IsFinite || Send(peer, landed ? VRPickupMessage.Landed : VRPickupMessage.Moving, key, motion);
        }

        private void ReceiveState(VRPickupPacket packet, float now)
        {
            if (received.TryGetValue(packet.Key, out RemoteBody last) && !VRPickupPacket.IsNewer(packet.Sequence, last.Packet.Sequence))
                return;
            var entry = new RemoteBody(packet, now + MissingPickupGrace);
            ApplyState(entry);
            received[packet.Key] = entry;
        }

        private void UpdateReceived(float now)
        {
            removed.Clear();
            foreach (var entry in received)
            {
                RemoteBody item = entry.Value;
                if (item.Applied ? !VRPickupPatches.IsInWorld(item.Target) : now > item.ExpiresAt)
                    removed.Add(entry.Key);
                else if (!item.Applied)
                    ApplyState(item);
            }
            foreach (VRPickupKey key in removed)
                received.Remove(key);
        }

        private static void ApplyState(RemoteBody entry)
        {
            if (!entry.Packet.Key.TryResolve(out VRPickupTarget target))
                return;
            entry.Applied = VRPickupRelease.Apply(target, entry.Packet.Motion, entry.Packet.Message == VRPickupMessage.Landed) != null;
            entry.Target = target;
        }

        private bool Send(ulong peer, VRPickupMessage message, VRPickupKey key, VRPickupMotion motion = default)
            => Send(peer, new VRPickupPacket(message, key, ++sequence, motion));

        private bool Send(ulong peer, VRPickupPacket packet)
        {
            packet.Write(outgoing, lobbyId);
            return relay.Send(peer, outgoing, Reliable);
        }

        private void QueueGuestCommand(VRPickupMessage message, LocalCarry carry, VRPickupMotion motion = default)
        {
            guestCommands.Enqueue(CarryCommand(message, carry, motion));
            FlushGuestCommands();
        }

        private void FlushGuestCommands()
        {
            while (guestCommands.Count != 0 && Send(host, guestCommands.Peek()))
                guestCommands.Dequeue();
        }

        private bool Broadcast(VRPickupMessage message, VRPickupKey key, VRPickupMotion motion, SendType mode)
        {
            new VRPickupPacket(message, key, ++sequence, motion).Write(outgoing, lobbyId);
            return relay.Broadcast(outgoing, mode);
        }

        private void ConnectionChanged(ulong peer, bool ready)
        {
            if (IsHost)
            {
                if (ready)
                    baselines.Add(peer);
                else
                {
                    baselines.Remove(peer);
                    EndClaims(peer);
                    clientSequences.Remove(peer);
                }
            }
            else if (!ready)
            {
                if (leftCarry != null)
                    leftCarry.Sent = false;
                if (rightCarry != null)
                    rightCarry.Sent = false;
                guestCommands.Clear();
                received.Clear();
                ClearCarries();
                stateSequences.Clear();
            }
        }

        private void CloseRelay()
        {
            var closing = relay;
            relay = null;
            try { closing?.Dispose(); }
            catch (Exception exception) { VRDiag.Warn(DiagCat.Physics, $"[VR Pickup Sync] Relay cleanup failed: {exception.Message}"); }
            ClearCarries();
        }

        private void Close()
        {
            CloseRelay();
            world = null;
            client = null;
            lobbyId = self = host = 0;
            claims.Clear();
            clientSequences.Clear();
            guestCommands.Clear();
            bodies.Clear();
            received.Clear();
            stateSequences.Clear();
            baselines.Clear();
            leftCarry = rightCarry = null;
            sequence = 0;
            retryAt = nextSend = nextCarry = 0f;
        }

        private void OnDisable()
        {
            Close();
            if (instance == this)
                instance = null;
        }

        private sealed class HostBody
        {
            internal readonly VRPickupTarget Target;
            internal readonly Rigidbody Body;
            internal bool SentLanding;
            internal HostBody(VRPickupTarget target, Rigidbody body) { Target = target; Body = body; }
        }

        private sealed class RemoteBody
        {
            internal readonly VRPickupPacket Packet;
            internal readonly float ExpiresAt;
            internal VRPickupTarget Target;
            internal bool Applied;
            internal RemoteBody(VRPickupPacket packet, float expiresAt) { Packet = packet; ExpiresAt = expiresAt; }
        }

        private sealed class LocalCarry
        {
            internal readonly VRPickupKey Key;
            internal readonly uint Token;
            internal readonly bool Left;
            internal int Hand => Left ? 1 : 0;
            internal bool Sent;

            internal LocalCarry(VRPickupKey key, uint token, bool left)
            {
                Key = key;
                Token = token;
                Left = left;
            }
        }

        private sealed class Claim
        {
            internal readonly ulong Peer;
            internal readonly uint Token;
            internal readonly int Hand;
            internal uint PoseSequence;
            internal bool HasPose;

            internal Claim(ulong peer, uint token, int hand)
            {
                Peer = peer;
                Token = token;
                Hand = hand;
            }
        }

        private sealed class RemoteCarry
        {
            internal readonly int Carrier;
            internal VRPickupCarryPose Pose;
            internal float ExpiresAt;
            internal VRRemotePickup Visual;
            internal RemoteCarry(int carrier) => Carrier = carrier;
        }
    }
}
