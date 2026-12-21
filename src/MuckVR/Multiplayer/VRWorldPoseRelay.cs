using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using Steamworks.Data;

namespace MuckVR
{
    internal sealed class VRWorldPoseRelay : IDisposable
    {
        private const string Capability = "MuckVR.WorldPose";
        private const int VirtualPort = 745;
        private const float SendInterval = 1f / 24f;
        private const SendType PoseDelivery = SendType.Unreliable | SendType.NoDelay | SendType.NoNagle;

        private readonly ulong lobby, host;
        private readonly bool isHost;
        private readonly Func<ulong, int> playerForPeer;
        private readonly Predicate<int> canReceive;
        private readonly VRSteamRelay transport;
        private readonly Dictionary<int, VRWorldPoseBuffer> poses = new Dictionary<int, VRWorldPoseBuffer>();
        private readonly Dictionary<ulong, int> peerSlots = new Dictionary<ulong, int>();
        private readonly byte[] outgoing = new byte[VRWorldPosePacket.Size];
        private readonly byte[] incoming = new byte[VRWorldPosePacket.Size];
        private readonly VRWorldPose decoded = new VRWorldPose();
        private uint sequence;
        private float now, nextSend;
        private int localPlayer;
        private bool sentActive;

        internal VRWorldPoseRelay(Lobby lobby, ulong self, ulong host, Func<ulong, int> playerForPeer, Predicate<int> canReceive)
        {
            this.lobby = lobby.Id.Value;
            this.host = host;
            isHost = self == host;
            this.playerForPeer = playerForPeer;
            this.canReceive = canReceive;
            transport = new VRSteamRelay(lobby, self, VirtualPort, Capability,
                VRWorldPosePacket.Version.ToString(CultureInfo.InvariantCulture), AllowedPeer);
            transport.Received = Read;
            transport.ConnectionChanged = ConnectionChanged;
        }

        internal void Start() => transport.Start();

        private bool AllowedPeer(ulong peer) => isHost ? playerForPeer(peer) >= 0 : peer == host;

        internal bool WantsLocalPose(float time) => time >= nextSend &&
            (isHost ? transport.HasReadyPeer() : transport.IsReady(host));

        internal void Tick(int localPlayer, VRWorldPose pose, float time)
        {
            this.localPlayer = localPlayer;
            now = time;
            transport.Poll(now);
            if (localPlayer < 0 || !WantsLocalPose(now) || (pose == null && !sentActive))
                return;

            nextSend = now + SendInterval;
            if (isHost)
            {
                Broadcast(localPlayer, pose, 0);
                sentActive = pose != null;
            }
            else
            {
                VRWorldPosePacket.Write(outgoing, lobby, ++sequence, localPlayer, pose);
                if (transport.Send(host, outgoing, PoseDelivery))
                    sentActive = pose != null;
            }
        }

        internal VRWorldPose Sample(int player, float time, float delta) =>
            poses.TryGetValue(player, out VRWorldPoseBuffer pose) ? pose.Sample(time, delta) : null;

        internal void Forget(int player) => poses.Remove(player);

        private void Read(ulong peer, IntPtr data, int size)
        {
            if (size != incoming.Length || (!isHost && peer != host))
                return;
            Marshal.Copy(data, incoming, 0, size);
            if (!VRWorldPosePacket.TryRead(incoming, lobby, decoded, out uint received, out int player, out bool active) ||
                player == localPlayer || (isHost && playerForPeer(peer) != player) || !canReceive(player))
                return;

            if (isHost)
                peerSlots[peer] = player;
            if (!poses.TryGetValue(player, out VRWorldPoseBuffer buffer))
                poses.Add(player, buffer = new VRWorldPoseBuffer());
            if (buffer.Accept(received, decoded, active, now) && isHost)
                Broadcast(player, active ? decoded : null, peer);
        }

        private void Broadcast(int player, VRWorldPose pose, ulong except)
        {
            if (!transport.HasReadyPeer(except))
                return;
            // Forward with a host sequence so a guest reconnect can restart its own sequence.
            VRWorldPosePacket.Write(outgoing, lobby, ++sequence, player, pose);
            transport.Broadcast(outgoing, PoseDelivery, except);
        }

        private void ConnectionChanged(ulong peer, bool ready)
        {
            if (ready)
                return;
            if (!isHost)
            {
                poses.Clear();
                sentActive = false;
                return;
            }
            if (peerSlots.TryGetValue(peer, out int player))
            {
                Forget(player);
                peerSlots.Remove(peer);
            }
        }

        public void Dispose() => transport.Dispose();
    }
}
