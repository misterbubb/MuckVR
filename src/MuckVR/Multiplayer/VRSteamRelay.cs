using System;
using System.Collections.Generic;
using System.Reflection;
using Steamworks;
using Steamworks.Data;
using UnityEngine;

namespace MuckVR
{
    /// <summary>Authenticated lobby-member traffic on a port separate from Muck's legacy P2P sessions.</summary>
    internal sealed class VRSteamRelay : IDisposable
    {
        private const float MemberInterval = .5f;
        private const float RetryDelay = 2f;
        private const float ConnectTimeout = 12f;
        // The installed wrapper's ConnectionInfo.Identity getter returns its address field.
        private static readonly FieldInfo RemoteIdentity = typeof(ConnectionInfo).GetField("identity",
            BindingFlags.Instance | BindingFlags.NonPublic);

        private readonly Lobby lobby;
        private readonly ulong local;
        private readonly Dictionary<ulong, Peer> peers = new Dictionary<ulong, Peer>();
        private readonly HashSet<ulong> present = new HashSet<ulong>();
        private readonly List<ulong> removed = new List<ulong>();
        private readonly int virtualPort;
        private readonly string capability, version;
        private readonly Predicate<ulong> allowed;
        internal Action<ulong, IntPtr, int> Received;
        internal Action<ulong, bool> ConnectionChanged;
        private Listener listener;
        private bool advertised;
        private float nextMembers;

        internal VRSteamRelay(Lobby lobby, ulong local, int virtualPort, string capability, string version,
            Predicate<ulong> allowed = null)
        {
            this.lobby = lobby;
            this.local = local;
            this.virtualPort = virtualPort;
            this.capability = capability;
            this.version = version;
            this.allowed = allowed;
        }

        internal void Start()
        {
            if (RemoteIdentity?.FieldType != typeof(NetIdentity))
                throw new NotSupportedException("Steam's lobby relay identity field has changed.");

            SteamNetworkingUtils.InitRelayNetworkAccess();
            listener = SteamNetworkingSockets.CreateRelaySocket<Listener>(virtualPort);
            listener.Owner = this;
            lobby.SetMemberData(capability, version);
            advertised = true;
        }

        internal void Poll(float now)
        {
            if (now >= nextMembers)
            {
                nextMembers = now + MemberInterval;
                RefreshMembers(now);
            }

            listener.Receive();
            foreach (Peer peer in peers.Values)
                if (peer.Ready)
                    peer.Outbound?.Receive();
        }

        internal bool Send(ulong peer, byte[] packet, SendType mode) =>
            peers.TryGetValue(peer, out Peer link) && link.Ready && link.Link.SendMessage(packet, mode) == Result.OK;

        internal bool IsReady(ulong peer) => peers.TryGetValue(peer, out Peer link) && link.Ready;

        internal bool HasReadyPeer(ulong except = 0)
        {
            foreach (Peer peer in peers.Values)
                if (peer.Ready && peer.Id != except)
                    return true;
            return false;
        }

        internal bool Broadcast(byte[] packet, SendType mode, ulong except = 0)
        {
            bool delivered = true;
            foreach (Peer peer in peers.Values)
                if (peer.Ready && peer.Id != except)
                    delivered &= peer.Link.SendMessage(packet, mode) == Result.OK;
            return delivered;
        }

        private void RefreshMembers(float now)
        {
            present.Clear();
            foreach (Friend member in lobby.Members)
            {
                ulong id = member.Id.Value;
                if (id == 0 || id == local || (allowed != null && !allowed(id)) || lobby.GetMemberData(member, capability) != version)
                    continue;

                present.Add(id);
                if (!peers.TryGetValue(id, out Peer peer))
                    peers.Add(id, peer = new Peer(id));

                if (peer.Link.Id != 0 && !peer.Ready && now >= peer.RetryAt)
                    Disconnect(peer);
                // Exactly one connection per pair.
                if (local < id && peer.Link.Id == 0 && now >= peer.RetryAt)
                    Connect(peer, member.Id, now);
            }

            removed.Clear();
            foreach (var entry in peers)
                if (!present.Contains(entry.Key))
                    removed.Add(entry.Key);
            foreach (ulong id in removed)
            {
                Disconnect(peers[id]);
                peers.Remove(id);
            }
        }

        private void Connect(Peer peer, SteamId remote, float now)
        {
            try
            {
                Dialer outgoing = SteamNetworkingSockets.ConnectRelay<Dialer>(remote, virtualPort);
                peer.Outbound = outgoing;
                peer.Link = outgoing.Connection;
                outgoing.Owner = this;
                outgoing.Peer = peer;
                peer.RetryAt = now + ConnectTimeout;
            }
            catch (ArgumentException)
            {
                // The installed wrapper throws when Steam cannot allocate a connection.
                peer.RetryAt = now + RetryDelay;
            }
        }

        private bool Accept(Connection connection, ConnectionInfo info)
        {
            ulong id = SteamIdentity(info);
            if (id == 0 || id >= local || !peers.TryGetValue(id, out Peer peer) || peer.Link.Id != 0 ||
                connection.Accept() != Result.OK)
                return false;

            peer.Link = connection;
            peer.RetryAt = Time.unscaledTime + ConnectTimeout;
            return true;
        }

        private static ulong SteamIdentity(ConnectionInfo info)
        {
            var identity = (NetIdentity)RemoteIdentity.GetValue(info);
            return identity.IsSteamId ? identity.SteamId.Value : 0;
        }

        private Peer Find(Connection connection)
        {
            foreach (Peer peer in peers.Values)
                if (peer.Link.Id == connection.Id)
                    return peer;
            return null;
        }

        private void Read(Peer peer, IntPtr data, int size)
        {
            if (peer?.Ready == true && data != IntPtr.Zero)
                Received?.Invoke(peer.Id, data, size);
        }

        private void SetReady(Peer peer, bool ready)
        {
            if (peer.Ready == ready)
                return;
            peer.Ready = ready;
            ConnectionChanged?.Invoke(peer.Id, ready);
        }

        private void Disconnect(Peer peer, bool alreadyClosed = false)
        {
            Connection connection = peer.Link;
            peer.Link = default;
            SetReady(peer, false);
            peer.RetryAt = Time.unscaledTime + RetryDelay;
            if (peer.Outbound != null)
            {
                peer.Outbound.Owner = null;
                peer.Outbound.Peer = null;
                peer.Outbound = null;
            }
            else if (listener != null)
            {
                listener.Connecting.Remove(connection);
                listener.Connected.Remove(connection);
            }
            if (!alreadyClosed && connection.Id != 0 && SteamClient.IsValid)
                connection.Close();
        }

        public void Dispose()
        {
            foreach (Peer peer in peers.Values)
                Disconnect(peer);
            peers.Clear();
            if (listener != null)
            {
                listener.Owner = null;
                if (SteamClient.IsValid)
                {
                    Socket socket = listener.Socket;
                    if ((uint)socket != 0)
                        socket.Manager = null;
                    listener.Close();
                }
                listener = null;
            }
            if (advertised && SteamClient.IsValid)
                lobby.SetMemberData(capability, "");
            advertised = false;
        }

        internal sealed class Peer
        {
            internal readonly ulong Id;
            internal Peer(ulong id) => Id = id;
            internal Connection Link;
            internal Dialer Outbound;
            internal float RetryAt;
            internal bool Ready;
        }

        public sealed class Listener : SocketManager
        {
            internal VRSteamRelay Owner;

            public override void OnConnecting(Connection connection, ConnectionInfo info)
            {
                if (Owner?.Accept(connection, info) != true)
                {
                    Connecting.Remove(connection);
                    connection.Close();
                }
            }

            public override void OnConnected(Connection connection, ConnectionInfo info)
            {
                Peer peer = Owner?.Find(connection);
                if (peer == null)
                {
                    Connected.Remove(connection);
                    connection.Close();
                    return;
                }
                base.OnConnected(connection, info);
                Owner.SetReady(peer, true);
            }

            public override void OnDisconnected(Connection connection, ConnectionInfo info)
            {
                Peer peer = Owner?.Find(connection);
                base.OnDisconnected(connection, info);
                if (peer != null)
                    Owner.Disconnect(peer, alreadyClosed: true);
            }

            public override void OnMessage(Connection connection, NetIdentity identity, IntPtr data, int size,
                long messageNum, long recvTime, int channel) => Owner?.Read(Owner.Find(connection), data, size);
        }

        public sealed class Dialer : ConnectionManager
        {
            internal VRSteamRelay Owner;
            internal Peer Peer;

            public override void OnConnected(ConnectionInfo info)
            {
                base.OnConnected(info);
                if (Peer != null)
                    Owner?.SetReady(Peer, true);
            }

            public override void OnDisconnected(ConnectionInfo info)
            {
                base.OnDisconnected(info);
                if (Peer != null)
                    Owner?.Disconnect(Peer);
            }

            public override void OnMessage(IntPtr data, int size, long messageNum, long recvTime, int channel) =>
                Owner?.Read(Peer, data, size);
        }
    }
}
