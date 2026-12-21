using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using Steamworks;
using Steamworks.Data;
using UnityEngine;

namespace MuckVR
{
    internal sealed class VRLobbyRelay : IDisposable
    {
        private const string CapabilityKey = "MuckVR.LobbyPose";
        private const string HeadCapabilityKey = "MuckVR.LobbyHeadPose";
        private static readonly string HeadVersion = VRLobbyPosePacket.Version.ToString(CultureInfo.InvariantCulture);
        private const int VirtualPort = 743;
        private const float SendInterval = 1f / 24f;
        private const float MemberInterval = .5f;
        private const SendType Delivery = SendType.Unreliable | SendType.NoDelay | SendType.NoNagle;

        private readonly Lobby lobby;
        private readonly VRSteamRelay transport;
        private readonly Dictionary<ulong, VRLobbyPoseBuffer> poses = new Dictionary<ulong, VRLobbyPoseBuffer>();
        private readonly HashSet<ulong> headPeers = new HashSet<ulong>();
        private readonly byte[] outgoing = new byte[VRLobbyPosePacket.Size];
        private readonly byte[] incoming = new byte[VRLobbyPosePacket.Size];
        private readonly byte[] legacyOutgoing = new byte[VRLobbyPosePacket.LegacySize];
        private readonly byte[] legacyIncoming = new byte[VRLobbyPosePacket.LegacySize];
        private bool sentHands, sentPose, advertisedHead;
        private float nextSend, nextMembers;
        private uint sequence;

        internal VRLobbyRelay(Lobby lobby, ulong local)
        {
            this.lobby = lobby;
            transport = new VRSteamRelay(lobby, local, VirtualPort, CapabilityKey,
                VRLobbyPosePacket.LegacyVersion.ToString(CultureInfo.InvariantCulture));
            transport.Received = Read;
            transport.ConnectionChanged = OnConnectionChanged;
        }

        internal void Start()
        {
            transport.Start();
            lobby.SetMemberData(HeadCapabilityKey, HeadVersion);
            advertisedHead = true;
        }

        internal void Tick(VRLobbyPose pose, float now)
        {
            transport.Poll(now);
            if (now >= nextMembers)
            {
                nextMembers = now + MemberInterval;
                headPeers.Clear();
                foreach (Friend member in lobby.Members)
                    if (lobby.GetMemberData(member, HeadCapabilityKey) == HeadVersion)
                        headPeers.Add(member.Id.Value);
            }
            bool sendFull = pose.HasPose || sentPose;
            bool sendLegacy = pose.HasHands || sentHands;
            if (now < nextSend || poses.Count == 0 || (!sendFull && !sendLegacy))
                return;

            nextSend = now + SendInterval;
            sentHands = pose.HasHands;
            sentPose = pose.HasPose;
            uint current = ++sequence;
            if (sendFull)
                VRLobbyPosePacket.Write(outgoing, lobby.Id.Value, current, pose);
            if (sendLegacy)
                VRLobbyPosePacket.Write(legacyOutgoing, lobby.Id.Value, current, pose);
            foreach (ulong peer in poses.Keys)
            {
                if (headPeers.Contains(peer))
                {
                    if (sendFull)
                        transport.Send(peer, outgoing, Delivery);
                }
                else if (sendLegacy)
                    transport.Send(peer, legacyOutgoing, Delivery);
            }
        }

        internal VRLobbyPose Sample(ulong peer, float now, float delta) =>
            poses.TryGetValue(peer, out VRLobbyPoseBuffer buffer) ? buffer.Sample(now, delta) : default;

        private void Read(ulong peer, IntPtr data, int size)
        {
            if ((size != incoming.Length && size != legacyIncoming.Length) || !poses.TryGetValue(peer, out VRLobbyPoseBuffer buffer))
                return;
            byte[] packet = size == incoming.Length ? incoming : legacyIncoming;
            Marshal.Copy(data, packet, 0, size);
            if (VRLobbyPosePacket.TryRead(packet, lobby.Id.Value, out uint sequence, out VRLobbyPose pose))
                buffer.Accept(sequence, pose, Time.unscaledTime);
        }

        private void OnConnectionChanged(ulong peer, bool ready)
        {
            if (ready)
                poses[peer] = new VRLobbyPoseBuffer();
            else
                poses.Remove(peer);
        }

        public void Dispose()
        {
            try
            {
                if (advertisedHead && SteamClient.IsValid)
                    lobby.SetMemberData(HeadCapabilityKey, "");
            }
            finally
            {
                advertisedHead = false;
                transport.Dispose();
            }
        }
    }
}
